using System.Xml;
using GameLauncher.Models;
using Windows.Management.Deployment;

namespace GameLauncher.Scanners;

/// <summary>
/// Xbox app / Game Pass PC games. They are MSIX packages that ship a MicrosoftGame.config,
/// which is what separates them from ordinary Store apps.
/// </summary>
public sealed class XboxScanner : IGameScanner
{
    public string Source => "Xbox";

    public IEnumerable<Game> Scan()
    {
        IEnumerable<Windows.ApplicationModel.Package> packages;
        try
        {
            packages = new PackageManager().FindPackagesForUser(string.Empty);
        }
        catch (Exception) { yield break; }

        foreach (var pkg in packages)
        {
            Game? game = null;
            try
            {
                if (pkg.IsFramework || pkg.IsResourcePackage || pkg.IsBundle) continue;
                var path = pkg.InstalledPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(Path.Combine(path, "MicrosoftGame.config"))) continue;

                var appId = ReadAppId(Path.Combine(path, "AppxManifest.xml"));
                if (appId is null) continue;

                string? logo = null;
                try { logo = pkg.Logo?.LocalPath; } catch (Exception) { }

                game = new Game
                {
                    Id = "xbox:" + pkg.Id.FamilyName,
                    Name = pkg.DisplayName,
                    Source = Source,
                    LaunchTarget = $@"shell:AppsFolder\{pkg.Id.FamilyName}!{appId}",
                    InstallDir = path,
                    CoverPath = logo is not null && File.Exists(logo) ? logo : null,
                };
            }
            catch (Exception) { }
            if (game is not null) yield return game;
        }
    }

    private static string? ReadAppId(string manifest)
    {
        if (!File.Exists(manifest)) return null;
        using var reader = XmlReader.Create(manifest, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Application")
                return reader.GetAttribute("Id");
        }
        return null;
    }
}
