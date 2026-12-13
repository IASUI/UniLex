using System;
using System.Collections.Generic;

namespace UniLex;

/// <summary>
/// XUnity.AutoTranslator 完整 Config.ini 键名中文说明词典，供「全部 INI 键值编辑器」逐项展示说明。
/// </summary>
internal static class XUnityIniMetadata
{
    private static readonly Dictionary<string, string> KeyDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        // [Service]
        ["Endpoint"] = "当前使用的翻译接口（如 GoogleTranslateV2 / GoogleTranslateCompat / BingTranslate / DeepLTranslate / CustomTranslate）。",
        ["FallbackEndpoint"] = "主翻译接口失败或被限流时的备用翻译接口。",

        // [General]
        ["Language"] = "目标译文语言代码（简体中文为 zh-CN，繁体中文为 zh-TW）。",
        ["FromLanguage"] = "游戏原文语言代码（日语 ja、英语 en、韩语 ko、自动识别 auto）。",

        // [Files]
        ["Directory"] = "译文文本文件的保存目录模板。",
        ["OutputFile"] = "自动翻译结果追加写入的目标文本文件路径。",
        ["SubstitutionFile"] = "翻译前/后词语替换规则文件路径（用于统一专有名词或人名）。",
        ["PreprocessorsFile"] = "翻译前文本预处理正则规则文件路径。",
        ["PostprocessorsFile"] = "翻译后文本后处理正则规则文件路径。",

        // [TextFrameworks]
        ["EnableUGUI"] = "启用 Unity 标准 UGUI 文本组件捕获（绝大多数现代游戏必开）。",
        ["EnableNGUI"] = "启用第三方 NGUI 插件文本捕获（Unity 4.x / 5.x 日系游戏常见）。",
        ["EnableTextMeshPro"] = "启用 TextMeshPro 高清矢量字体组件捕获（2018+ 游戏常见）。",
        ["EnableTextMesh"] = "启用 3D 场景中的立体 TextMesh 文字捕获。",
        ["EnableIMGUI"] = "启用传统 IMGUI 界面文本捕获（常用于老游戏设置菜单、控制台与 Mod 窗口）。",
        ["EnableFairyGUI"] = "启用 FairyGUI 界面框架的文本捕获。",

        // [Behaviour]
        ["MaxCharactersPerTranslation"] = "单次允许翻译的最大字数上限，超出将跳过；Galgame 长段建议 400～500。",
        ["IgnoreWhitespaceInDialogue"] = "忽略对话中的多余换行与空白，合并为整句后再翻译，显著提升语序准确度。",
        ["IgnoreWhitespaceInNGUI"] = "在 NGUI 文本框中合并空白换行后再翻译。",
        ["MinDialogueChars"] = "判定为“长对话段落”的最小字数阈值（默认 20）。",
        ["ForceSplitTextAfterCharacters"] = "每行超过指定字数时强制插入换行符（0 表示不强制；老游戏推荐 26～30）。",
        ["CopyToClipboard"] = "将游戏内捕获到的原文自动复制到系统剪贴板（方便搭配外部词典/VNR）。",
        ["MaxClipboardCopyCharacters"] = "自动复制到剪贴板的最大字符数限制。",
        ["ClipboardDebounceTime"] = "复制原文到剪贴板的防抖间隔时间（秒）。",
        ["EnableUIResizing"] = "允许插件在译文长度变化时自动微调 UI 文本框尺寸与排版。",
        ["ForceUIResizing"] = "强制开启文本框自动换行与自适应缩放，解决中文溢出或被截断问题。",
        ["ResizeUILineSpacingScale"] = "多行译文的行距缩放比例（如 0.85），防止多行文字上下重叠。",
        ["EnableBatching"] = "将同屏多条待翻文本合并为一次批量请求，减少网络往返与等待时间。",
        ["UseStaticTranslations"] = "优先使用预置静态词典文件进行瞬间匹配翻译。",
        ["IgnoreTextStartingWith"] = "忽略以指定前缀开头的文本（例如调试标记或内部变量）。",
        ["OutputUntranslatableText"] = "将无法翻译的原文也输出到译文文件，方便人工补翻。",
        ["Delay"] = "捕获到新文本后等待多少秒再发翻译请求（用于等打字机动画出完字）。",
        ["MaxTextParserRecursion"] = "解析嵌套富文本标签时的最大递归深度。",
        ["HtmlEntityPreprocessing"] = "翻译前自动解码 HTML 转义字符（如 &amp;、&quot;）。",
        ["HandleRichText"] = "保留原文中的颜色、加粗、字号等 Unity 富文本标签（如 <color>）。",
        ["EnableTranslationHelper"] = "启用翻译辅助日志与排查信息。",
        ["ForceMonoModHooks"] = "强制使用 MonoMod 钩子拦截文本（排查部分插件冲突时使用）。",
        ["InitializeHarmonyDetourBridge"] = "初始化 Harmony 钩子桥接以兼容其他 Mod 框架。",
        ["RedirectedResourceDetectionStrategy"] = "资源重定向检测策略（用于处理 AssetBundle 内的文本/贴图）。",
        ["OutputTooLongText"] = "将超过字数上限而被跳过的超长文本也记录下来。",
        ["OverrideFont"] = "全局替换为指定系统字体名（Unity 5+ 可填 Microsoft YaHei；Unity 4.x 请留空）。",
        ["OverrideFontSize"] = "强制覆盖全局字体大小（留空则保持游戏原始字号）。",
        ["OverrideFontTextMeshPro"] = "全局替换 TextMeshPro 使用的字体资源名。",
        ["FallbackFontTextMeshPro"] = "TextMeshPro 缺字（显示方块）时使用的中文回退字体包名；留空且开启「自动防 TMP 方块字」时由 UniLex 全自动下载匹配。",
        ["AutoInstallTmpFont"] = "一键部署时若检测到游戏含 TextMeshPro 且未手动指定字体，自动从 XUnity 官方 Release 下载并缓存 TMP 字体包（仅下载一次、存程序目录 .\\cache），按游戏 Unity 版本精准提取对应的中文回退字体并写入配置。",
        ["ResizeUIFontSize"] = "文本框缩放时是否允许同步缩小字号以容纳更长译文。",
        ["MaxFontSize"] = "自动缩放字号时允许的最大字号上限。",
        ["MinFontSize"] = "自动缩放字号时允许的最小字号下限。",
        ["TextGetterCompatibilityMode"] = "增强模式：捕获通过脚本动态读取的按钮、选项和设置界面文本。",
        ["EnableTextPathLogging"] = "在日志中输出每个文本组件在 Unity 场景树中的完整路径（用于调试）。",
        ["AllowPluginHookOverride"] = "允许覆盖其他插件对文本方法的钩子。",
        ["IgnoreVirtualTextSetterCallingRules"] = "放宽虚拟文本属性钩子规则，提升自定义 UI 控件的捕获率。",
        ["MaxTextLengthForNonDialogue"] = "非对话短文本的最大长度限制。",
        ["PersistRichTextMode"] = "富文本标签在译文文件中的持久化保存方式。",
        ["EnableTranslationScoping"] = "按场景（Level）区分不同上下文的相同原文译法。",
        ["EnableSilentMode"] = "静默模式：减少控制台与日志输出。",
        ["BlacklistedIMGUIPlugins"] = "屏蔽不进行 IMGUI 翻译的插件列表（避免误翻调试面板）。",
        ["ReloadTranslationsOnFileChange"] = "监听译文文件改动，保存即自动热重载进游戏。",
        ["DisableTextMeshProScrollInEffects"] = "禁用 TMP 逐字淡入/滚动特效，避免打字机动画导致重复翻译。",
        ["CacheParsedTranslations"] = "在内存中缓存已解析的正则/模板译文，提升帧率。",
        ["CacheWhitespaceDifferences"] = "忽略纯空格/换行差异直接命中已有译文缓存。",
        ["GenerateStaticSubstitutionTranslations"] = "自动生成静态替换译文条目。",
        ["GeneratePartialTranslations"] = "允许为半截打字机文本生成局部翻译条目。",
        ["EnableTranslationTextureLoader"] = "启用自定义贴图翻译加载器。",
        ["EnableLegacyTextureLoading"] = "兼容老版 Unity 的贴图替换加载方式。",
        ["DuplicateTextureNames"] = "遇到同名贴图时的去重与区分策略。",
        ["DetectDuplicateTextureNames"] = "检测场景中是否存在重名贴图。",
        ["DuplicateTextureHashGenerationStrategy"] = "重名贴图的哈希计算策略。",
        ["EnableTextureTranslation"] = "开启游戏内图片/贴图文字替换功能（需配合人工改图）。",
        ["EnableTextureDumping"] = "自动导出游戏内的图片贴图到目录供人工修图汉化（平时建议关闭以免占盘）。",
        ["EnableTextureToggling"] = "允许按 ALT+T 同步切换原图与汉化贴图。",
        ["EnableTextureScanOnSceneLoad"] = "每次切换游戏场景时扫描并替换新加载的贴图。",
        ["EnableSpriteRendererHooking"] = "拦截 SpriteRenderer 2D 精灵图片进行贴图替换。",
        ["LoadUnmodifiedTextures"] = "加载未修改的原始贴图（调试用）。",
        ["TextureHashGenerationStrategy"] = "贴图唯一标识哈希算法。",

        // [Custom] / [Http] / API Keys
        ["Url"] = "自定义翻译服务 / 本地 AI 桥接接口的 HTTP 地址（如 http://127.0.0.1:8080/translate）。",
        ["EnableShortDelay"] = "开启极短请求间隔（配合本地/AI 自定义接口可大幅降低翻译延迟）。",
        ["DisableSpamChecks"] = "关闭内置防刷屏限速检查（本地或付费高速接口推荐开启）。",
        ["UserAgent"] = "向在线翻译服务发送 HTTP 请求时使用的浏览器 User-Agent。",
        ["DisableCertificateValidation"] = "跳过 HTTPS 证书校验（仅在代理或老系统证书报错时临时开启）。",
        ["ApiKey"] = "付费翻译服务（如 DeepL）的 API 认证密钥。",
        ["ServiceUrl"] = "翻译服务的自定义 API 入口地址。",
        ["BaiduAppId"] = "百度翻译开放平台申请的 AppId。",
        ["BaiduAppSecret"] = "百度翻译开放平台申请的密钥（Secret）。",
        ["GoogleAPIKey"] = "Google Cloud Translation 官方付费 API Key。",
        ["ExecutableLocation"] = "外部翻译进程执行器（如 FullNET 兼容桥）的可执行文件路径。",
        ["MaxConcurrency"] = "同时并发发送的最大翻译请求数。",
        ["MinDelay"] = "两次翻译请求之间的最短冷却间隔（秒）。",
        ["MaxDelay"] = "两次翻译请求之间的最长随机等待间隔（秒）。",
        ["MaxRetries"] = "单次翻译请求失败后的最大自动重试次数。",

        // [Debug] / [Optimization] / [Integration]
        ["EnableConsole"] = "启动游戏时弹出调试控制台窗口查看实时翻译日志。",
        ["EnableLog"] = "将详细调试日志写入磁盘文件。",
        ["EnableCache"] = "启用内存译文缓存，相同原文只翻译一次。",
        ["TemplateAllNumberAway"] = "把数字自动抽象为变量模板（如“伤害 99”与“伤害 120”共用一条译文），极大减少重复翻译。",
        ["RomajiPostProcessing"] = "罗马音后处理规则。",
        ["TranslationPostProcessing"] = "译文标点与格式后处理规则。",
        ["RegexPostProcessing"] = "正则译文后处理开关。",
        ["GameLogTextPaths"] = "指定游戏内对话历史记录框路径，避免重复抓取历史记录。",
    };

    private static readonly Dictionary<string, string> SectionFallbackDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Service"] = "翻译服务与主/备接口路由参数。",
        ["General"] = "全局源语言与目标译文语言设置。",
        ["Files"] = "译文、词典与前后处理规则文件路径设置。",
        ["TextFrameworks"] = "Unity 各 UI / 字体渲染框架的文本拦截开关。",
        ["Behaviour"] = "翻译触发时机、排版防溢出、字体与缓存行为控制。",
        ["Texture"] = "游戏内图片/贴图导出与汉化替换相关参数。",
        ["Http"] = "HTTP 网络请求、代理与超时底层参数。",
        ["Custom"] = "CustomTranslate 自定义 AI / 本地桥接接口配置。",
        ["Debug"] = "控制台输出与开发者排错选项。",
        ["Migrations"] = "XUnity 内部配置文件版本迁移标记（通常无需手动改动）。",
    };

    public static string GetDescription(string section, string key)
    {
        if (KeyDescriptions.TryGetValue(key, out var desc))
            return desc;
        if (SectionFallbackDescriptions.TryGetValue(section, out var secDesc))
            return $"[{section}] 节高级参数：{secDesc}";
        return $"[{section}] 节插件参数（按需编辑，留空保持默认）。";
    }

    /// <summary>
    /// 供「全局默认模板 → 全部 INI（专家）」展示的 XUnity 标准全量高级参数目录。
    /// </summary>
    public static List<IniEntryDto> GetGlobalTemplateEntries() =>
    [
        new("Service", "FallbackEndpoint", ""),
        new("Behaviour", "Delay", "0"),
        new("Behaviour", "CopyToClipboard", "False"),
        new("Behaviour", "MaxClipboardCopyCharacters", "2500"),
        new("Behaviour", "ClipboardDebounceTime", "1.25"),
        new("Behaviour", "EnableUIResizing", "True"),
        new("Behaviour", "ResizeUIFontSize", "False"),
        new("Behaviour", "MaxFontSize", "0"),
        new("Behaviour", "MinFontSize", "0"),
        new("Behaviour", "OverrideFontSize", ""),
        new("Behaviour", "OverrideFontTextMeshPro", ""),
        new("Behaviour", "IgnoreWhitespaceInNGUI", "True"),
        new("Behaviour", "UseStaticTranslations", "True"),
        new("Behaviour", "IgnoreTextStartingWith", "\\u180e;"),
        new("Behaviour", "OutputUntranslatableText", "False"),
        new("Behaviour", "OutputTooLongText", "False"),
        new("Behaviour", "HtmlEntityPreprocessing", "True"),
        new("Behaviour", "HandleRichText", "True"),
        new("Behaviour", "MaxTextParserRecursion", "1"),
        new("Behaviour", "EnableTranslationScoping", "False"),
        new("Behaviour", "EnableSilentMode", "False"),
        new("Behaviour", "DisableTextMeshProScrollInEffects", "False"),
        new("Behaviour", "CacheParsedTranslations", "False"),
        new("Behaviour", "CacheWhitespaceDifferences", "False"),
        new("Behaviour", "GenerateStaticSubstitutionTranslations", "False"),
        new("Behaviour", "GeneratePartialTranslations", "False"),
        new("Behaviour", "EnableTranslationHelper", "False"),
        new("Behaviour", "ForceMonoModHooks", "False"),
        new("Behaviour", "InitializeHarmonyDetourBridge", "False"),
        new("Behaviour", "EnableTextPathLogging", "False"),
        new("Behaviour", "AllowPluginHookOverride", "True"),
        new("Behaviour", "IgnoreVirtualTextSetterCallingRules", "False"),
        new("Behaviour", "MaxTextLengthForNonDialogue", "100"),
        new("Behaviour", "PersistRichTextMode", "Final"),
        new("Behaviour", "TemplateAllNumberAway", "False"),
        new("Behaviour", "RomajiPostProcessing", "ReplaceMacronsWithCircumflex;RemoveApostrophes;ReplaceHtmlEntities"),
        new("Behaviour", "TranslationPostProcessing", "ReplaceMacronsWithCircumflex;ReplaceHtmlEntities"),
        new("Behaviour", "RegexPostProcessing", "None"),
        new("Behaviour", "BlacklistedIMGUIPlugins", ""),
        new("Behaviour", "GameLogTextPaths", ""),
        new("TextFrameworks", "EnableFairyGUI", "True"),
        new("Texture", "EnableTextureTranslation", "False"),
        new("Texture", "EnableTextureDumping", "False"),
        new("Texture", "EnableTextureToggling", "False"),
        new("Texture", "EnableTextureScanOnSceneLoad", "False"),
        new("Texture", "EnableSpriteRendererHooking", "False"),
        new("Texture", "LoadUnmodifiedTextures", "False"),
        new("Texture", "DetectDuplicateTextureNames", "False"),
        new("Texture", "EnableLegacyTextureLoading", "False"),
        new("Http", "UserAgent", ""),
        new("Http", "DisableCertificateValidation", "False"),
        new("Custom", "EnableShortDelay", "False"),
        new("Custom", "DisableSpamChecks", "False"),
        new("Debug", "EnableConsole", "False"),
        new("Debug", "EnableLog", "False"),
    ];
}
