namespace CsScenario;

internal sealed record ScenarioPlaylist(string Id, string Map, string[] Scenarios)
{
    internal const int MaxEntries = 64;

    internal void Validate()
    {
        if (Id is null || Id != ScenarioNames.Id(Id)) throw new InvalidDataException("Invalid playlist ID.");
        if (string.IsNullOrWhiteSpace(Map)) throw new InvalidDataException("A playlist needs a map.");
        if (Scenarios is null || Scenarios.Length is < 1 or > MaxEntries)
            throw new InvalidDataException($"A playlist needs between one and {MaxEntries} scenario entries.");
        if (Scenarios.Any(id => id is null || id != ScenarioNames.Id(id)))
            throw new InvalidDataException("Invalid scenario ID in playlist.");
    }
}

internal sealed class ScenarioPlaylistCatalog(string directory, ScenarioCatalog scenarios)
{
    private const int MaxPlaylistsPerMap = 128;

    public string[] List(string map) => ScenarioCatalog.ListSavedIds(MapFolder(map), MaxPlaylistsPerMap);

    public bool Exists(string map, string id) => File.Exists(PathFor(map, id));

    public ScenarioPlaylist Load(string map, string id)
    {
        var playlist = ScenarioCatalog.ReadSaved<ScenarioPlaylist>(PathFor(map, id), "Playlist", id);
        if (playlist.Id != id || !string.Equals(playlist.Map, map, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Playlist '{id}' does not match its saved ID or the current map.");
        playlist.Validate();
        return playlist;
    }

    public void Save(ScenarioPlaylist playlist, bool overwrite)
    {
        playlist.Validate();
        var path = PathFor(playlist.Map, playlist.Id);
        if (File.Exists(path) != overwrite)
            throw new InvalidOperationException(overwrite
                ? $"No playlist '{playlist.Id}' on this map."
                : $"Playlist '{playlist.Id}' already exists. Use .sc add @{playlist.Id} <scenario> or .sc edit @{playlist.Id} <scenarios>.");

        var folder = MapFolder(playlist.Map);
        if (!overwrite && Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json").Take(MaxPlaylistsPerMap).Count() >= MaxPlaylistsPerMap)
            throw new IOException($"This map already has {MaxPlaylistsPerMap} playlists.");

        foreach (var id in playlist.Scenarios.Distinct(StringComparer.Ordinal)) scenarios.Load(playlist.Map, id);
        ScenarioCatalog.WriteSaved(path, playlist, overwrite);
    }

    public int Append(string map, string id, string[] entries, bool allowCreate)
    {
        if (entries.Length == 0) throw new ArgumentException("Name at least one scenario to append.");
        bool exists = Exists(map, id);
        var current = exists || !allowCreate ? Load(map, id) : new ScenarioPlaylist(id, map, []);
        Save(current with { Scenarios = [.. current.Scenarios, .. entries] }, overwrite: exists);
        return current.Scenarios.Length + 1;
    }

    private string MapFolder(string map) => Path.Combine(directory, ScenarioNames.MapDirectory(map));

    private string PathFor(string map, string id) => Path.Combine(MapFolder(map), ScenarioNames.Id(id) + ".json");
}

internal sealed record PlaylistProgress(ScenarioPlaylist Playlist, int Index = 0)
{
    public string Scenario => Playlist.Scenarios[Index];
    public string Position => $"@{Playlist.Id} {Index + 1}/{Playlist.Scenarios.Length}";
    public PlaylistProgress Next() => this with { Index = (Index + 1) % Playlist.Scenarios.Length };
}
