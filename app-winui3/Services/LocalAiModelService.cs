using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace UniLex;

internal sealed record LocalModelSpec(
    string Id,
    string DisplayName,
    string Tagline,
    string SizeLabel,
    string RamVramLabel,
    string FileName,
    string HfRepo,
    string HfFilePath,
    bool IsSakuraPrompt
);

/// <summary>
/// 本地离线 AI 模型管理器：
/// 负责多模型目录、llama-server (Vulkan 通用加速) 便携运行时与 GGUF 模型的一键部署/移除，以及后台进程自动启停。
/// 所有文件均保存在用户缓存目录的 local_ai\ 下，绝不污染 C 盘。
/// </summary>
internal sealed class LocalAiModelService : IDisposable
{
    public static readonly IReadOnlyList<LocalModelSpec> Catalog =
    [
        new(
            Id: "sakura-1.5b-q5ks",
            DisplayName: "Sakura-1.5B-Qwen2.5 (Q5_K_S 量化)",
            Tagline: "日→中 Galgame / RPG 首推 · 懂二次元人称与语气（已校验 200 OK）",
            SizeLabel: "1.17 GB",
            RamVramLabel: "~1.5 GB 显存 / ~1.8 GB 内存",
            FileName: "sakura-1.5b-qwen2.5-v1.0-Q5KS.gguf",
            HfRepo: "shing3232/Sakura-1.5B-Qwen2.5-v1.0-GGUF-IMX",
            HfFilePath: "sakura-1.5b-qwen2.5-v1.0-Q5KS.gguf",
            IsSakuraPrompt: true
        ),
        new(
            Id: "sakura-1.5b-fp16",
            DisplayName: "Sakura-1.5B-Qwen2.5 (FP16 官方无损)",
            Tagline: "日→中官方原版无损精度 · 4GB+ 显存推荐",
            SizeLabel: "~3.1 GB",
            RamVramLabel: "~3.4 GB 显存 / ~3.6 GB 内存",
            FileName: "sakura-1.5b-qwen2.5-v1.0-fp16.gguf",
            HfRepo: "SakuraLLM/Sakura-1.5B-Qwen2.5-v1.0-GGUF",
            HfFilePath: "sakura-1.5b-qwen2.5-v1.0-fp16.gguf",
            IsSakuraPrompt: true
        ),
        new(
            Id: "qwen2.5-1.5b-q4",
            DisplayName: "Qwen2.5-1.5B-Instruct (Q4_K_M 多语通用)",
            Tagline: "英→中 / 韩→中 / 多语言游戏通用（已校验 200 OK）",
            SizeLabel: "1.04 GB",
            RamVramLabel: "~1.3 GB 显存 / ~1.5 GB 内存",
            FileName: "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            HfRepo: "Qwen/Qwen2.5-1.5B-Instruct-GGUF",
            HfFilePath: "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            IsSakuraPrompt: false
        ),
        new(
            Id: "qwen2.5-0.5b-q4",
            DisplayName: "Qwen2.5-0.5B-Instruct (Q4_K_M 超轻极速)",
            Tagline: "超低占用 · 核显 / 纯 CPU 老电脑秒出字（已校验 200 OK）",
            SizeLabel: "468 MB",
            RamVramLabel: "~650 MB 内存（零显存可跑）",
            FileName: "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            HfRepo: "Qwen/Qwen2.5-0.5B-Instruct-GGUF",
            HfFilePath: "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            IsSakuraPrompt: false
        )
    ];

    private readonly HttpClient _http;
    private Process? _serverProc;
    private string? _runningModelId;
    private int _runningPort;

    public LocalAiModelService()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("UniLex/1.7");
    }

    public bool IsServerRunning => _serverProc is { HasExited: false };
    public string? RunningModelId => IsServerRunning ? _runningModelId : null;
    public int RunningPort => _runningPort;

    public static LocalModelSpec GetSpec(string? id)
        => Catalog.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Catalog[0];

    public static string GetAiRoot(string cacheDir) => Path.Combine(cacheDir, "local_ai");
    public static string GetRuntimeDir(string cacheDir) => Path.Combine(GetAiRoot(cacheDir), "runtime");
    public static string GetModelsDir(string cacheDir) => Path.Combine(GetAiRoot(cacheDir), "models");

    public static string? FindLlamaServerExe(string cacheDir)
    {
        var rtDir = GetRuntimeDir(cacheDir);
        if (!Directory.Exists(rtDir)) return null;
        return Directory.EnumerateFiles(rtDir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    public static string GetModelPath(string cacheDir, LocalModelSpec spec)
        => Path.Combine(GetModelsDir(cacheDir), spec.FileName);

    public static bool IsModelInstalled(string cacheDir, LocalModelSpec spec)
    {
        var p = GetModelPath(cacheDir, spec);
        return File.Exists(p) && new FileInfo(p).Length > 10 * 1024 * 1024;
    }

    public static bool IsRuntimeInstalled(string cacheDir) => FindLlamaServerExe(cacheDir) is not null;

    public async Task DeployModelAsync(
        string cacheDir,
        LocalModelSpec spec,
        string githubMirrorPrefix,
        string hfMirrorBase,
        Action<string, long, long> onProgress,
        CancellationToken ct)
    {
        if (!IsRuntimeInstalled(cacheDir))
        {
            await DownloadAndExtractLlamaRuntimeAsync(cacheDir, githubMirrorPrefix, onProgress, ct).ConfigureAwait(false);
        }

        if (!IsModelInstalled(cacheDir, spec))
        {
            await DownloadModelGgufAsync(cacheDir, spec, hfMirrorBase, onProgress, ct).ConfigureAwait(false);
        }
    }

    public void RemoveModel(string cacheDir, LocalModelSpec spec)
    {
        if (IsServerRunning && string.Equals(_runningModelId, spec.Id, StringComparison.OrdinalIgnoreCase))
        {
            StopServer();
        }
        var path = GetModelPath(cacheDir, spec);
        if (File.Exists(path)) File.Delete(path);
        var part = path + ".part";
        if (File.Exists(part)) File.Delete(part);
    }

    public void RemoveRuntime(string cacheDir)
    {
        StopServer();
        var rt = GetRuntimeDir(cacheDir);
        if (Directory.Exists(rt)) Directory.Delete(rt, recursive: true);
    }

    private async Task DownloadAndExtractLlamaRuntimeAsync(
        string cacheDir,
        string githubMirrorPrefix,
        Action<string, long, long> onProgress,
        CancellationToken ct)
    {
        onProgress("正在查询最新 llama.cpp (bXXXX Vulkan) 便携推理引擎...", 0, 0);

        // 注意：ggml-org/llama.cpp 的 /releases/latest 可能指向不含二进制的杂项标签（如 v1.1.1），
        // 必须从 /releases 列表抓取最新的 bXXXX 构建标签（最多顺延检查前 3 个防止刚发版附件尚未传完）。
        var relPageHtml = await _http.GetStringAsync("https://github.com/ggml-org/llama.cpp/releases", ct).ConfigureAwait(false);
        var bTags = Regex.Matches(relPageHtml, @"/ggml-org/llama\.cpp/releases/tag/(b\d+)", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (bTags.Count == 0)
            throw new InvalidOperationException("未能从 llama.cpp Releases 页面解析到 bXXXX 构建标签。");

        string? matchedTag = null;
        string? rawAssetRel = null;
        foreach (var tag in bTags)
        {
            var assetsHtml = await _http.GetStringAsync($"https://github.com/ggml-org/llama.cpp/releases/expanded_assets/{tag}", ct).ConfigureAwait(false);
            var mAsset = Regex.Match(assetsHtml, @"href=""(/ggml-org/llama\.cpp/releases/download/[^""]+win-vulkan-x64\.zip)""", RegexOptions.IgnoreCase);
            if (!mAsset.Success)
                mAsset = Regex.Match(assetsHtml, @"href=""(/ggml-org/llama\.cpp/releases/download/[^""]+win-cpu-x64\.zip)""", RegexOptions.IgnoreCase);
            if (mAsset.Success)
            {
                matchedTag = tag;
                rawAssetRel = mAsset.Groups[1].Value;
                break;
            }
        }

        if (matchedTag is null || rawAssetRel is null)
            throw new InvalidOperationException($"在 llama.cpp ({string.Join(", ", bTags)}) 中未找到 Windows x64 便携包。");

        var rawUrl = "https://github.com" + rawAssetRel;
        var finalUrl = ApplyMirrorPrefix(rawUrl, githubMirrorPrefix);

        var rtDir = GetRuntimeDir(cacheDir);
        Directory.CreateDirectory(rtDir);
        var zipPath = Path.Combine(rtDir, "llama-runtime.zip");

        await DownloadFileWithProgressAsync(finalUrl, zipPath, $"下载 llama.cpp 推理引擎 ({matchedTag})", onProgress, ct).ConfigureAwait(false);

        onProgress("正在解压 llama.cpp 推理引擎...", 0, 0);
        ZipFile.ExtractToDirectory(zipPath, rtDir, overwriteFiles: true);
        try { File.Delete(zipPath); } catch { }

        if (FindLlamaServerExe(cacheDir) is null)
            throw new InvalidOperationException("解压完成后未找到 llama-server.exe。");
    }

    private async Task DownloadModelGgufAsync(
        string cacheDir,
        LocalModelSpec spec,
        string hfMirrorBase,
        Action<string, long, long> onProgress,
        CancellationToken ct)
    {
        var modelsDir = GetModelsDir(cacheDir);
        Directory.CreateDirectory(modelsDir);
        var dstPath = GetModelPath(cacheDir, spec);
        var partPath = dstPath + ".part";

        var primaryHost = string.IsNullOrWhiteSpace(hfMirrorBase) ? "https://hf-mirror.com" : hfMirrorBase.Trim().TrimEnd('/');
        var urls = new List<string>
        {
            $"{primaryHost}/{spec.HfRepo}/resolve/main/{spec.HfFilePath}",
            $"https://huggingface.co/{spec.HfRepo}/resolve/main/{spec.HfFilePath}"
        };

        Exception? lastErr = null;
        foreach (var url in urls.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await DownloadFileWithProgressAsync(url, partPath, $"下载模型 {spec.DisplayName}", onProgress, ct).ConfigureAwait(false);
                if (File.Exists(dstPath)) File.Delete(dstPath);
                File.Move(partPath, dstPath);
                return;
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }
        throw new InvalidOperationException($"模型下载失败：{lastErr?.Message}");
    }

    private async Task DownloadFileWithProgressAsync(
        string url,
        string dstPath,
        string stageLabel,
        Action<string, long, long> onProgress,
        CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fs = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        long readTotal = 0;
        var sw = Stopwatch.StartNew();
        long lastReportMs = 0;

        while (true)
        {
            int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) break;
            await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            readTotal += n;
            if (sw.ElapsedMilliseconds - lastReportMs >= 200 || (total > 0 && readTotal >= total))
            {
                lastReportMs = sw.ElapsedMilliseconds;
                onProgress(stageLabel, readTotal, total);
            }
        }
    }

    public async Task StartServerAsync(string cacheDir, LocalModelSpec spec, int port, CancellationToken ct = default)
    {
        if (IsServerRunning && string.Equals(_runningModelId, spec.Id, StringComparison.OrdinalIgnoreCase) && _runningPort == port)
            return;

        StopServer();

        var exe = FindLlamaServerExe(cacheDir)
            ?? throw new InvalidOperationException("尚未部署 llama.cpp 推理引擎，请先点击模型卡片的「一键部署」。");
        var modelPath = GetModelPath(cacheDir, spec);
        if (!File.Exists(modelPath))
            throw new InvalidOperationException($"模型 {spec.DisplayName} 尚未下载，请先点击「一键部署」。");

        // -ngl 99 自动尝试将全部层卸载到 Vulkan GPU，无独显时 llama-server 自动安全回退 CPU
        var args = $"--model \"{modelPath}\" --host 127.0.0.1 --port {port} --ctx-size 2048 --n-gpu-layers 99 --parallel 2";
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? cacheDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };

        _serverProc = Process.Start(psi) ?? throw new InvalidOperationException("启动 llama-server 进程失败。");
        _runningModelId = spec.Id;
        _runningPort = port;

        // 轮询 /health 等待模型加载就绪（最多 40 秒）
        var healthUrl = $"http://127.0.0.1:{port}/health";
        for (int i = 0; i < 80; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (_serverProc.HasExited)
                throw new InvalidOperationException($"llama-server 意外退出（退出码 {_serverProc.ExitCode}）。");
            try
            {
                using var r = await _http.GetAsync(healthUrl, ct).ConfigureAwait(false);
                if (r.IsSuccessStatusCode) return;
            }
            catch { }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        throw new TimeoutException("等待本地模型加载就绪超时（40 秒）。");
    }

    public void StopServer()
    {
        try
        {
            if (_serverProc is { HasExited: false })
            {
                _serverProc.Kill(entireProcessTree: true);
                _serverProc.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            _serverProc?.Dispose();
            _serverProc = null;
            _runningModelId = null;
        }
    }

    private static string ApplyMirrorPrefix(string url, string mirrorPrefix)
    {
        var p = mirrorPrefix?.Trim() ?? "";
        if (string.IsNullOrEmpty(p)) return url;
        return p.EndsWith('/') ? p + url : p + "/" + url;
    }

    public void Dispose()
    {
        StopServer();
        _http.Dispose();
    }
}
