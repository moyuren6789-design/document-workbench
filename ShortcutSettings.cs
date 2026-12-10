using System.Text.Json;
using Windows.System;

namespace DocumentWorkbench;

internal sealed record ShortcutSettings(string Send, string NewLine, string Import, string Export)
{
    internal static readonly ShortcutSettings Default = new("Enter", "Shift+Enter", "Ctrl+O", "Ctrl+S");
    internal static readonly string[] ChatChoices = ["Enter", "Shift+Enter", "Ctrl+Enter", "Ctrl+Shift+Enter"];
    internal static readonly string[] ImportChoices = ["Ctrl+O", "Ctrl+I", "Ctrl+Shift+O"];
    internal static readonly string[] ExportChoices = ["Ctrl+S", "Ctrl+E", "Ctrl+Shift+S"];
    private static readonly string StoragePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocumentWorkbench", "shortcuts.json");

    internal bool IsValid() => ChatChoices.Contains(Send) && ChatChoices.Contains(NewLine) && Send != NewLine
        && ImportChoices.Contains(Import) && ExportChoices.Contains(Export);

    internal static ShortcutSettings Load()
    {
        try
        {
            ShortcutSettings? stored = JsonSerializer.Deserialize<ShortcutSettings>(File.ReadAllText(StoragePath));
            return stored is not null && stored.IsValid() ? stored : Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return Default;
        }
    }

    internal void Save()
    {
        string folder = Path.GetDirectoryName(StoragePath)!;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, StoragePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static (VirtualKey Key, VirtualKeyModifiers Modifiers) Gesture(string value)
    {
        string[] tokens = value.Split('+');
        VirtualKey key = Enum.Parse<VirtualKey>(tokens[^1]);
        VirtualKeyModifiers modifiers = VirtualKeyModifiers.None;
        if (tokens.Contains("Ctrl"))
            modifiers |= VirtualKeyModifiers.Control;
        if (tokens.Contains("Shift"))
            modifiers |= VirtualKeyModifiers.Shift;
        return (key, modifiers);
    }
}
