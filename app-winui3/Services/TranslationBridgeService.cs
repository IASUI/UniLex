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
/// UniLex 内置本地翻译网关（适配 XUnity.AutoTranslator CustomTranslate）：
/// 1. FreeFast 模式：Edge/Bing 匿名高速通道 + Google gtx 双免费源轮询、自适应防封冷却与内存去重缓存；
/// 2. LocalLlm 模式：对接本机 llama-server（Sakura-1.5B / Qwen2.5 等 GGUF 模型）；
/// 3. ExternalOpenAi 模式：对接任意外部 Ollama / LM Studio / OpenAI 兼容接口。
/// </summary>
internal sealed class TranslationBridgeService : IDisposable
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, string> _memCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _rateLock = new(1, 1);
    private readonly SemaphoreSlim _concurrencyGate = new(3, 3);

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    private string _mode = "FreeFast";
    private int _port = 18765;
    private int _minIntervalMs = 180;
    private string _llmEndpoint = "http://127.0.0.1:18766/v1/chat/completions";
    private string _llmModel = "local-model";
    private string _llmApiKey = "";
    private bool _isSakuraPrompt = true;

    private DateTime _lastFreeReqUtc = DateTime.MinValue;
    private DateTime _edgeCooldownUntilUtc = DateTime.MinValue;
    private DateTime _googleCooldownUntilUtc = DateTime.MinValue;
    private string? _edgeToken;
    private DateTime _edgeTokenExpiresUtc = DateTime.MinValue;
    private int _rrCounter;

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
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Edg/131.0.0.0");
    }

    public bool IsRunning => _listener is { IsListening: true };
    public string EndpointUrl => $"http://127.0.0.1:{_port}/translate";

    public void Configure(
        string mode,
        int port,
        int minIntervalMs,
        string llmBaseUrl,
        string llmModel,
        string llmApiKey,
        bool isSakuraPrompt)
    {
        _mode = string.IsNullOrWhiteSpace(mode) ? "FreeFast" : mode;
        _port = Math.Clamp(port, 1024, 65535);
        _minIntervalMs = Math.Clamp(minIntervalMs, 50, 3000);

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

            // 必须按 UTF-8 手动解码 Query，避免 HttpListener.QueryString 默认 Latin-1 导致日文/中文乱码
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
        var cacheKey = $"{_mode}|{from}|{to}|{text}";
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
            string result = _mode switch
            {
                "LocalLlm" => await TranslateViaOpenAiAsync(text, from, to, ct).ConfigureAwait(false),
                "ExternalOpenAi" => await TranslateViaOpenAiAsync(text, from, to, ct).ConfigureAwait(false),
                "SugoiLocal" => await TranslateViaSugoiAsync(text, ct).ConfigureAwait(false),
                _ => await TranslateViaFreeFastPoolAsync(text, from, to, ct).ConfigureAwait(false)
            };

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

    private async Task WaitFreeRateLimitAsync(CancellationToken ct)
    {
        await _rateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var elapsed = (DateTime.UtcNow - _lastFreeReqUtc).TotalMilliseconds;
            var waitMs = _minIntervalMs - elapsed;
            if (waitMs > 5)
            {
                await Task.Delay((int)waitMs, ct).ConfigureAwait(false);
            }
            _lastFreeReqUtc = DateTime.UtcNow;
        }
        finally
        {
            _rateLock.Release();
        }
    }

    private async Task<string> TranslateViaFreeFastPoolAsync(string text, string from, string to, CancellationToken ct)
    {
        await WaitFreeRateLimitAsync(ct).ConfigureAwait(false);

        var now = DateTime.UtcNow;
        bool edgeReady = now >= _edgeCooldownUntilUtc;
        bool googleReady = now >= _googleCooldownUntilUtc;

        int slot = Interlocked.Increment(ref _rrCounter) & 1;
        bool tryEdgeFirst = (slot == 0 && edgeReady) || (!googleReady && edgeReady);

        Exception? firstErr = null;
        if (tryEdgeFirst)
        {
            try
            {
                var r = await TranslateViaEdgeAsync(text, from, to, ct).ConfigureAwait(false);
                _lastProvider = "Edge/Bing 高速免费池";
                return r;
            }
            catch (Exception ex)
            {
                firstErr = ex;
                if (ex.Message.Contains("429", StringComparison.Ordinal))
                    _edgeCooldownUntilUtc = DateTime.UtcNow.AddSeconds(30);
            }

            var fallback = await TranslateViaGoogleGtxAsync(text, from, to, ct).ConfigureAwait(false);
            _lastProvider = "Google gtx 备用高速池";
            return fallback;
        }
        else
        {
            try
            {
                var r = await TranslateViaGoogleGtxAsync(text, from, to, ct).ConfigureAwait(false);
                _lastProvider = "Google gtx 高速免费池";
                return r;
            }
            catch (Exception ex)
            {
                firstErr = ex;
                if (ex.Message.Contains("429", StringComparison.Ordinal))
                    _googleCooldownUntilUtc = DateTime.UtcNow.AddSeconds(30);
            }

            try
            {
                var fallback = await TranslateViaEdgeAsync(text, from, to, ct).ConfigureAwait(false);
                _lastProvider = "Edge/Bing 备用高速池";
                return fallback;
            }
            catch (Exception ex2)
            {
                throw new InvalidOperationException($"免费源均暂时不可用（Google: {firstErr?.Message}; Edge: {ex2.Message}）");
            }
        }
    }

    private async Task<string> GetEdgeAuthTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_edgeToken) && DateTime.UtcNow < _edgeTokenExpiresUtc)
            return _edgeToken;

        using var resp = await _http.GetAsync("https://edge.microsoft.com/translate/auth", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var token = (await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        _edgeToken = token;
        _edgeTokenExpiresUtc = DateTime.UtcNow.AddMinutes(7);
        return token;
    }

    private async Task<string> TranslateViaEdgeAsync(string text, string from, string to, CancellationToken ct)
    {
        var token = await GetEdgeAuthTokenAsync(ct).ConfigureAwait(false);
        var toCode = to.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ? "zh-Hans"
            : to.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ? "zh-Hant" : to;
        var fromParam = string.IsNullOrWhiteSpace(from) || from.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "" : $"&from={Uri.EscapeDataString(from)}";

        var url = $"https://api-edge.cognitive.microsofttranslator.com/translate?api-version=3.0{fromParam}&to={Uri.EscapeDataString(toCode)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var payload = JsonSerializer.Serialize(new[] { new { Text = text } });
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode == 401)
        {
            _edgeToken = null;
            throw new HttpRequestException("Edge token expired (401)");
        }
        if ((int)resp.StatusCode == 429)
            throw new HttpRequestException("Edge rate limited (429)");
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var translated = doc.RootElement[0].GetProperty("translations")[0].GetProperty("text").GetString();
        return translated ?? text;
    }

    private async Task<string> TranslateViaGoogleGtxAsync(string text, string from, string to, CancellationToken ct)
    {
        var sl = string.IsNullOrWhiteSpace(from) ? "auto" : from;
        var tl = string.IsNullOrWhiteSpace(to) ? "zh-CN" : to;
        var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(text)}";

        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if ((int)resp.StatusCode == 429)
            throw new HttpRequestException("Google gtx rate limited (429)");
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var sb = new StringBuilder();
        foreach (var seg in doc.RootElement[0].EnumerateArray())
        {
            var part = seg[0].GetString();
            if (!string.IsNullOrEmpty(part)) sb.Append(part);
        }
        return sb.Length > 0 ? sb.ToString() : text;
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

        // Sugoi 本地服务通常返回 JSON 字符串（如 "Good morning"）或纯文本
        if (raw.StartsWith('"') && raw.EndsWith('"'))
        {
            try
            {
                var unquoted = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrWhiteSpace(unquoted)) raw = unquoted;
            }
            catch { }
        }
        _lastProvider = "Sugoi Translator 本地桥";
        return raw;
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
        _rateLock.Dispose();
        _concurrencyGate.Dispose();
    }
}
