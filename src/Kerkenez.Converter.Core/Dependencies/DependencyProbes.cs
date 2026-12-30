using System.Diagnostics;
using Microsoft.Win32;
using Windows.Media.Ocr;

namespace Kerkenez.Converter.Core.Dependencies;

public interface IEnvironmentProbe
{
    bool FileExists(string path);
    string? GetEnvironmentVariable(string name);
    string GetSpecialFolder(Environment.SpecialFolder folder);
    string? GetFileVersion(string path);
    bool RegistrySubKeyExists(RegistryHive hive, string subKeyPath);
}

public sealed class SystemEnvironmentProbe : IEnvironmentProbe
{
    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string GetSpecialFolder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    public string? GetFileVersion(string path)
    {
        if (!FileExists(path)) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrWhiteSpace(info.ProductVersion)
                ? info.ProductVersion
                : info.FileVersion;
        }
        catch
        {
            return null;
        }
    }

    public bool RegistrySubKeyExists(RegistryHive hive, string subKeyPath)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var subKey = baseKey.OpenSubKey(subKeyPath, writable: false);
            return subKey is not null;
        }
        catch
        {
            return false;
        }
    }
}

public interface IOcrLanguageProbe
{
    IReadOnlyList<OcrLanguageInfo> GetInstalledLanguages();
}

public sealed class WinRtOcrLanguageProbe : IOcrLanguageProbe
{
    public IReadOnlyList<OcrLanguageInfo> GetInstalledLanguages()
    {
        try
        {
            var languages = OcrEngine.AvailableRecognizerLanguages;
            return languages
                .Select(l => new OcrLanguageInfo(l.LanguageTag, l.DisplayName))
                .ToArray();
        }
        catch
        {
            return [];
        }
    }
}
