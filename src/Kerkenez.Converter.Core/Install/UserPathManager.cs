using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kerkenez.Converter.Core.Install;

public static class UserPathManager
{
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xffff);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    public static string? AppendIfMissing(string? currentPath, string directory)
    {
        var targetNorm = NormalizeEntry(directory);
        if (string.IsNullOrEmpty(targetNorm)) return null;

        var raw = currentPath ?? string.Empty;
        var trimmedDir = directory.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var exists = raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(entry => string.Equals(NormalizeEntry(entry), targetNorm, StringComparison.OrdinalIgnoreCase));

        if (exists) return null;

        if (string.IsNullOrWhiteSpace(raw)) return trimmedDir;
        return raw.EndsWith(';') ? raw + trimmedDir : raw + ";" + trimmedDir;
    }

    public static string? RemoveIfPresent(string? currentPath, string directory)
    {
        var targetNorm = NormalizeEntry(directory);
        if (string.IsNullOrEmpty(targetNorm) || string.IsNullOrWhiteSpace(currentPath)) return null;

        var entries = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kept = entries
            .Where(entry => !string.Equals(NormalizeEntry(entry), targetNorm, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (kept.Length == entries.Length) return null;
        return string.Join(';', kept);
    }

    public static bool EnsureDirectoryOnUserPath(string directory)
    {
        try
        {
            using var envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true);
            if (envKey is null) return false;

            var current = envKey.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
            var updated = AppendIfMissing(current, directory);
            if (updated is null) return false;

            envKey.SetValue("Path", updated, RegistryValueKind.ExpandString);
            BroadcastEnvironmentChange();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RemoveDirectoryFromUserPath(string directory)
    {
        try
        {
            using var envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true);
            if (envKey is null) return false;

            var current = envKey.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
            var updated = RemoveIfPresent(current, directory);
            if (updated is null) return false;

            envKey.SetValue("Path", updated, RegistryValueKind.ExpandString);
            BroadcastEnvironmentChange();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeEntry(string entry) =>
        entry.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            _ = SendMessageTimeoutW(HwndBroadcast, WmSettingChange, UIntPtr.Zero, "Environment", SmtoAbortIfHung, 1000, out _);
        }
        catch
        {
            // Best-effort notification.
        }
    }
}
