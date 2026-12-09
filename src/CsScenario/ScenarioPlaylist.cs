using System.Text.Json;

namespace CsScenario;

internal sealed record ScenarioPlaylist(string Id, string Map, string[] Scenarios)
{
    internal const int MaxEntries = 64;

    internal void Validate(bool allowEmpty = false)
    {
        if (Id is null || Id != ScenarioNames.Id(Id)) throw new InvalidDataException("Invalid playlist ID.");
        if (string.IsNullOrWhiteSpace(Map)) throw new InvalidDataException("A playlist needs a map.");
        if (Scenarios is null || Scenarios.Length > MaxEntries)
            throw new InvalidDataException($"A playlist needs a scenario list with up to {MaxEntries} entries.");
        if (!allowEmpty && Scenarios.Length == 0) throw new InvalidDataException("A playlist needs at least one scenario entry.");
        if (Scenarios.Any(id => id is null || id != ScenarioNames.Id(id)))
            throw new InvalidDataException("Invalid scenario ID in playlist.");
    }

    public ScenarioPlaylist WithoutScenario(string id) => this with { Scenarios = Scenarios.Where(entry => entry != id).ToArray() };
}

internal sealed class ScenarioPlaylistCatalog(string directory, ScenarioCatalog scenarios)
{
    private const int MaxPlaylistsPerMap = 128;

    public string[] List(string map) => ScenarioCatalog.ListSavedIds(MapFolder(map), MaxPlaylistsPerMap);

    public bool Exists(string map, string id) => File.Exists(PathFor(map, id));

    public ScenarioPlaylist Load(string map, string id)
    {
        ScenarioPlaylist playlist;
        try { playlist = ScenarioCatalog.ReadSaved<ScenarioPlaylist>(PathFor(map, id), "Playlist", id); }
        catch (JsonException ex) { throw new InvalidDataException($"Playlist '@{id}' has invalid JSON. {ex.Message}", ex); }
        if (playlist.Id != id || !string.Equals(playlist.Map, map, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Playlist '{id}' does not match its saved ID or the current map.");
        playlist.Validate(allowEmpty: true);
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

    public void DeleteScenario(string map, string id)
    {
        if (!scenarios.Exists(map, id)) throw new InvalidOperationException($"No scenario '{id}' on this map.");

        var affected = List(map).Select(name => Load(map, name)).Where(playlist => playlist.Scenarios.Contains(id)).ToArray();
        var replaced = new Stack<ScenarioPlaylist>();
        try
        {
            foreach (var playlist in affected)
            {
                Replace(playlist.WithoutScenario(id));
                replaced.Push(playlist);
            }
            scenarios.Delete(map, id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var unrestored = new List<string>();
            foreach (var playlist in replaced)
            {
                try { Replace(playlist); }
                catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
                {
                    unrestored.Add($"@{playlist.Id}");
                }
            }
            if (unrestored.Count > 0)
                throw new IOException($"Could not delete '{id}' or restore {string.Join(", ", unrestored)}. {ex.Message}", ex);
            throw;
        }
    }

    private void Replace(ScenarioPlaylist playlist) =>
        ScenarioCatalog.WriteSaved(PathFor(playlist.Map, playlist.Id), playlist, overwrite: true);

    private string MapFolder(string map) => Path.Combine(directory, ScenarioNames.MapDirectory(map));

    private string PathFor(string map, string id) => Path.Combine(MapFolder(map), ScenarioNames.Id(id) + ".json");
}

internal sealed record PlaylistProgress(ScenarioPlaylist Playlist, int Index = 0)
{
    public string Scenario => Playlist.Scenarios[Index];
    public string Position => $"@{Playlist.Id} {Index + 1}/{Playlist.Scenarios.Length}";
    public PlaylistProgress Next() => this with { Index = (Index + 1) % Playlist.Scenarios.Length };
}
