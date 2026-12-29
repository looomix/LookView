using System.Runtime.InteropServices;
using LookView.Core;
using Microsoft.Win32;

namespace LookView.App.Services;

/// <summary>
/// Per-user Windows shell integration (file associations + Explorer context-menu verb).
/// Only HKCU\Software\Classes and HKCU\Software\LookView are written — no admin rights, nothing in HKLM,
/// no background service and no COM registration. Everything can be removed again with <see cref="UnregisterAll"/>.
/// </summary>
public sealed class ShellIntegration
{
    private readonly string _exePath;
    private readonly string _iconSpec;

    public ShellIntegration(string? exePath = null)
    {
        _exePath = exePath ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "LookView.exe");
        _iconSpec = _exePath + ",0";
    }

    public static bool IsSupported => OperatingSystem.IsWindows();

    // ------------------------------------------------------------------ state

    public bool IsGroupRegistered(string pack)
    {
        if (!IsSupported) return false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.ProgIdCommandKey(ShellIntegrationSpec.ProgIdForPack(pack)));
            return k is not null;
        }
        catch { return false; }
    }

    public bool IsContextMenuRegistered
    {
        get
        {
            if (!IsSupported) return false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.ContextMenuCommandKey);
                return k is not null;
            }
            catch { return false; }
        }
    }

    public bool IsAnyRegistered => ShellIntegrationSpec.Groups.Any(IsGroupRegistered) || IsContextMenuRegistered;

    // ------------------------------------------------------------------ apply / remove

    /// <summary>Registers the selected groups and/or the context-menu verb, and removes whatever is unchecked.</summary>
    public void Apply(bool images, bool raster, bool cad, bool contextMenu)
    {
        EnsureSupported();
        try
        {
            using (var integ = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.IntegrationKey, writable: true))
            {
                integ?.SetValue("exe", _exePath, RegistryValueKind.String);
            }

            var plan = new (string Pack, bool On)[] { (Packs.Core, images), (Packs.Raster, raster), (Packs.Cad, cad) };
            foreach (var (pack, on) in plan)
            {
                if (on) RegisterPack(pack);
                else RemovePack(pack);
            }

            if (contextMenu) RegisterContextMenu();
            else RemoveContextMenu();

            if (!ShellIntegrationSpec.Groups.Any(IsGroupRegistered))
            {
                // No association groups left: the Applications key and per-extension backups are unnecessary.
                DeleteTree(ShellIntegrationSpec.ApplicationKey);
                DeleteTree(ShellIntegrationSpec.IntegrationKey);
            }
            NotifyShell();
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException)
        {
            throw new InvalidOperationException("写入注册表失败：" + ex.Message, ex);
        }
    }

    /// <summary>Removes every association and the context-menu entry and forgets the backups.</summary>
    public void UnregisterAll()
    {
        EnsureSupported();
        try
        {
            foreach (var pack in ShellIntegrationSpec.Groups) RemovePack(pack);
            RemoveContextMenu();
            DeleteTree(ShellIntegrationSpec.ApplicationKey);
            DeleteTree(ShellIntegrationSpec.IntegrationKey);
            NotifyShell();
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException)
        {
            throw new InvalidOperationException("移除注册表项失败：" + ex.Message, ex);
        }
    }

    private static void EnsureSupported()
    {
        if (!IsSupported) throw new PlatformNotSupportedException("文件关联与右键菜单仅支持 Windows");
    }

    // ------------------------------------------------------------------ packs (ProgID + per-extension entries)

    private void RegisterPack(string pack)
    {
        var progId = ShellIntegrationSpec.ProgIdForPack(pack);

        // ProgID: display name, icon and open command.
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ProgIdKey(progId), true))
        {
            k?.SetValue("", ShellIntegrationSpec.ProgIdDisplayName(progId), RegistryValueKind.String);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ProgIdIconKey(progId), true))
        {
            k?.SetValue("", _iconSpec, RegistryValueKind.String);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ProgIdCommandKey(progId), true))
        {
            k?.SetValue("", ShellIntegrationSpec.OpenCommand(_exePath, "%1"), RegistryValueKind.String);
        }

        // "Open with" entry: Applications\LookView.exe (+ SupportedTypes so Explorer lists us for these files).
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ApplicationKey, true))
        {
            k?.SetValue("", "LookView 专业看图", RegistryValueKind.String);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ApplicationIconKey, true))
        {
            k?.SetValue("", _iconSpec, RegistryValueKind.String);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ApplicationCommandKey, true))
        {
            k?.SetValue("", ShellIntegrationSpec.OpenCommand(_exePath, "%1"), RegistryValueKind.String);
        }

        foreach (var ext in ShellIntegrationSpec.ExtensionsFor(pack))
        {
            // 1) "打开方式" 候选（不影响用户已有的默认程序）
            using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.OpenWithProgIdsKey(ext), true))
            {
                k?.SetValue(progId, "", RegistryValueKind.String);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ApplicationSupportedTypesKey, true))
            {
                k?.SetValue(ext, "", RegistryValueKind.String);
            }

            // 2) Per-user default (legacy HKCU\Software\Classes\.ext default) — remember the previous value once so
            //    removal restores it. Windows 10/11 may still ask the user to confirm the default via UserChoice.
            var backupName = ShellIntegrationSpec.BackupValueName(ext);
            using (var integ = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.IntegrationKey, writable: true))
            {
                if (integ is not null && integ.GetValue(backupName) is null)
                {
                    var previous = ReadDefault(ShellIntegrationSpec.ClassesKey(ext));
                    // If the current default already points at our own ProgID (e.g. re-registering after an
                    // interrupted uninstall), treat it as "no previous app" so uninstalling won't leave a dead ProgID.
                    if (string.Equals(previous, progId, StringComparison.OrdinalIgnoreCase)) previous = null;
                    integ.SetValue(backupName, previous ?? ShellIntegrationSpec.NoPreviousDefault, RegistryValueKind.String);
                }
            }
            using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ClassesKey(ext), true))
            {
                k?.SetValue("", progId, RegistryValueKind.String);
            }
        }
    }

    private void RemovePack(string pack)
    {
        var progId = ShellIntegrationSpec.ProgIdForPack(pack);

        foreach (var ext in ShellIntegrationSpec.ExtensionsFor(pack))
        {
            DeleteValue(ShellIntegrationSpec.OpenWithProgIdsKey(ext), progId);
            DeleteValue(ShellIntegrationSpec.ApplicationSupportedTypesKey, ext);

            var backupName = ShellIntegrationSpec.BackupValueName(ext);
            string? backup = null;
            using (var integ = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.IntegrationKey))
            {
                backup = integ?.GetValue(backupName) as string;
            }

            var current = ReadDefault(ShellIntegrationSpec.ClassesKey(ext));
            if (backup is null or ShellIntegrationSpec.NoPreviousDefault)
            {
                // Only clear the default if it is still ours (never touch another app's choice).
                if (string.Equals(current, progId, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteValue(ShellIntegrationSpec.ClassesKey(ext), "");
                }
                if (backup is not null) DeleteValue(ShellIntegrationSpec.IntegrationKey, backupName);
            }
            else if (string.Equals(current, progId, StringComparison.OrdinalIgnoreCase))
            {
                using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ClassesKey(ext), true))
                {
                    k?.SetValue("", backup, RegistryValueKind.String);
                }
                DeleteValue(ShellIntegrationSpec.IntegrationKey, backupName);
            }
            else
            {
                // The user (or another app) has changed the default in the meantime — keep their choice, drop the stale backup.
                DeleteValue(ShellIntegrationSpec.IntegrationKey, backupName);
            }
        }

        DeleteTree(ShellIntegrationSpec.ProgIdKey(progId));
    }

    // ------------------------------------------------------------------ Explorer context menu

    private void RegisterContextMenu()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ContextMenuKey, true))
        {
            k?.SetValue("", ShellIntegrationSpec.ContextMenuLabel, RegistryValueKind.String);
            k?.SetValue("Icon", _iconSpec, RegistryValueKind.String);
            k?.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ContextMenuCommandKey, true))
        {
            k?.SetValue("", ShellIntegrationSpec.OpenCommand(_exePath, "%1"), RegistryValueKind.String);
        }
    }

    private static void RemoveContextMenu() => DeleteTree(ShellIntegrationSpec.ContextMenuKey);

    // ------------------------------------------------------------------ registry helpers

    private static string? ReadDefault(string keyPath)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(keyPath);
            return k?.GetValue("") as string;
        }
        catch { return null; }
    }

    private static void DeleteValue(string keyPath, string valueName)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            k?.DeleteValue(valueName, throwOnMissingValue: false);
        }
        catch { /* best effort */ }
    }

    private static void DeleteTree(string keyPath)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false); }
        catch { /* best effort */ }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// <summary>Tells Explorer that file associations changed (SHCNE_ASSOCCHANGED).</summary>
    private static void NotifyShell()
    {
        if (!IsSupported) return;
        try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
        catch { /* non-fatal */ }
    }
}