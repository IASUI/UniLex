using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace UniLex;

internal sealed class LocalStoreService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _dataDir;
    private readonly string _settingsPath;
    private readonly string _gamesPath;

    public LocalStoreService(string dataDir)
    {
        _dataDir = dataDir;
        _settingsPath = Path.Combine(dataDir, "settings.json");
        _gamesPath = Path.Combine(dataDir, "games.json");
    }

    public UserSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var loaded = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(_settingsPath));
                if (loaded is not null) return loaded;
            }
        }
        catch { }
        return new UserSettings();
    }

    public void SaveSettings(UserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch { }
    }

    public List<ManagedGameRecord> LoadGamesHistory()
    {
        try
        {
            if (File.Exists(_gamesPath))
            {
                var loaded = JsonSerializer.Deserialize<List<ManagedGameRecord>>(File.ReadAllText(_gamesPath));
                if (loaded is not null) return loaded;
            }
        }
        catch { }
        return [];
    }

    public void SaveGamesHistory(List<ManagedGameRecord> games)
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(_gamesPath, JsonSerializer.Serialize(games, JsonOpts));
        }
        catch { }
    }
}
