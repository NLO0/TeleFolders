using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>User preferences stored in %APPDATA%\TeleFolders\settings.json.</summary>
public sealed class AppSettings
{
    public bool ShowFolderNames { get; set; } = true;
    public List<string> HiddenFolders { get; set; } = new();
    public int SelectedTab { get; set; }

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeleFolders");

    public static string DefaultPath => Path.Combine(DataDir, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
