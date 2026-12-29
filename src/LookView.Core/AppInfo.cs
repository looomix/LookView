namespace LookView.Core;

/// <summary>Product metadata shown in the title bar, about dialog and CLI.</summary>
public static class AppInfo
{
    public const string Name = "LookView";
    public const string Version = "0.3.1";
    public const string DisplayName = "专业看图";
    public const string Tagline = "专业、轻快、开源无广告的看图器";
    public const string ProjectUrl = "https://github.com/looomix/LookView";
    public const string ReleasesUrl = "https://github.com/looomix/LookView/releases";
    public const string ContactEmail = "wu011111@gmail.com";

    /// <summary>Full "关于" text shared by the about dialog and the settings About page (single source of truth).</summary>
    public static string BuildAboutText(AppPaths paths)
    {
        return
            $"{Name}（中文名：{DisplayName}）是一款完全免费、开源、无广告、无会员、不联网的 Windows 看图软件。\n\n" +
            "内核只保留最常用的轻量解码（JPEG / PNG / GIF / WebP / BMP / ICO / SVG）；\n" +
            "专业格式（TIFF / PSD / HEIC / AVIF / JXL / EXR / RAW）与 CAD 图纸（DWG / DXF）\n" +
            "由可选的离线扩展包提供，不驻留后台、不拖慢启动。\n\n" +
            "【运行环境】\n" +
            $"版本      {Version}\n" +
            $"运行模式  {(paths.IsPortable ? "便携模式（数据在程序目录 Data\\）" : "标准模式（数据在 %LOCALAPPDATA%\\LookView）")}\n" +
            $"数据目录  {paths.DataDir}\n" +
            $"扩展目录  {paths.ExtensionsDir}\n" +
            $"日志文件  {Path.Combine(paths.LogDir, "lookview.log")}\n\n" +
            "【开源与许可】\n" +
            "许可证 GNU GPL-3.0\n" +
            $"项目主页  {ProjectUrl}\n" +
            $"发布页面  {ReleasesUrl}\n" +
            $"联系邮箱  {ContactEmail}\n\n" +
            "快捷键与操作说明请按 F1 查看。";
    }
}