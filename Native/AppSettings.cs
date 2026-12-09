using System.IO;
using System.Text.Json;

namespace MonitorDeck.Native;

public sealed class SavedPicture
{
    public uint? Brightness { get; set; }
    public uint? Contrast { get; set; }
    public uint? Sharpness { get; set; }
    public uint? Volume { get; set; }
    public uint? ColorTemperature { get; set; }
    public string SavedAt { get; set; } = string.Empty;
}

public sealed class AppSettings
{
    public bool StartMinimized { get; set; } = true;
    public bool RestorePicture { get; set; } = true;
    public bool RememberWindow { get; set; } = true;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public string LastPage { get; set; } = "Overview";
    public string LastMonitor { get; set; } = string.Empty;
    public Dictionary<string, SavedPicture> Pictures { get; set; } = new();

    public static string FolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonitorDeck");

    public static string FilePath => Path.Combine(FolderPath, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new AppSettings();
            }

            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            string temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, FilePath, true);
        }
        catch
        {
            // Settings are a convenience; never fail the app over them.
        }
    }

    public SavedPicture? GetPicture(string? monitorKey)
    {
        return !string.IsNullOrWhiteSpace(monitorKey) && Pictures.TryGetValue(monitorKey, out SavedPicture? picture)
            ? picture
            : null;
    }

    public SavedPicture EnsurePicture(string monitorKey)
    {
        if (!Pictures.TryGetValue(monitorKey, out SavedPicture? picture))
        {
            picture = new SavedPicture();
            Pictures[monitorKey] = picture;
        }

        return picture;
    }
}
