using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UniLex;

public sealed record IniEntryDto(
    [property: JsonPropertyName("section")] string Section,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("value")] string Value
);

public sealed record InstallRequest(
    [property: JsonPropertyName("game_dir")] string GameDir,
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("from_lang")] string FromLang,
    [property: JsonPropertyName("target_lang")] string TargetLang,
    [property: JsonPropertyName("mirror_prefix")] string MirrorPrefix,
    [property: JsonPropertyName("fallback_tmp_font")] string FallbackTmpFont,
    [property: JsonPropertyName("auto_install_tmp_font")] bool AutoInstallTmpFont,
    [property: JsonPropertyName("force_reinstall_bepinex")] bool ForceReinstallBepInEx,
    [property: JsonPropertyName("cache_dir")] string CacheDir,
    [property: JsonPropertyName("loader_mode")] string LoaderMode,
    [property: JsonPropertyName("force_ui_resizing")] bool ForceUiResizing,
    [property: JsonPropertyName("force_split_chars")] uint ForceSplitChars,
    [property: JsonPropertyName("line_spacing_scale")] string LineSpacingScale,
    [property: JsonPropertyName("text_getter_compat")] bool TextGetterCompat,
    [property: JsonPropertyName("custom_endpoint_url")] string CustomEndpointUrl,
    [property: JsonPropertyName("enable_batching")] bool EnableBatching = true,
    [property: JsonPropertyName("max_chars_per_translation")] uint MaxCharsPerTranslation = 400,
    [property: JsonPropertyName("ignore_whitespace_in_dialogue")] bool IgnoreWhitespaceInDialogue = true,
    [property: JsonPropertyName("min_dialogue_chars")] uint MinDialogueChars = 20,
    [property: JsonPropertyName("reload_translations_on_file_change")] bool ReloadTranslationsOnFileChange = true,
    [property: JsonPropertyName("override_font")] string OverrideFont = "",
    [property: JsonPropertyName("enable_ugui")] bool EnableUgui = true,
    [property: JsonPropertyName("enable_ngui")] bool EnableNgui = true,
    [property: JsonPropertyName("enable_tmp")] bool EnableTmp = true,
    [property: JsonPropertyName("enable_imgui")] bool EnableImgui = true,
    [property: JsonPropertyName("enable_text_mesh")] bool EnableTextMesh = true,
    [property: JsonPropertyName("deepl_auth_key")] string DeepLAuthKey = "",
    [property: JsonPropertyName("baidu_app_id")] string BaiduAppId = "",
    [property: JsonPropertyName("baidu_app_secret")] string BaiduAppSecret = "",
    [property: JsonPropertyName("google_api_key")] string GoogleApiKey = "",
    [property: JsonPropertyName("extra_ini_entries")] List<IniEntryDto>? ExtraIniEntries = null
);

public sealed record GameIniConfigDto(
    [property: JsonPropertyName("config_path")] string ConfigPath,
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("from_lang")] string FromLang,
    [property: JsonPropertyName("target_lang")] string TargetLang,
    [property: JsonPropertyName("fallback_tmp_font")] string FallbackTmpFont,
    [property: JsonPropertyName("force_ui_resizing")] bool ForceUiResizing,
    [property: JsonPropertyName("force_split_chars")] uint ForceSplitChars,
    [property: JsonPropertyName("line_spacing_scale")] string LineSpacingScale,
    [property: JsonPropertyName("text_getter_compat")] bool TextGetterCompat,
    [property: JsonPropertyName("custom_endpoint_url")] string CustomEndpointUrl,
    [property: JsonPropertyName("enable_batching")] bool EnableBatching = true,
    [property: JsonPropertyName("max_chars_per_translation")] uint MaxCharsPerTranslation = 400,
    [property: JsonPropertyName("ignore_whitespace_in_dialogue")] bool IgnoreWhitespaceInDialogue = true,
    [property: JsonPropertyName("min_dialogue_chars")] uint MinDialogueChars = 20,
    [property: JsonPropertyName("reload_translations_on_file_change")] bool ReloadTranslationsOnFileChange = true,
    [property: JsonPropertyName("override_font")] string OverrideFont = "",
    [property: JsonPropertyName("enable_ugui")] bool EnableUgui = true,
    [property: JsonPropertyName("enable_ngui")] bool EnableNgui = true,
    [property: JsonPropertyName("enable_tmp")] bool EnableTmp = true,
    [property: JsonPropertyName("enable_imgui")] bool EnableImgui = true,
    [property: JsonPropertyName("enable_text_mesh")] bool EnableTextMesh = true,
    [property: JsonPropertyName("deepl_auth_key")] string DeepLAuthKey = "",
    [property: JsonPropertyName("baidu_app_id")] string BaiduAppId = "",
    [property: JsonPropertyName("baidu_app_secret")] string BaiduAppSecret = "",
    [property: JsonPropertyName("google_api_key")] string GoogleApiKey = "",
    [property: JsonPropertyName("all_entries")] List<IniEntryDto>? AllEntries = null
);

public sealed record UninstallRequest(
    [property: JsonPropertyName("game_dir")] string GameDir,
    [property: JsonPropertyName("backup_translations")] bool BackupTranslations
);

public sealed record ApiEnvelope<T>(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("data")] T? Data,
    [property: JsonPropertyName("error")] string? Error
);

public sealed record GameInfoDto(
    [property: JsonPropertyName("game_dir")] string GameDir,
    [property: JsonPropertyName("exe_name")] string? ExeName,
    [property: JsonPropertyName("data_dir_name")] string? DataDirName,
    [property: JsonPropertyName("unity_version")] string? UnityVersion,
    [property: JsonPropertyName("arch")] string Arch,
    [property: JsonPropertyName("backend")] string Backend,
    [property: JsonPropertyName("has_bepinex")] bool HasBepInEx,
    [property: JsonPropertyName("has_reipatcher")] bool HasReiPatcher,
    [property: JsonPropertyName("has_melonloader")] bool HasMelonLoader,
    [property: JsonPropertyName("has_xunity")] bool HasXUnity,
    [property: JsonPropertyName("has_tmp")] bool HasTmp,
    [property: JsonPropertyName("has_config")] bool HasConfig,
    [property: JsonPropertyName("config_path")] string? ConfigPath,
    [property: JsonPropertyName("translation_dir")] string? TranslationDir,
    [property: JsonPropertyName("active_loader")] string ActiveLoader,
    [property: JsonPropertyName("recommended_loader")] string RecommendedLoader,
    [property: JsonPropertyName("recommendation_reason")] string? RecommendationReason,
    [property: JsonPropertyName("launch_target")] string? LaunchTarget
);

public sealed record PluginUpdateDto(
    [property: JsonPropertyName("xunity_version")] string XUnityVersion,
    [property: JsonPropertyName("xunity_mono_url")] string XUnityMonoUrl,
    [property: JsonPropertyName("xunity_il2cpp_url")] string XUnityIl2CppUrl,
    [property: JsonPropertyName("xunity_reipatcher_url")] string? XUnityReiPatcherUrl,
    [property: JsonPropertyName("xunity_melon_url")] string? XUnityMelonUrl,
    [property: JsonPropertyName("xunity_melon_il2cpp_url")] string? XUnityMelonIl2CppUrl,
    [property: JsonPropertyName("bepinex5_version")] string BepInEx5Version,
    [property: JsonPropertyName("bepinex5_x64_url")] string BepInEx5X64Url,
    [property: JsonPropertyName("bepinex5_x86_url")] string BepInEx5X86Url,
    [property: JsonPropertyName("bepinex6_il2cpp_version")] string BepInEx6Il2CppVersion,
    [property: JsonPropertyName("bepinex6_il2cpp_x64_url")] string BepInEx6Il2CppX64Url,
    [property: JsonPropertyName("bepinex6_il2cpp_x86_url")] string BepInEx6Il2CppX86Url,
    [property: JsonPropertyName("bepinex6_be_version")] string? BepInEx6BeVersion,
    [property: JsonPropertyName("bepinex6_be_il2cpp_x64_url")] string? BepInEx6BeIl2CppX64Url,
    [property: JsonPropertyName("bepinex6_be_il2cpp_x86_url")] string? BepInEx6BeIl2CppX86Url
);

public sealed record CacheFileEntryDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("size_bytes")] ulong SizeBytes
);

public sealed record CacheInfoDto(
    [property: JsonPropertyName("cache_dir")] string CacheDir,
    [property: JsonPropertyName("file_count")] int FileCount,
    [property: JsonPropertyName("total_bytes")] ulong TotalBytes,
    [property: JsonPropertyName("files")] List<CacheFileEntryDto> Files
);

public sealed record AppUpdateDto(
    [property: JsonPropertyName("current_version")] string CurrentVersion,
    [property: JsonPropertyName("latest_version")] string LatestVersion,
    [property: JsonPropertyName("has_update")] bool HasUpdate,
    [property: JsonPropertyName("is_prerelease")] bool IsPrerelease,
    [property: JsonPropertyName("release_notes")] string ReleaseNotes,
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    [property: JsonPropertyName("asset_name")] string AssetName,
    [property: JsonPropertyName("html_url")] string HtmlUrl
);

public static partial class NativeCore
{
    private const string DllName = "unilex_core.dll";

    static NativeCore()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeCore).Assembly, (libraryName, _, _) =>
        {
            if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
            {
                return IntPtr.Zero;
            }

            var baseDir = AppContext.BaseDirectory;
            string[] candidates =
            [
                Path.GetFullPath(Path.Combine(baseDir, "..", "native", DllName)),
                Path.GetFullPath(Path.Combine(baseDir, "native", DllName)),
                Path.GetFullPath(Path.Combine(baseDir, DllName))
            ];

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                {
                    return handle;
                }
            }

            return IntPtr.Zero;
        });
    }

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr detect_game(string dir);

    [LibraryImport(DllName)]
    private static partial IntPtr check_updates();

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr install_and_configure(string configJson);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr save_config_only(string configJson);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr read_game_config(string dir);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr uninstall_l10n(string configJson);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr get_cache_info(string cacheDir);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr clear_cache(string cacheDir);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr check_app_update_channel(string owner, string repo, string currentVersion, byte includePrerelease);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr download_app_update(string downloadUrl, string mirrorPrefix, string targetZipPath);

    [LibraryImport(DllName)]
    private static partial void set_progress_callback(IntPtr cb);

    [LibraryImport(DllName)]
    private static partial void cancel_current_operation();

    [LibraryImport(DllName)]
    private static partial void free_string(IntPtr ptr);

    public static event Action<string, ulong, ulong, ulong>? ProgressChanged;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeProgress(IntPtr stagePtr, ulong downloaded, ulong total, ulong speedBps)
    {
        try
        {
            var stage = stagePtr == IntPtr.Zero ? string.Empty : (Marshal.PtrToStringUTF8(stagePtr) ?? string.Empty);
            ProgressChanged?.Invoke(stage, downloaded, total, speedBps);
        }
        catch { }
    }

    public static void EnableProgressCallback()
    {
        try
        {
            unsafe
            {
                delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, ulong, void> ptr = &OnNativeProgress;
                set_progress_callback((IntPtr)ptr);
            }
        }
        catch { }
    }

    public static void CancelCurrentOperation()
    {
        try { cancel_current_operation(); } catch { }
    }

    private static string ConsumeRustString(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return """{"ok":false,"error":"Rust 内核返回空指针"}""";
        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? """{"ok":false,"error":"UTF-8 解码失败"}""";
        }
        finally
        {
            free_string(ptr);
        }
    }

    private static ApiEnvelope<T> Parse<T>(string json)
    {
        return JsonSerializer.Deserialize<ApiEnvelope<T>>(json)
               ?? new ApiEnvelope<T>(false, default, "无法解析内核返回数据");
    }

    public static ApiEnvelope<GameInfoDto> DetectGame(string dir) =>
        Parse<GameInfoDto>(ConsumeRustString(detect_game(dir)));

    public static ApiEnvelope<PluginUpdateDto> CheckPluginUpdates() =>
        Parse<PluginUpdateDto>(ConsumeRustString(check_updates()));

    public static ApiEnvelope<string> InstallAndConfigure(InstallRequest config) =>
        Parse<string>(ConsumeRustString(install_and_configure(JsonSerializer.Serialize(config))));

    public static ApiEnvelope<string> SaveConfigOnly(InstallRequest config) =>
        Parse<string>(ConsumeRustString(save_config_only(JsonSerializer.Serialize(config))));

    public static ApiEnvelope<GameIniConfigDto> ReadGameConfig(string dir) =>
        Parse<GameIniConfigDto>(ConsumeRustString(read_game_config(dir)));

    public static ApiEnvelope<string> Uninstall(UninstallRequest config) =>
        Parse<string>(ConsumeRustString(uninstall_l10n(JsonSerializer.Serialize(config))));

    public static ApiEnvelope<CacheInfoDto> GetCacheInfo(string cacheDir) =>
        Parse<CacheInfoDto>(ConsumeRustString(get_cache_info(cacheDir)));

    public static ApiEnvelope<string> ClearCache(string cacheDir) =>
        Parse<string>(ConsumeRustString(clear_cache(cacheDir)));

    public static ApiEnvelope<AppUpdateDto> CheckAppUpdate(string owner, string repo, string currentVersion, bool includePrerelease = false) =>
        Parse<AppUpdateDto>(ConsumeRustString(check_app_update_channel(owner, repo, currentVersion, includePrerelease ? (byte)1 : (byte)0)));

    public static ApiEnvelope<string> DownloadAppUpdate(string downloadUrl, string mirrorPrefix, string targetZipPath) =>
        Parse<string>(ConsumeRustString(download_app_update(downloadUrl, mirrorPrefix, targetZipPath)));
}
