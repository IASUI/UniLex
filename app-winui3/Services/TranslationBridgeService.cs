using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UniLex;

internal sealed record BridgeStats(
    bool IsRunning,
    string ListenUrl,
    string Mode,
    long TotalRequests,
    long CacheHits,
    long AvgLatencyMs,
    string LastProvider,
    string LastError,
    string LastSample = ""
);

/// <summary>
/// UniLex 本地模型协议适配服务（仅负责将 XUnity CustomTranslate GET 请求转发给本机 llama-server、
/// 外部 Ollama / LM Studio / OpenAI 兼容服务或本机 Sugoi Translator，不包含免费网页爬虫池）。
/// </summary>
internal sealed class TranslationBridgeService : IDisposable
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, string> _memCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _concurrencyGate = new(2, 2);

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    private string _mode = "LocalLlm";
    private int _port = 18765;
    private string _llmEndpoint = "http://127.0.0.1:18766/v1/chat/completions";
    private string _llmModel = "local-model";
    private string _llmApiKey = "";
    private bool _isSakuraPrompt = true;

    private long _totalRequests;
    private long _cacheHits;
    private long _totalLatencyMs;
    private long _networkCount;
    private string _lastProvider = "未请求";
    private string _lastError = "";
    private string _lastSample = "";

    public event Action<BridgeStats>? StatsChanged;

    public TranslationBridgeService()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
    }

    public bool IsRunning => _listener is { IsListening: true };
    public string EndpointUrl => $"http://127.0.0.1:{_port}/translate";

    public void Configure(
        string mode,
        int port,
        string llmBaseUrl,
        string llmModel,
        string llmApiKey,
        bool isSakuraPrompt)
    {
        _mode = string.IsNullOrWhiteSpace(mode) ? "LocalLlm" : mode;
        _port = Math.Clamp(port, 1024, 65535);

        var b = (llmBaseUrl ?? "").Trim().TrimEnd('/');
        if (_mode == "SugoiLocal")
        {
            _llmEndpoint = string.IsNullOrEmpty(b) ? "http://127.0.0.1:14366/" : b;
        }
        else if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            _llmEndpoint = b;
        else if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            _llmEndpoint = $"{b}/chat/completions";
        else if (!string.IsNullOrEmpty(b))
            _llmEndpoint = $"{b}/v1/chat/completions";
        else
            _llmEndpoint = "http://127.0.0.1:18766/v1/chat/completions";

        _llmModel = string.IsNullOrWhiteSpace(llmModel) ? "local-model" : llmModel.Trim();
        _llmApiKey = llmApiKey?.Trim() ?? "";
        _isSakuraPrompt = isSakuraPrompt;
    }

    public void Start()
    {
        if (IsRunning) return;

        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();

        _lastError = "";
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        NotifyStats();
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        NotifyStats();
    }

    public void ClearMemoryCache()
    {
        _memCache.Clear();
        NotifyStats();
    }

    public BridgeStats GetStats()
    {
        long avg = _networkCount > 0 ? _totalLatencyMs / _networkCount : 0;
        return new BridgeStats(
            IsRunning,
            EndpointUrl,
            _mode,
            Interlocked.Read(ref _totalRequests),
            Interlocked.Read(ref _cacheHits),
            avg,
            _lastProvider,
            _lastError,
            _lastSample
        );
    }

    private void NotifyStats() => StatsChanged?.Invoke(GetStats());

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
        }
    }

    private static Dictionary<string, string> ParseQueryUtf8(string? rawQuery)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(rawQuery)) return map;
        var q = rawQuery.StartsWith('?') ? rawQuery.Substring(1) : rawQuery;
        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0)
            {
                map[Uri.UnescapeDataString(pair.Replace('+', ' '))] = "";
            }
            else
            {
                var k = Uri.UnescapeDataString(pair.Substring(0, idx).Replace('+', ' '));
                var v = Uri.UnescapeDataString(pair.Substring(idx + 1).Replace('+', ' '));
                map[k] = v;
            }
        }
        return map;
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var req = ctx.Request;
            var path = req.Url?.AbsolutePath ?? "/";

            if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(ctx.Response, 200, "OK").ConfigureAwait(false);
                return;
            }

            var qs = ParseQueryUtf8(req.Url?.Query);
            var from = qs.TryGetValue("from", out var fVal) && !string.IsNullOrWhiteSpace(fVal) ? fVal : "ja";
            var to = qs.TryGetValue("to", out var tVal) && !string.IsNullOrWhiteSpace(tVal) ? tVal : "zh-CN";
            var text = qs.TryGetValue("text", out var txtVal) ? txtVal : "";

            if (string.IsNullOrWhiteSpace(text))
            {
                await WriteResponseAsync(ctx.Response, 200, text).ConfigureAwait(false);
                return;
            }

            var translated = await TranslateAsync(text, from, to, ct).ConfigureAwait(false);
            await WriteResponseAsync(ctx.Response, 200, translated).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            NotifyStats();
            try
            {
                await WriteResponseAsync(ctx.Response, 500, ex.Message).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static async Task WriteResponseAsync(HttpListenerResponse resp, int statusCode, string body)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "text/plain; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(body ?? "");
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.OutputStream.Close();
    }

    public async Task<string> TranslateAsync(string text, string from, string to, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _totalRequests);
        var cacheKey = $"{_mode}|{_llmModel}|{from}|{to}|{text}";
        if (_memCache.TryGetValue(cacheKey, out var cached))
        {
            Interlocked.Increment(ref _cacheHits);
            NotifyStats();
            return cached;
        }

        var sw = Stopwatch.StartNew();
        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string result = _mode == "SugoiLocal"
                ? await TranslateViaSugoiAsync(text, ct).ConfigureAwait(false)
                : await TranslateViaOpenAiAsync(text, from, to, ct).ConfigureAwait(false);

            sw.Stop();
            Interlocked.Add(ref _totalLatencyMs, sw.ElapsedMilliseconds);
            Interlocked.Increment(ref _networkCount);
            if (!string.IsNullOrWhiteSpace(result))
            {
                if (_memCache.Count > 20000) _memCache.Clear();
                _memCache[cacheKey] = result;
                var shortSrc = text.Length > 18 ? text.Substring(0, 18) + "…" : text;
                var shortDst = result.Length > 18 ? result.Substring(0, 18) + "…" : result;
                _lastSample = $"[{DateTime.Now:HH:mm:ss}] 「{shortSrc}」→「{shortDst}」({sw.ElapsedMilliseconds}ms)";
            }
            _lastError = "";
            NotifyStats();
            return result;
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private async Task<string> TranslateViaOpenAiAsync(string text, string from, string to, CancellationToken ct)
    {
        var isZhTw = to.Equals("zh-TW", StringComparison.OrdinalIgnoreCase);
        var targetName = isZhTw ? "繁体中文" : "简体中文";

        string sysPrompt;
        string userPrompt;
        if (_isSakuraPrompt && (from.StartsWith("ja", StringComparison.OrdinalIgnoreCase) || from.Equals("auto", StringComparison.OrdinalIgnoreCase)))
        {
            sysPrompt = $"你是一个轻小说翻译模型，可以流畅通顺地以日本轻小说的风格将日文翻译成{targetName}，并联系上下文正确使用人称代词，不擅自添加原文中没有的代词。";
            userPrompt = $"将下面的日文文本翻译成中文：{text}";
        }
        else
        {
            sysPrompt = $"You are a professional game localization translator. Translate the given game UI or dialogue text accurately and naturally into {targetName}. Output ONLY the translated text without explanations or quotes.";
            userPrompt = text;
        }

        var bodyObj = new
        {
            model = _llmModel,
            temperature = 0.1,
            top_p = 0.3,
            max_tokens = 512,
            frequency_penalty = 0.05,
            messages = new[]
            {
                new { role = "system", content = sysPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, _llmEndpoint);
        if (!string.IsNullOrEmpty(_llmApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _llmApiKey);
        }
        req.Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? text;

        _lastProvider = _mode == "LocalLlm" ? $"本地 AI ({_llmModel})" : $"外部 API ({_llmModel})";
        return content.Trim();
    }

    private async Task<string> TranslateViaSugoiAsync(string text, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { content = text, message = "translate sentences" });
        using var req = new HttpRequestMessage(HttpMethod.Post, _llmEndpoint);
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();

        if (raw.StartsWith('"') && raw.EndsWith('"'))
        {
            try
            {
                var unquoted = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrWhiteSpace(unquoted)) raw = unquoted;
            }
            catch { }
        }
        _lastProvider = "Sugoi Translator 本地服务";
        return raw;
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
        _concurrencyGate.Dispose();
    }
}
