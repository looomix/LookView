using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

// LookView.Core targets net10.0 (the Avalonia app is cross-platform aware), while all registry calls here are
// guarded at runtime by IsSupported/EnsureSupported and only ever reachable on Windows.
#pragma warning disable CA1416

namespace LookView.Core;

/// <summary>
/// Per-user Windows shell integration (file associations + Explorer context-menu verb).
/// Only HKCU\Software\Classes, HKCU\Software\RegisteredApplications and HKCU\Software\LookView are written —
/// no admin rights, nothing in HKLM, no background service and no COM registration.
/// Everything can be removed again with <see cref="UnregisterAll"/>.
/// </summary>
public class ShellIntegration
{
    private readonly string _exePath;
    private readonly string _iconSpec;

    public ShellIntegration(string? exePath = null)
    {
        _exePath = exePath ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "LookView.exe");
        _iconSpec = ShellIntegrationSpec.IconSpec(_exePath);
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

            SyncCapabilities();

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
            throw new InvalidOperationException(Loc.F("shell.err.write", ex.Message), ex);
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
            DeleteTree(ShellIntegrationSpec.CapabilitiesKey);
            DeleteValue(ShellIntegrationSpec.RegisteredApplicationsKey, ShellIntegrationSpec.RegisteredAppName);
            DeleteTree(ShellIntegrationSpec.IntegrationKey);
            NotifyShell();
        }
        catch (Exception ex) when (ex is not PlatformNotSupportedException)
        {
            throw new InvalidOperationException(Loc.F("shell.err.remove", ex.Message), ex);
        }
    }

    private static void EnsureSupported()
    {
        if (!IsSupported) throw new PlatformNotSupportedException(Loc.T("shell.err.windows_only"));
    }

    // ------------------------------------------------------------------ packs (ProgID + per-extension entries)

    private void RegisterPack(string pack)
    {
        var progId = ShellIntegrationSpec.ProgIdForPack(pack);

        // ProgID: display name, icon and open command. DefaultIcon must quote paths that contain spaces.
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
            k?.SetValue("", ShellIntegrationSpec.DisplayName, RegistryValueKind.String);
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
            // 1) "Open with" candidates (never touches another app's UserChoice directly)
            using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.OpenWithProgIdsKey(ext), true))
            {
                k?.SetValue(progId, "", RegistryValueKind.String);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.ApplicationSupportedTypesKey, true))
            {
                k?.SetValue(ext, "", RegistryValueKind.String);
            }

            // 2) Per-user default (legacy HKCU\Software\Classes\.ext default) — remember the previous value once so
            //    removal restores it.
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

            // 3) Windows 10/11 UserChoice. Newer builds protect this key with the UCPD filter driver and reject
            //    writes without user interaction through Windows Settings; older builds accept a valid hash.
            //    Keep the previous choice once so removal can restore it.
            string? prevChoice = ReadUserChoiceProgId(ext);
            if (TryWriteUserChoice(ext, progId))
            {
                using var integ = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.IntegrationKey, writable: true);
                var ucBackupName = ShellIntegrationSpec.UserChoiceBackupValueName(ext);
                if (integ is not null && integ.GetValue(ucBackupName) is null)
                {
                    var prev = prevChoice;
                    if (string.Equals(prev, progId, StringComparison.OrdinalIgnoreCase)) prev = null;
                    integ.SetValue(ucBackupName, prev ?? ShellIntegrationSpec.NoPreviousDefault, RegistryValueKind.String);
                }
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
            string? ucBackup = null;
            using (var integ = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.IntegrationKey))
            {
                backup = integ?.GetValue(backupName) as string;
                ucBackup = integ?.GetValue(ShellIntegrationSpec.UserChoiceBackupValueName(ext)) as string;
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

            var currentUC = ReadUserChoiceProgId(ext);
            if (string.Equals(currentUC, progId, StringComparison.OrdinalIgnoreCase))
            {
                if (ucBackup is null or ShellIntegrationSpec.NoPreviousDefault)
                {
                    TryDeleteUserChoice(ext);
                }
                else
                {
                    TryWriteUserChoice(ext, ucBackup);
                }
            }
            if (ucBackup is not null)
                DeleteValue(ShellIntegrationSpec.IntegrationKey, ShellIntegrationSpec.UserChoiceBackupValueName(ext));
        }

        DeleteTree(ShellIntegrationSpec.ProgIdKey(progId));
    }

    // ------------------------------------------------------------------ Win10/11 UserChoice (best effort)

    /// <summary>Computes the legacy Windows 10/11 UserChoice hash (also used by the hash-validation test).</summary>
    public static string ComputeUserChoiceHash(string ext, string userSid, string progId, DateTime timestampUtc)
    {
        var clean = new DateTime(timestampUtc.Year, timestampUtc.Month, timestampUtc.Day, timestampUtc.Hour, timestampUtc.Minute, 0, DateTimeKind.Utc);
        long fileTime = clean.ToFileTimeUtc();
        uint hi = (uint)(fileTime >> 32), lo = (uint)fileTime;
        const string experience = "User Choice set via Windows User Experience {D18B6DD5-6124-4341-9318-804003BAFA0B}";
        string input = (ext + userSid + progId + hi.ToString("x8") + lo.ToString("x8") + experience).ToLowerInvariant();
        byte[] data = Encoding.Unicode.GetBytes(input + "\0");
        byte[] md5 = MD5.HashData(data);
        unchecked
        {
            uint m0 = BitConverter.ToUInt32(md5, 0), m1 = BitConverter.ToUInt32(md5, 4);
            uint[][] c0 =
            {
                new[] { m0 | 1u, 0xCF98B111u, 0x87085B9Fu, 0x12CEB96Du, 0x257E1D83u },
                new[] { m1 | 1u, 0xA27416F5u, 0xD38396FFu, 0x7C932B89u, 0xBFA49F69u },
            };
            uint[][] c1 =
            {
                new[] { m0 | 1u, 0xEF0569FBu, 0x689B6B9Fu, 0x79F8A395u, 0xC3EFEA97u },
                new[] { m1 | 1u, 0xC31713DBu, 0xDDCD1F0Fu, 0x59C3AF2Du, 0x35BD1EC9u },
            };
            uint h0 = 0, h1 = 0, h0Acc = 0, h1Acc = 0;
            int blocks = data.Length / 8;
            for (int i = 0; i < blocks; i++)
            {
                for (int j = 0; j < 2; j++)
                {
                    uint value = BitConverter.ToUInt32(data, (i * 2 + j) * 4);
                    h0 += value;
                    h0 *= c0[j][0];
                    h0 = Swap(h0) * c0[j][1];
                    h0 = Swap(h0) * c0[j][2];
                    h0 = Swap(h0) * c0[j][3];
                    h0 = Swap(h0) * c0[j][4];
                    h0Acc += h0;

                    h1 += value;
                    h1 = Swap(h1) * c1[j][1] + h1 * c1[j][0];
                    h1 = (h1 >> 16) * c1[j][2] + h1 * c1[j][3];
                    h1 = Swap(h1) * c1[j][4] + h1;
                    h1Acc += h1;
                }
            }
            uint[] result = { h0 ^ h1, h0Acc ^ h1Acc };
            byte[] bytes = new byte[8];
            Buffer.BlockCopy(result, 0, bytes, 0, 8);
            return Convert.ToBase64String(bytes);
        }
    }

    private static uint Swap(uint v) => (v >> 16) | (v << 16);

    private static bool TryWriteUserChoice(string ext, string progId)
    {
        if (!IsSupported) return false;
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(sid)) return false;
            string sub = ShellIntegrationSpec.UserChoiceKey(ext);
            using var k = Registry.CurrentUser.CreateSubKey(sub, writable: true);
            if (k is null) return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var stamp = DateTime.UtcNow;
                k.SetValue("ProgId", progId, RegistryValueKind.String);
                string hash = ComputeUserChoiceHash(ext, sid, progId, stamp);
                k.SetValue("Hash", hash, RegistryValueKind.String);
                var now = DateTime.UtcNow;
                if (now.ToString("yyyyMMddHHmm") == stamp.ToString("yyyyMMddHHmm"))
                    return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // UCPD on recent Windows builds rejects direct UserChoice writes; Windows Settings remains the official path.
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadUserChoiceProgId(string ext)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(ShellIntegrationSpec.UserChoiceKey(ext));
            return k?.GetValue("ProgId") as string;
        }
        catch { return null; }
    }

    private static bool TryDeleteUserChoice(string ext)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(ShellIntegrationSpec.UserChoiceKey(ext), throwOnMissingSubKey: false);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ default-app capabilities (Settings / Open with)

    private void SyncCapabilities()
    {
        bool anyGroup = ShellIntegrationSpec.Groups.Any(IsGroupRegistered);
        if (!anyGroup)
        {
            DeleteTree(ShellIntegrationSpec.CapabilitiesKey);
            DeleteValue(ShellIntegrationSpec.RegisteredApplicationsKey, ShellIntegrationSpec.RegisteredAppName);
            return;
        }
        try
        {
            using (var cap = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.CapabilitiesKey, true))
            {
                cap?.SetValue("ApplicationName", ShellIntegrationSpec.DisplayName, RegistryValueKind.String);
                cap?.SetValue("ApplicationDescription", ShellIntegrationSpec.ApplicationDescription, RegistryValueKind.String);
                cap?.SetValue("ApplicationIcon", _iconSpec, RegistryValueKind.String);
            }
            using (var fa = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.CapabilitiesFileAssociationsKey, true))
            {
                if (fa is not null)
                {
                    foreach (var name in fa.GetValueNames())
                    {
                        try { fa.DeleteValue(name, throwOnMissingValue: false); } catch { /* best effort */ }
                    }
                    foreach (var pack in ShellIntegrationSpec.Groups)
                    {
                        if (!IsGroupRegistered(pack)) continue;
                        var progId = ShellIntegrationSpec.ProgIdForPack(pack);
                        foreach (var ext in ShellIntegrationSpec.ExtensionsFor(pack))
                            fa.SetValue(ext, progId, RegistryValueKind.String);
                    }
                }
            }
            using (var reg = Registry.CurrentUser.CreateSubKey(ShellIntegrationSpec.RegisteredApplicationsKey, true))
            {
                reg?.SetValue(ShellIntegrationSpec.RegisteredAppName, ShellIntegrationSpec.CapabilitiesPath, RegistryValueKind.String);
            }
        }
        catch
        {
            // Capabilities make LookView visible in Windows Settings → Default apps; failure must not break associations.
        }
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// <summary>Tells Explorer that file associations changed (SHCNE_ASSOCCHANGED | SHCNF_FLUSH).</summary>
    public static void NotifyShell()
    {
        if (!IsSupported) return;
        try { SHChangeNotify(0x08000000, 0x1000, IntPtr.Zero, IntPtr.Zero); }
        catch { /* non-fatal */ }
    }

    /// <summary>Opens Windows' own Default Apps page for LookView (Windows 11 21H2+ deep link; falls back to the list page).</summary>
    public static bool OpenDefaultAppsForLookView()
    {
        if (!IsSupported) return false;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = ShellIntegrationSpec.DefaultAppsSettingsUri,
                UseShellExecute = true,
            });
            return true;
        }
        catch
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "ms-settings:defaultapps",
                    UseShellExecute = true,
                });
                return true;
            }
            catch { return false; }
        }
    }
}