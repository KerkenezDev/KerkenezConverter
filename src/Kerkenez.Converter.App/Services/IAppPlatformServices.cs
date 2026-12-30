using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Kerkenez.Converter.App.Services;

public interface IClipboardService
{
    void SetText(string text);
}

public interface IDialogService
{
    IReadOnlyList<string> PickFiles(IReadOnlyList<string> extensions);
    string? PickFolder(string? initialDirectory = null);
}

public sealed class WpfClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        Clipboard.SetText(text ?? string.Empty);
    }
}

public sealed class WpfDialogService : IDialogService
{
    public IReadOnlyList<string> PickFiles(IReadOnlyList<string> extensions)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Select files to convert"
        };

        if (extensions is { Count: > 0 })
        {
            var patterns = extensions
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => e.StartsWith('.') ? "*" + e : "*." + e)
                .ToArray();

            if (patterns.Length > 0)
            {
                var joined = string.Join(";", patterns);
                dialog.Filter = $"Supported files ({joined})|{joined}|All files (*.*)|*.*";
            }
        }

        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    public string? PickFolder(string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select folder"
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
