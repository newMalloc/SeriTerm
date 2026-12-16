using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;

namespace SeriTerm.App.Services;

public interface IFileDialogService
{
    /// <summary>弹出另存为对话框，取消时返回 null。</summary>
    Task<string?> AskSaveFileAsync(string defaultFileName, string filter, string title);

    /// <summary>弹出打开文件对话框，取消时返回 null。</summary>
    Task<string?> AskOpenFileAsync(string filter, string title);

    /// <summary>弹出文件夹选择对话框，取消时返回 null。</summary>
    Task<string?> AskFolderAsync(string title, string? initialDirectory = null);
}

public sealed class FileDialogService : IFileDialogService
{
    public async Task<string?> AskSaveFileAsync(string defaultFileName, string filter, string title)
    {
        var picker = new FileSavePicker(OwnerId)
        {
            Title = title,
            SuggestedFileName = defaultFileName,
            DefaultFileExtension = Path.GetExtension(defaultFileName),
            ShowOverwritePrompt = true,
        };
        AddChoices(picker.FileTypeChoices, filter);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public async Task<string?> AskOpenFileAsync(string filter, string title)
    {
        var picker = new FileOpenPicker(OwnerId) { Title = title };
        AddChoices(picker.FileTypeChoices, filter);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public async Task<string?> AskFolderAsync(string title, string? initialDirectory = null)
    {
        var picker = new FolderPicker(OwnerId) { Title = title };
        if (Directory.Exists(initialDirectory))
            picker.SuggestedStartFolder = initialDirectory!;

        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private static WindowId OwnerId => App.CurrentWindow?.AppWindow.Id
        ?? throw new InvalidOperationException("文件对话框需要打开的 SeriTerm 窗口。");

    private static void AddChoices(IDictionary<string, IList<string>> choices, string filter)
    {
        var parts = filter.Split('|');
        for (var index = 0; index + 1 < parts.Length; index += 2)
        {
            var extensions = parts[index + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(pattern => pattern == "*.*" ? "*" : pattern.TrimStart('*'))
                .ToList();
            if (extensions.Count > 0)
                choices.Add(parts[index], extensions);
        }
    }
}
