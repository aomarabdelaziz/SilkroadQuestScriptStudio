using System.Text.Json;

namespace QuestScriptStudio.Shell;

/// <summary>What the studio remembers: %AppData%\QuestScriptStudio\settings.json.</summary>
internal sealed class StudioSettings
{
    public string? LastFile { get; set; }
    public List<string> RecentFiles { get; set; } = [];
    /// <summary>The reference text folder (CharacterData.txt, ItemData.txt, Text*.txt).</summary>
    public string? ReferenceFolder { get; set; }
    public double Width { get; set; } = 1360;
    public double Height { get; set; } = 860;
    public bool Maximized { get; set; }
    public double ListWidth { get; set; } = 300;

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuestScriptStudio", "settings.json");
    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true };

    public static StudioSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, s_json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 10)
            RecentFiles.RemoveRange(10, RecentFiles.Count - 10);
        LastFile = path;
    }
}
