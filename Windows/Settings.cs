using System.Text.Json;

namespace AreaRecorder;

enum AudioMode { None, Mic, System, Both }

static class AudioModeExtensions
{
    public static string Title(this AudioMode m) => m switch
    {
        AudioMode.Mic => "Микрофон",
        AudioMode.System => "Система",
        AudioMode.Both => "Оба",
        _ => "Без звука",
    };

    public static bool UsesMic(this AudioMode m) => m is AudioMode.Mic or AudioMode.Both;
    public static bool UsesSystem(this AudioMode m) => m is AudioMode.System or AudioMode.Both;
}

/// Stored in %APPDATA%\AreaRecorder\settings.json.
sealed class Settings
{
    public AudioMode AudioMode { get; set; } = AudioMode.None;
    public bool WelcomeShown { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AreaRecorder", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch { return new Settings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}
