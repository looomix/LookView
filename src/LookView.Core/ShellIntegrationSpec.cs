namespace LookView.Core;

/// <summary>
/// Pure data/spec for per-user Windows shell integration (file associations + Explorer context-menu verb).
/// No registry access here: the App layer (<c>ShellIntegration</c>) performs the actual HKCU writes so this
/// spec stays fully testable on any OS.
/// </summary>
public static class ShellIntegrationSpec
{
    public const string ImageProgId = "LookView.Image";
    public const string RasterProgId = "LookView.Raster";
    public const string CadProgId = "LookView.Cad";

    public const string DisplayName = "LookView 专业看图";
    public const string ApplicationDescription = "干净、轻快、免费开源的看图软件（支持 CAD 图纸与离线扩展包）";

    /// <summary>Sentinel stored in the backup value when the extension had no per-user default before registration.</summary>
    public const string NoPreviousDefault = "\u0001none";

    public const string IntegrationKey = @"Software\LookView\Integration";
    public const string CapabilitiesKey = @"Software\LookView\Capabilities";
    public const string CapabilitiesFileAssociationsKey = CapabilitiesKey + @"\FileAssociations";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    public const string RegisteredAppName = "LookView";
    public const string CapabilitiesPath = @"Software\LookView\Capabilities";
    public const string DefaultAppsSettingsUri = "ms-settings:defaultapps?registeredAppUser=" + RegisteredAppName;
    public const string ContextMenuVerb = "LookView";
    public const string ContextMenuLabel = "用 LookView 打开";
    public const string ApplicationKey = @"Software\Classes\Applications\LookView.exe";

    public const string ContextMenuKey = @"Software\Classes\*\shell\" + ContextMenuVerb;
    public const string ContextMenuCommandKey = ContextMenuKey + @"\command";

    public static string ProgIdForPack(string pack) => pack switch
    {
        Packs.Raster => RasterProgId,
        Packs.Cad => CadProgId,
        _ => ImageProgId,
    };

    public static string ProgIdDisplayName(string progId) => progId switch
    {
        RasterProgId => "LookView 专业格式图片",
        CadProgId => "LookView CAD 图纸",
        _ => "LookView 图片",
    };

    /// <summary>All registered shell groups, in menu order.</summary>
    public static readonly string[] Groups = { Packs.Core, Packs.Raster, Packs.Cad };

    /// <summary>Extensions covered by a group (e.g. Core → .jpg/.png/.gif/…, Cad → .dwg/.dxf).</summary>
    public static string[] ExtensionsFor(string pack)
    {
        return FormatRegistry.AllExtensions
            .Where(ext => FormatRegistry.Find(ext)?.Pack == pack)
            .OrderBy(ext => ext, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>ProgId used for a concrete file extension.</summary>
    public static string ProgIdForExtension(string ext)
    {
        var spec = FormatRegistry.Find("x" + ext);
        return ProgIdForPack(spec?.Pack ?? Packs.Core);
    }

    public static string ClassesKey(string ext) => @"Software\Classes\" + ext;

    public static string OpenWithProgIdsKey(string ext) => @"Software\Classes\" + ext + @"\OpenWithProgids";

    public static string ProgIdKey(string progId) => @"Software\Classes\" + progId;

    public static string ProgIdCommandKey(string progId) => ProgIdKey(progId) + @"\shell\open\command";

    public static string ProgIdIconKey(string progId) => ProgIdKey(progId) + @"\DefaultIcon";

    public static string ApplicationCommandKey => ApplicationKey + @"\shell\open\command";

    public static string ApplicationIconKey => ApplicationKey + @"\DefaultIcon";

    public static string ApplicationSupportedTypesKey => ApplicationKey + @"\SupportedTypes";

    /// <summary>Value name inside <see cref="IntegrationKey"/> that remembers the previous per-user default for an extension.</summary>
    public static string BackupValueName(string ext) => "default" + ext;

    /// <summary>Value name inside <see cref="IntegrationKey"/> that remembers the previous Windows UserChoice ProgID.</summary>
    public static string UserChoiceBackupValueName(string ext) => "userchoice" + ext;

    /// <summary>Per-user Windows UserChoice key for an extension.</summary>
    public static string UserChoiceKey(string ext) =>
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\UserChoice";

    /// <summary>Icon location spec suitable for DefaultIcon values (quote paths that contain spaces).</summary>
    public static string IconSpec(string exePath) => "\"" + exePath + "\",0";

    /// <summary>Command line stored in registry (e.g. <c>"C:\…\LookView.exe" "%1"</c>).</summary>
    public static string OpenCommand(string exePath, string argument) => "\"" + exePath + "\" \"" + argument + "\"";
}