using System.IO;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class RepositoryComplianceTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "KerkenezConverter.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate KerkenezConverter.slnx above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void License_IsMitWithExpectedCopyright()
    {
        var root = FindRepoRoot();
        var licensePath = Path.Combine(root, "LICENSE");

        Assert.True(File.Exists(licensePath), "LICENSE file is missing.");
        var content = File.ReadAllText(licensePath);
        Assert.Contains("MIT License", content);
        Assert.Contains("Ahmet İsmail Eraslan", content);
    }

    [Fact]
    public void ThirdPartyNotices_DocumentsCurrentAndPlannedAuditItems()
    {
        var root = FindRepoRoot();
        var noticesPath = Path.Combine(root, "THIRD-PARTY-NOTICES.md");

        Assert.True(File.Exists(noticesPath), "THIRD-PARTY-NOTICES.md is missing.");
        var content = File.ReadAllText(noticesPath);
        Assert.Contains("MIT", content);
        Assert.Contains("Apache-2.0", content);
        Assert.Contains("BSD", content);
        Assert.Contains("System.CommandLine", content);
        Assert.Contains("CommunityToolkit.Mvvm", content);
        Assert.Contains("Magick.NET-Q8-x64", content);
        Assert.Contains("15.1.2", content);
        Assert.Contains("libheif", content);
        Assert.Contains("libde265", content);
        Assert.Contains("librsvg", content);
        Assert.Contains("PDFsharp", content);
        Assert.Contains("6.2.4", content);
        Assert.Contains("Docnet.Core", content);
        Assert.Contains("2.6.0", content);
        Assert.Contains("PdfPig", content);
        Assert.Contains("0.1.16", content);
        Assert.Contains("Markdig", content);
        Assert.Contains("1.8.0", content);
        Assert.Contains("Whisper.net", content);
        Assert.Contains("1.9.6", content);
        Assert.Contains("CsvHelper", content);
        Assert.Contains("34.1.0", content);
        Assert.Contains("DocumentFormat.OpenXml", content);
        Assert.Contains("3.5.1", content);
        Assert.Contains("YamlDotNet", content);
        Assert.Contains("18.1.2", content);
        Assert.Contains("QRCoder", content);
        Assert.Contains("1.10.0", content);
        Assert.Contains("SharpCompress", content);
        Assert.Contains("1.0.0", content);
    }

    [Fact]
    public void Icons_ExistAndAreConfiguredOnAppAndCli()
    {
        var root = FindRepoRoot();
        Assert.True(File.Exists(Path.Combine(root, "assets", "KerkenezConverter.ico")));
        Assert.True(File.Exists(Path.Combine(root, "assets", "KerkenezConverter.png")));

        var appCsproj = File.ReadAllText(Path.Combine(root, "src", "Kerkenez.Converter.App", "Kerkenez.Converter.App.csproj"));
        var cliCsproj = File.ReadAllText(Path.Combine(root, "src", "Kerkenez.Converter.Cli", "Kerkenez.Converter.Cli.csproj"));
        Assert.Contains("<ApplicationIcon>", appCsproj);
        Assert.Contains("KerkenezConverter.ico", appCsproj);
        Assert.Contains("<ApplicationIcon>", cliCsproj);
        Assert.Contains("KerkenezConverter.ico", cliCsproj);
    }

    [Fact]
    public void Projects_DoNotReferenceForbiddenPackages()
    {
        var root = FindRepoRoot();
        var csprojFiles = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.csproj", SearchOption.AllDirectories))
            .ToArray();

        Assert.Equal(4, csprojFiles.Length);

        string[] forbidden = ["SixLabors", "EPPlus", "QuestPDF", "iText", "Syncfusion", "Aspose", "empira.License", "Whisper.net.Runtime"];

        foreach (var file in csprojFiles)
        {
            var doc = System.Xml.Linq.XDocument.Load(file);
            var pkgIds = doc.Descendants("PackageReference")
                .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
                .ToArray();

            foreach (var pkgId in pkgIds)
            {
                foreach (var token in forbidden)
                {
                    Assert.DoesNotContain(token, pkgId, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public void Workflows_ExistAndReleaseWorkflowBuildsSeparateSingleFileBinaries()
    {
        var root = FindRepoRoot();
        var ciPath = Path.Combine(root, ".github", "workflows", "ci.yml");
        var releasePath = Path.Combine(root, ".github", "workflows", "release.yml");

        Assert.True(File.Exists(ciPath), "ci.yml is missing.");
        Assert.True(File.Exists(releasePath), "release.yml is missing.");

        var ci = File.ReadAllText(ciPath);
        Assert.Contains("KerkenezConverter.slnx", ci);
        Assert.Contains("-warnaserror", ci);
        Assert.Contains("dotnet test", ci);

        var release = File.ReadAllText(releasePath);
        Assert.Contains("--self-contained false", release);
        Assert.Contains("-p:PublishSingleFile=true", release);
        Assert.Contains("-p:IncludeNativeLibrariesForSelfExtract=true", release);
        Assert.DoesNotContain("--self-contained true", release);
        Assert.Contains("src/Kerkenez.Converter.App/Kerkenez.Converter.App.csproj", release);
        Assert.Contains("src/Kerkenez.Converter.Cli/Kerkenez.Converter.Cli.csproj", release);
        Assert.Contains("KerkenezConverter.exe.sha256", release);
        Assert.Contains("kconv.exe.sha256", release);
        Assert.Contains("KerkenezConverter.zip", release);
        Assert.Contains("generate_release_notes: true", release);
    }

    [Fact]
    public void AppIdentity_MatchesKerkenezInstallerContract()
    {
        Assert.Equal("KerkenezConverter", Kerkenez.Converter.Core.AppIdentity.UninstallRegistryKeyName);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezConverter", Kerkenez.Converter.Core.AppIdentity.UninstallRegistrySubKeyPath);
        Assert.Equal("KerkenezConverter.exe", Kerkenez.Converter.Core.AppIdentity.AppExecutableName);
        Assert.Equal("kconv.exe", Kerkenez.Converter.Core.AppIdentity.CliExecutableName);
        Assert.Equal("KerkenezDev", Kerkenez.Converter.Core.AppIdentity.Publisher);
        Assert.Equal("Kerkenez Converter", Kerkenez.Converter.Core.AppIdentity.AppName);
        Assert.Equal("Kerkenez Converter", Kerkenez.Converter.Core.AppIdentity.ShortcutName);
        Assert.Equal("Kerkenez", Kerkenez.Converter.Core.AppIdentity.StartMenuSubFolder);
    }
}
