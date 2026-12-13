using System.Text.RegularExpressions;
using GameLauncher.Models;

namespace GameLauncher.Scanners;

/// <summary>GOG games: launched straight from their exe, no Galaxy needed.</summary>
public sealed class GogScanner : IGameScanner
{
    public string Source => "GOG";

    public IEnumerable<Game> Scan()
    {
        var seen = new HashSet<string>();
        foreach (var key in Reg.LocalMachineSubKeys(@"SOFTWARE\GOG.com\Games"))
        {
            using (key)
            {
                var id = key.Str("gameID");
                var name = key.Str("gameName");
                var exe = key.Str("exe");
                if (id is null || name is null || exe is null || !seen.Add(id)) continue;
                if (!string.IsNullOrEmpty(key.Str("dependsOn"))) continue; // DLC
                if (!File.Exists(exe)) continue;
                yield return new Game
                {
                    Id = "gog:" + id,
                    Name = name,
                    Source = Source,
                    LaunchTarget = exe,
                    Arguments = key.Str("launchParam"),
                    WorkingDirectory = key.Str("workingDir") is { Length: > 0 } wd ? wd : Path.GetDirectoryName(exe),
                    InstallDir = key.Str("path"),
                };
            }
        }
    }
}

public sealed class UbisoftScanner : IGameScanner
{
    public string Source => "Ubisoft";

    public IEnumerable<Game> Scan()
    {
        var seen = new HashSet<string>();
        foreach (var key in Reg.LocalMachineSubKeys(@"SOFTWARE\Ubisoft\Launcher\Installs"))
        {
            using (key)
            {
                var id = Path.GetFileName(key.Name);
                var dir = key.Str("InstallDir");
                if (string.IsNullOrEmpty(dir) || !seen.Add(id)) continue;
                dir = dir.Replace('/', '\\').TrimEnd('\\');
                if (!Directory.Exists(dir)) continue;
                yield return new Game
                {
                    Id = "ubisoft:" + id,
                    Name = Path.GetFileName(dir),
                    Source = Source,
                    LaunchTarget = $"uplay://launch/{id}/0",
                    InstallDir = dir,
                };
            }
        }
    }
}

public sealed class BattleNetScanner : IGameScanner
{
    public string Source => "Battle.net";

    // Battle.net launch codes, matched by the start of the uninstall DisplayName.
    private static readonly (string Name, string Code)[] Codes =
    [
        ("Overwatch", "Pro"),
        ("World of Warcraft", "WoW"),
        ("Diablo III", "D3"),
        ("Diablo IV", "Fen"),
        ("Diablo II: Resurrected", "OSI"),
        ("Diablo Immortal", "ANBS"),
        ("StarCraft II", "S2"),
        ("StarCraft", "S1"),
        ("Hearthstone", "WTCG"),
        ("Heroes of the Storm", "Hero"),
        ("Warcraft III", "W3"),
        ("Warcraft Rumble", "GRY"),
        ("Call of Duty", "AUKS"),
    ];

    public IEnumerable<Game> Scan()
    {
        var bnet = Reg.Get(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Blizzard Entertainment\Battle.net\Capabilities", "ApplicationIcon")
                   ?.Split(',')[0].Trim('"');
        if (bnet is null || !File.Exists(bnet))
            bnet = @"C:\Program Files (x86)\Battle.net\Battle.net.exe";
        if (!File.Exists(bnet)) yield break;

        var seen = new HashSet<string>();
        foreach (var key in Reg.UninstallEntries())
        {
            using (key)
            {
                var uninstall = key.Str("UninstallString");
                var name = key.Str("DisplayName");
                if (name is null || uninstall is null || !uninstall.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("Battle.net", StringComparison.OrdinalIgnoreCase) || !seen.Add(name)) continue;

                var code = Codes.FirstOrDefault(c => name.StartsWith(c.Name, StringComparison.OrdinalIgnoreCase)).Code;
                yield return new Game
                {
                    Id = "bnet:" + name,
                    Name = name,
                    Source = Source,
                    LaunchTarget = bnet,
                    Arguments = code is null ? null : $"--exec=\"launch {code}\"",
                    InstallDir = key.Str("InstallLocation"),
                };
            }
        }
    }
}

public sealed partial class EaScanner : IGameScanner
{
    public string Source => "EA";

    [GeneratedRegex(@"<contentID>\s*([^<\s]+)\s*</contentID>", RegexOptions.IgnoreCase)]
    private static partial Regex ContentId();

    public IEnumerable<Game> Scan()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Reg.UninstallEntries())
        {
            using (key)
            {
                var publisher = key.Str("Publisher") ?? "";
                if (!publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase)) continue;
                var name = key.Str("DisplayName");
                var dir = key.Str("InstallLocation")?.Trim('"');
                if (name is null || string.IsNullOrEmpty(dir) || !seen.Add(dir)) continue;
                if (name.StartsWith("EA app", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Origin", StringComparison.OrdinalIgnoreCase)) continue;

                var installer = Path.Combine(dir, "__Installer", "installerdata.xml");
                if (!File.Exists(installer)) continue;
                string ids;
                try
                {
                    ids = string.Join(",", ContentId().Matches(File.ReadAllText(installer)).Select(m => m.Groups[1].Value).Distinct());
                }
                catch (IOException) { continue; }
                if (ids.Length == 0) continue;

                yield return new Game
                {
                    Id = "ea:" + ids,
                    Name = name,
                    Source = Source,
                    LaunchTarget = "origin2://game/launch?offerIds=" + ids,
                    InstallDir = dir,
                };
            }
        }
    }
}
