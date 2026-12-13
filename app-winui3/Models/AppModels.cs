using System;
using System.Collections.Generic;

namespace UniLex;

internal sealed class UserSettings
{
    public string Theme { get; set; } = "System"; // "System" | "Light" | "Dark"
    public string UpdateChannel { get; set; } = "Stable"; // "Stable" | "Beta"
    public int WindowWidth { get; set; } = 1120;
    public int WindowHeight { get; set; } = 760;
    public string MirrorPrefix { get; set; } = "";
    public string Endpoint { get; set; } = "GoogleTranslateV2";
    public string FromLang { get; set; } = "ja";
    public string TargetLang { get; set; } = "zh-CN";
    public bool ForceUiResizing { get; set; } = true;
    public uint ForceSplitChars { get; set; } = 28;
    public string LineSpacingScale { get; set; } = "0.85";
    public bool TextGetterCompat { get; set; } = true;
    public string CustomEndpointUrl { get; set; } = "";
    public bool EnableBatching { get; set; } = true;
    public uint MaxCharsPerTranslation { get; set; } = 400;
    public bool IgnoreWhitespaceInDialogue { get; set; } = true;
    public uint MinDialogueChars { get; set; } = 20;
    public bool ReloadTranslationsOnFileChange { get; set; } = true;
    public string OverrideFont { get; set; } = "";
    public string FallbackTmpFont { get; set; } = "";
    public bool AutoInstallTmpFont { get; set; } = true;
    public bool EnableUgui { get; set; } = true;
    public bool EnableNgui { get; set; } = true;
    public bool EnableTmp { get; set; } = true;
    public bool EnableImgui { get; set; } = true;
    public bool EnableTextMesh { get; set; } = true;
    public string DeepLAuthKey { get; set; } = "";
    public string BaiduAppId { get; set; } = "";
    public string BaiduAppSecret { get; set; } = "";
    public string GoogleApiKey { get; set; } = "";
    public Dictionary<string, string> ExtraIniDefaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class ManagedGameRecord
{
    public string GameDir { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string Backend { get; set; } = "";
    public string Arch { get; set; } = "";
    public string Loader { get; set; } = "";
    public bool HasXUnity { get; set; }
    public string LastUpdated { get; set; } = "";
    public List<string> OverriddenKeys { get; set; } = [];
}
