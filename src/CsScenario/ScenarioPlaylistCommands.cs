using System.Globalization;
using System.Text.Json;
using CounterStrikeSharp.API.Core;

namespace CsScenario;

public sealed partial class CsScenarioPlugin
{
    private readonly Dictionary<ulong, PlaylistProgress> _playlistProgress = new();
    private readonly Dictionary<ulong, PlaylistEditor> _playlistEditors = new();
    private ScenarioPlaylistCatalog _playlists = null!;

    private void ManagePlaylists(CCSPlayerController player, string map, string[] args)
    {
        RequireLength(args, 1, ScenarioPlaylist.MaxEntries + 2, "playlist [name]");
        var editor = GetPlaylistEditor(player.SteamID, map);
        if (args.Length == 1)
        {
            var ids = _playlists.List(map);
            if (ids.Length == 0) Say(player, $"No saved playlists on {map}. Use .sc playlist <name> to start one.");
            foreach (var group in ids.Chunk(4)) Say(player, string.Join(", ", group.Select(savedId => $"@{savedId}")));
            if (editor.Selected is { } selected) Say(player, $"Selected @{selected}.");
            return;
        }

        var id = PlaylistId(args[1]);
        if (args.Length == 2)
        {
            var playlist = _playlists.Exists(map, id) ? _playlists.Load(map, id) : null;
            editor.Select(id, newPlaylist: playlist == null);
            Say(player, playlist?.Scenarios.Length switch
            {
                null => $"Selected new playlist @{id}. Its first addition saves it.",
                0 => $"Selected empty playlist @{id}. Use .sc add <scenario> to add a drill.",
                var count => $"Selected @{id} with {count} entries. Use .sc run to start."
            });
            Say(player, editor.LastScenario is { } recent ? $".sc add adds '{recent}'." : "Use .sc add <scenario> to add a saved drill.");
            if (playlist != null)
                foreach (var group in playlist.Scenarios.Select((scenario, index) => $"{index + 1}. {scenario}").Chunk(4))
                    Say(player, string.Join(" | ", group));
            return;
        }

        SavePlaylist(player, new ScenarioPlaylist(id, map, PlaylistEntries(args)), overwrite: false);
        editor.Select(id, newPlaylist: false);
    }

    private void AddToPlaylist(CCSPlayerController player, string map, string[] args)
    {
        RequireLength(args, 1, ScenarioPlaylist.MaxEntries + 2, "add [scenario]");
        var editor = GetPlaylistEditor(player.SteamID, map);
        bool explicitName = args.ElementAtOrDefault(1)?.StartsWith('@') == true;
        var id = explicitName ? PlaylistId(args[1]) : editor.RequireSelection();
        var entries = PlaylistEntries(args, explicitName ? 2 : 1);
        if (entries.Length == 0) entries = [editor.RequireLastScenario()];

        int position = _playlists.Append(map, id, entries, editor.CanCreate(id));
        editor.MarkSaved(id);
        var drills = entries.Length == 1 ? $"'{entries[0]}' at position {position}" : $"{entries.Length} drills from position {position}";
        var hint = position == 1 && editor.Selected == id ? " Use .sc run to start." : "";
        Say(player, $"Added {drills} to @{id}.{hint}");
    }

    private void EditPlaylist(CCSPlayerController player, string map, string verb, string[] args)
    {
        switch (verb)
        {
            case "edit":
                RequireLength(args, 3, ScenarioPlaylist.MaxEntries + 2, "edit @<name> <scenario> [scenario ...]");
                SavePlaylist(player, new ScenarioPlaylist(PlaylistId(args[1]), map, PlaylistEntries(args)), overwrite: true);
                break;
            case "remove":
            case "move":
            {
                bool move = verb == "move";
                int count = move ? 4 : 3;
                RequireLength(args, count, count, move ? "move @<name> <from> <to>" : "remove @<name> <position>");
                var playlist = _playlists.Load(map, PlaylistId(args[1]));
                var entries = playlist.Scenarios.ToList();
                int from = PlaylistIndex(args[2], entries.Count);
                int to = move ? PlaylistIndex(args[3], entries.Count) : 0;
                var entry = entries[from];
                entries.RemoveAt(from);
                if (move) entries.Insert(to, entry);
                SavePlaylist(player, playlist with { Scenarios = entries.ToArray() }, overwrite: true);
                break;
            }
        }
    }

    private void SavePlaylist(CCSPlayerController player, ScenarioPlaylist playlist, bool overwrite)
    {
        _playlists.Save(playlist, overwrite);
        GetPlaylistEditor(player.SteamID, playlist.Map).MarkSaved(playlist.Id);
        Say(player, $"Saved @{playlist.Id} with {playlist.Scenarios.Length} entries. Use .sc play @{playlist.Id} to start at the first one.");
    }

    private void RunSelectedPlaylist(CCSPlayerController player, string map)
    {
        var editor = GetPlaylistEditor(player.SteamID, map);
        var id = editor.RequireSelection();
        if (editor.CanCreate(id) && !_playlists.Exists(map, id))
            throw new InvalidOperationException($"@{id} has no entries yet. Use .sc add <scenario> first.");
        PlaySelected(player, map, "play", $"@{id}");
    }

    private void PlaySelected(CCSPlayerController player, string map, string verb, string? selection)
    {
        RequireAttemptOwner(player);

        PlaylistProgress? progress = null;
        if (verb == "play" && selection?.StartsWith('@') == true)
        {
            var playlist = _playlists.Load(map, PlaylistId(selection));
            if (playlist.Scenarios.Length == 0)
                throw new InvalidOperationException($"@{playlist.Id} has no entries. Use .sc add @{playlist.Id} <scenario> first.");
            progress = new PlaylistProgress(playlist);
            GetPlaylistEditor(player.SteamID, map).MarkSaved(progress.Playlist.Id);
        }
        else if (verb != "play" && _playlistProgress.TryGetValue(player.SteamID, out var current) &&
            string.Equals(current.Playlist.Map, map, StringComparison.OrdinalIgnoreCase))
            progress = verb == "next" ? current.Next() : current;

        if (progress == null)
        {
            Start(player, _catalog.Load(map, SelectScenario(player, map, verb, selection)));
            _playlistProgress.Remove(player.SteamID);
            return;
        }

        ScenarioDefinition definition;
        try { definition = _catalog.Load(map, progress.Scenario); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidDataException($"{progress.Position} could not load '{progress.Scenario}'. {ex.Message} Use .sc play @{progress.Playlist.Id} after editing the playlist.", ex);
        }

        Start(player, definition, progress);
        _playlistProgress[player.SteamID] = progress;
    }

    private void ForgetDeletedPlaylistScenario(string map, string id)
    {
        foreach (var editor in _playlistEditors.Values)
            if (editor.LastScenario == id && string.Equals(editor.Map, map, StringComparison.OrdinalIgnoreCase))
                editor.LastScenario = null;

        foreach (var (steamId, progress) in _playlistProgress.ToArray())
        {
            var playlist = progress.Playlist;
            if (!string.Equals(playlist.Map, map, StringComparison.OrdinalIgnoreCase) || !playlist.Scenarios.Contains(id)) continue;
            if (progress.Scenario == id)
                _playlistProgress.Remove(steamId);
            else
            {
                int removedBefore = playlist.Scenarios.Take(progress.Index).Count(entry => entry == id);
                _playlistProgress[steamId] = new PlaylistProgress(playlist.WithoutScenario(id), progress.Index - removedBefore);
            }
        }
    }

    private static string PlaylistId(string value) => ScenarioNames.Id(value.StartsWith('@') ? value[1..] : value);

    private static string[] PlaylistEntries(string[] args, int start = 2) => args.Skip(start).Select(ScenarioNames.Id).ToArray();

    private static int PlaylistIndex(string value, int count) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var position) && position >= 1 && position <= count
            ? position - 1 : throw new ArgumentException($"Use a playlist position from 1 to {count}. Use .sc playlist <name> to see positions.");

    private PlaylistEditor GetPlaylistEditor(ulong steamId, string map)
    {
        if (!_playlistEditors.TryGetValue(steamId, out var editor) || !string.Equals(editor.Map, map, StringComparison.OrdinalIgnoreCase))
            _playlistEditors[steamId] = editor = new PlaylistEditor(map);
        return editor;
    }

    private sealed class PlaylistEditor(string map)
    {
        private bool _newPlaylist;
        public string Map { get; } = map;
        public string? Selected { get; private set; }
        public string? LastScenario { get; set; }

        public void Select(string id, bool newPlaylist)
        {
            Selected = id;
            _newPlaylist = newPlaylist;
        }

        public bool CanCreate(string id) => Selected == id && _newPlaylist;

        public void MarkSaved(string id)
        {
            if (Selected == id) _newPlaylist = false;
        }

        public string RequireSelection() => Selected ?? throw new InvalidOperationException("Select a playlist with .sc playlist <name> first.");

        public string RequireLastScenario() => LastScenario ?? throw new InvalidOperationException("Name a saved drill with .sc add <scenario>.");
    }
}
