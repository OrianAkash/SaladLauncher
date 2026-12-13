using GameLauncher.Models;
using Microsoft.Win32;

namespace GameLauncher.Scanners;

public interface IGameScanner
{
    string Source { get; }
    /// <summary>Returns installed games. Runs on a background thread; must not touch UI.</summary>
    IEnumerable<Game> Scan();
}

internal static class Reg
{
    public static string? Get(RegistryKey root, string path, string value)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(value) as string;
    }

    /// <summary>Enumerates subkeys of a path in both the 32-bit and 64-bit views of HKLM.</summary>
    public static IEnumerable<RegistryKey> LocalMachineSubKeys(string path)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var parent = hklm.OpenSubKey(path);
            if (parent is null) continue;
            foreach (var name in parent.GetSubKeyNames())
            {
                var sub = parent.OpenSubKey(name);
                if (sub is not null) yield return sub;
            }
        }
    }

    /// <summary>Uninstall entries from HKLM (both views) and HKCU.</summary>
    public static IEnumerable<RegistryKey> UninstallEntries()
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var k in LocalMachineSubKeys(path)) yield return k;
        using var cu = Registry.CurrentUser.OpenSubKey(path);
        if (cu is null) yield break;
        foreach (var name in cu.GetSubKeyNames())
        {
            var sub = cu.OpenSubKey(name);
            if (sub is not null) yield return sub;
        }
    }

    public static string? Str(this RegistryKey key, string value) => key.GetValue(value) as string;
}
