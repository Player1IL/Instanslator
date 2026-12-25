using System.IO;
using System.Text.Json;

namespace Instanslator.App;

/// <summary>User choices that outlive the app: %LOCALAPPDATA%\Instanslator\settings.json.</summary>
public sealed record AppSettings(string? ModelsFolder)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Instanslator", "settings.json");

    /// <summary>The saved settings; defaults if there are none or the file can't be read.</summary>
    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings((string?)null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings((string?)null);
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
