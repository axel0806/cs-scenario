using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsScenario;

public sealed partial class CsScenarioPlugin
{
    private const string BotUsage = "bot <id> <passive|defender|replay> <stand|crouch> <target|support> <weapon|none|recorded> [recording]";
    private readonly Dictionary<ulong, Draft> _drafts = new();

    private HookResult OnChat(CCSPlayerController? player, CommandInfo command)
    {
        var words = command.GetArg(1).Trim().Trim('"').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !(words[0].Equals(".sc", StringComparison.OrdinalIgnoreCase) ||
            words[0].Equals(".scenario", StringComparison.OrdinalIgnoreCase)))
            return HookResult.Continue;
        Execute(player, words[1..]);
        return HookResult.Handled;
    }

    private void Execute(CCSPlayerController? player, string[] args)
    {
        if (player is not { IsValid: true, IsBot: false }) return;
        if (!AdminManager.PlayerHasPermissions(player, Permission))
        {
            Say(player, "Admin only.");
            return;
        }

        try
        {
            var verb = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
            if (verb is "help" or "status")
            {
                if (verb == "status") Status(player);
                else PrintHelp(player, args.ElementAtOrDefault(1));
                return;
            }
            if (verb == "stop")
            {
                RequireLength(args, 1, 1, "stop");
                RequireAttemptOwner(player);
                Finish(player, _attempt != null ? "Scenario stopped." : "No scenario is running.");
                return;
            }
            if (verb == "recordcancel")
            {
                RequireLength(args, 1, 1, "recordcancel");
                _recordings.Cancel(player);
                Say(player, "Recording cancelled.");
                return;
            }
            if (!ScenarioBots.InPractice()) throw new InvalidOperationException("Enter MatchZy practice with .prac first.");

            RunCommand(player, Server.MapName, verb, args);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or
            UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Say(player, ex.Message);
        }
        catch (Exception ex)
        {
            Log(ex);
            Say(player, "Command failed. Check the server log for details.");
        }
    }

    private void RunCommand(CCSPlayerController player, string map, string verb, string[] args)
    {
        switch (verb)
        {
            case "new":
            {
                RequireLength(args, 2, 2, "new <id>");
                var id = ScenarioNames.Id(args[1]);
                if (_catalog.List(map).Contains(id)) throw new InvalidOperationException($"'{id}' already exists. Use .sc edit {id}.");
                _drafts[player.SteamID] = new Draft(new ScenarioDefinition(id, map, ScenarioPoint.Capture(player), [],
                    ScenarioDefinition.DefaultPlayerLoadout), false);
                Say(player, $"Draft '{id}' created with your current position and facing.");
                break;
            }
            case "edit":
            {
                if (args.ElementAtOrDefault(1)?.StartsWith('@') == true)
                {
                    EditPlaylist(player, map, verb, args);
                    break;
                }
                RequireLength(args, 2, 2, "edit <id>");
                var id = ScenarioNames.Id(args[1]);
                _drafts[player.SteamID] = new Draft(_catalog.Load(map, id), true);
                Say(player, $"Editing '{id}'. Use .sc save to keep changes.");
                break;
            }
            case "player":
            {
                RequireLength(args, 1, 1, "player");
                var draft = GetDraft(player);
                draft.Definition = draft.Definition with { PlayerStart = ScenarioPoint.Capture(player) };
                Say(player, "Trainee position and facing captured.");
                break;
            }
            case "bot":
            case "target":
            case "support":
            case "defender":
            case "replay":
            {
                var recent = verb == "replay" && args.Length == 1 ? _recordings.RecentRecording(player, map) : null;
                SetBot(player, map, ExpandBotPreset(verb, args, recent), implicitId: verb == "replay" && args.Length <= 2);
                break;
            }
            case "remove":
            {
                if (args.ElementAtOrDefault(1)?.StartsWith('@') == true)
                {
                    EditPlaylist(player, map, verb, args);
                    break;
                }
                RequireLength(args, 2, 2, "remove <bot-id>");
                var id = ScenarioNames.Id(args[1]);
                var draft = GetDraft(player);
                if (draft.Definition.Bots.RemoveAll(bot => bot.Id == id) == 0)
                    throw new InvalidOperationException($"The draft has no bot '{id}'.");
                if (draft.SelectedReplay == id) draft.SelectedReplay = null;
                Say(player, $"Removed '{id}' from the draft.");
                break;
            }
            case "weapon":
            {
                RequireLength(args, 2, 2, "weapon <weapon_name|default|keep>");
                var weapon = args[1].Equals(ScenarioDefinition.DefaultPlayerLoadout, StringComparison.OrdinalIgnoreCase)
                    ? ScenarioDefinition.DefaultPlayerLoadout : WeaponArgument(args[1], "keep");
                var draft = GetDraft(player);
                draft.Definition = draft.Definition with { PlayerWeapon = weapon };
                Say(player, $"Trainee weapon set to '{weapon}'.");
                break;
            }
            case "limit":
            {
                RequireLength(args, 2, 2, "limit <seconds>");
                if (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
                    seconds is < 1 or > ScenarioDefinition.MaxTimeLimit)
                    throw new ArgumentException($"Use 1–{ScenarioDefinition.MaxTimeLimit} seconds.");
                var draft = GetDraft(player);
                draft.Definition = draft.Definition with { TimeLimit = seconds };
                Say(player, $"Time limit set to {seconds}s.");
                break;
            }
            case "save":
            {
                RequireLength(args, 1, 1, "save");
                var draft = GetDraft(player);
                _catalog.Save(draft.Definition, draft.Overwrite);
                draft.Overwrite = true;
                GetPlaylistEditor(player.SteamID, draft.Definition.Map).LastScenario = draft.Definition.Id;
                Say(player, $"Saved '{draft.Definition.Id}'.");
                break;
            }
            case "delete":
                RequireLength(args, 2, 2, "delete <scenario-id>");
                DeleteScenario(player, map, ScenarioNames.Id(args[1]));
                break;
            case "list":
            {
                RequireLength(args, 1, 1, "list");
                var ids = _catalog.List(map);
                if (ids.Length == 0) Say(player, $"No saved scenarios on {map}.");
                foreach (var group in ids.Chunk(4)) Say(player, string.Join(", ", group));
                break;
            }
            case "playlist":
                ManagePlaylists(player, map, args);
                break;
            case "add":
                AddToPlaylist(player, map, args);
                break;
            case "move":
                EditPlaylist(player, map, verb, args);
                break;
            case "run":
                RequireLength(args, 1, 1, "run");
                RunSelectedPlaylist(player, map);
                break;
            case "play":
            case "retry":
            case "next":
            {
                RequireLength(args, 1, verb == "play" ? 2 : 1, verb == "play" ? "play [id|@playlist]" : verb);
                PlaySelected(player, map, verb, args.ElementAtOrDefault(1));
                break;
            }
            case "trim":
                RequireLength(args, 2, 2, "trim <on|off>");
                _recordings.SetTrim(player.SteamID, ParseChoice(args[1], "on", "off"));
                Say(player, $"Automatic trimming {args[1]} for your next recordings on this map.");
                break;
            case "postreplay":
            case "difficulty":
            {
                var draft = GetDraft(player);
                var bot = draft.Configure(verb, args);
                Say(player, $"'{bot.Id}' after replay: {bot.PostReplay.ToString().ToLowerInvariant()}, expert ({bot.ReactionMs} ms). Use .sc save.");
                break;
            }
            case "record":
                RequireLength(args, 2, 2, "record <name>");
                if (_attempt != null) throw new InvalidOperationException("Stop the current scenario before recording.");
                _recordings.Begin(player, map, args[1], ScenarioPoint.Capture(player), Server.CurrentTime);
                Say(player, $"Recording (trim {(_recordings.TrimEnabled(player.SteamID) ? "on" : "off")}). Use .sc recordstop to save the take.");
                break;
            case "recordstop":
                RequireLength(args, 1, 1, "recordstop");
                Say(player, $"Saved recording '{_recordings.Finish(player)}'. Use .sc replay to add it to your draft.");
                break;
            case "import":
                RequireLength(args, 2, 2, "import <name>");
                Say(player, $"Imported BotReplay recording '{_recordings.ImportBotReplay(player, map, args[1])}'. Use .sc replay to add it to your draft.");
                break;
            default:
                throw new ArgumentException("Unknown action. Use .sc help.");
        }
    }

    private void DeleteScenario(CCSPlayerController player, string map, string id)
    {
        bool running = _attempt is { } attempt && attempt.Definition.Id == id &&
            string.Equals(attempt.Definition.Map, map, StringComparison.OrdinalIgnoreCase);
        if (running) RequireAttemptOwner(player);

        _playlists.DeleteScenario(map, id);
        if (running) CloseAttempt();

        foreach (var steamId in _drafts.Where(entry => entry.Value.Overwrite && entry.Value.Definition.Id == id &&
            string.Equals(entry.Value.Definition.Map, map, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Key).ToArray())
            _drafts.Remove(steamId);
        foreach (var steamId in _last.Where(entry => entry.Value == id).Select(entry => entry.Key).ToArray())
            _last.Remove(steamId);
        ForgetDeletedPlaylistScenario(map, id);

        Say(player, $"Deleted scenario '{id}' from {map}.{(running ? " Active attempt stopped." : "")}");
    }

    private static string[] ExpandBotPreset(string verb, string[] args, string? recent)
    {
        switch (verb)
        {
            case "target":
            case "support":
                RequireLength(args, 2, 3, $"{verb} <id> [stand|crouch]");
                var defaultPose = verb == "support" ? "crouch" : "stand";
                return ["bot", args[1], "passive", args.ElementAtOrDefault(2) ?? defaultPose, verb, "none"];
            case "defender":
            {
                RequireLength(args, 2, 4, "defender <id> [weapon] [stand|crouch]");
                var weaponOrPose = args.ElementAtOrDefault(2)?.ToLowerInvariant();
                var poseOnly = args.Length == 3 && weaponOrPose is "stand" or "crouch";
                var weapon = poseOnly ? "ak47" : weaponOrPose ?? "ak47";
                var pose = args.ElementAtOrDefault(3) ?? (poseOnly ? weaponOrPose! : "stand");
                return ["bot", args[1], "defender", pose, "target", weapon];
            }
            case "replay":
            {
                RequireLength(args, 1, 4, "replay [recording] or .sc replay <id> <recording> [weapon|none]");
                var recording = args.Length >= 3 ? args[2] : args.ElementAtOrDefault(1) ?? recent ??
                    throw new InvalidOperationException("Use .sc replay <recording> for a saved take.");
                var id = args.Length >= 3 ? args[1] : recording;
                return ["bot", id, "replay", "stand", "target", args.ElementAtOrDefault(3) ?? ScenarioBot.RecordedLoadout, recording];
            }
            default:
                return args;
        }
    }

    private void SetBot(CCSPlayerController player, string map, string[] args, bool implicitId)
    {
        RequireLength(args, 6, 7, BotUsage);
        var draft = GetDraft(player);
        var id = ScenarioNames.Id(args[1]);
        var behavior = args[2].ToLowerInvariant() switch
        {
            "passive" => BotBehavior.Passive,
            "defender" => BotBehavior.Defender,
            "replay" => BotBehavior.Replay,
            _ => throw new ArgumentException($"Usage: .sc {BotUsage}")
        };
        var crouch = ParseChoice(args[3], "crouch", "stand");
        var target = ParseChoice(args[4], "target", "support");
        var weapon = args[5].Equals(ScenarioBot.RecordedLoadout, StringComparison.OrdinalIgnoreCase)
            ? ScenarioNames.BotWeapon(args[5], behavior) : WeaponArgument(args[5], "none");
        if (behavior == BotBehavior.Defender && weapon == "none") throw new ArgumentException("A defender needs a firearm.");
        if ((behavior == BotBehavior.Replay) != (args.Length == 7)) throw new ArgumentException($"Usage: .sc {BotUsage}");

        var replay = args.Length == 7 ? ScenarioNames.Id(args[6]) : null;
        var bots = draft.Definition.Bots;
        var index = bots.FindIndex(existing => existing.Id == id);
        if (implicitId && index >= 0)
        {
            if (bots[index].Replay != replay)
                throw new InvalidOperationException($"'{id}' is already used by another bot. Use .sc replay <new-id> {replay}.");
            draft.SelectedReplay = id;
            Say(player, $"Recording '{replay}' is already assigned to '{id}' in this draft. Use .sc save.");
            return;
        }

        var track = replay == null ? null : _recordings.Load(map, replay);
        var recordedGear = weapon == ScenarioBot.RecordedLoadout
            ? ScenarioReplayLoadout.ForTrack(track!, player.TeamNum == (byte)CsTeam.CounterTerrorist) : [];
        var bot = new ScenarioBot(id, track?.Start ?? ScenarioPoint.Capture(player), behavior, crouch, target, weapon, replay);
        bot = ScenarioBot.ConfigureReplay(bot, index >= 0 ? bots[index] : null);
        if (index >= 0) bots[index] = bot;
        else if (bots.Count < ScenarioDefinition.MaxBots) bots.Add(bot);
        else throw new InvalidOperationException($"A scenario supports up to {ScenarioDefinition.MaxBots} bots.");
        if (replay != null) draft.SelectedReplay = id;
        else if (draft.SelectedReplay == id) draft.SelectedReplay = null;

        var placement = replay == null ? "your current position" : $"recording '{replay}'";
        var role = target ? "target" : "support";
        var posture = crouch ? "crouched" : "standing";
        var loadout = weapon switch
        {
            "none" => "unarmed",
            ScenarioBot.RecordedLoadout when recordedGear.Length == 0 => "unarmed",
            ScenarioBot.RecordedLoadout => $"with {string.Join(", ", recordedGear.Select(item => item["weapon_".Length..]))}",
            _ => $"with {weapon}"
        };
        Say(player, $"Draft bot '{id}' is a {posture} {args[2].ToLowerInvariant()} {role}, {loadout}, from {placement}. Use .sc save.");
        if (replay != null && bot.PostReplay != PostReplayMode.Hold && weapon == ScenarioBot.RecordedLoadout &&
            !track!.RecordedWeaponDefinitions().Any(ScenarioReplayLoadout.IsFirearm))
            Say(player, $"No firearm in this take. For combat use .sc replay {id} {replay} ak47.");
    }

    private static string WeaponArgument(string value, string sentinel)
    {
        var weapon = value.ToLowerInvariant();
        if (weapon == sentinel || weapon.StartsWith("weapon_", StringComparison.Ordinal))
            return ScenarioNames.Weapon(weapon, sentinel);
        if (weapon is "stand" or "crouch" or "target" or "support" or "keep" or "none" or ScenarioBot.RecordedLoadout)
            throw new ArgumentException($"Use a weapon name such as ak47 or '{sentinel}'.");
        return ScenarioNames.Weapon($"weapon_{weapon}", sentinel);
    }

    private string SelectScenario(CCSPlayerController player, string map, string verb, string? id)
    {
        if (id != null) return ScenarioNames.Id(id);
        _last.TryGetValue(player.SteamID, out var previous);
        if (verb == "retry") return previous ?? throw new InvalidOperationException("Play a scenario first.");

        var ids = _catalog.List(map);
        if (ids.Length == 0) throw new InvalidOperationException($"No saved scenarios on {map}.");
        if (verb == "play") return ids[Random.Shared.Next(ids.Length)];
        var index = previous == null ? -1 : Array.IndexOf(ids, previous);
        return ids[(index + 1) % ids.Length];
    }

    private Draft GetDraft(CCSPlayerController player) => _drafts.TryGetValue(player.SteamID, out var draft)
        ? draft : throw new InvalidOperationException("Use .sc new <id> or .sc edit <id> first.");

    private void RequireAttemptOwner(CCSPlayerController player)
    {
        if (_attempt != null && !_attempt.IsOwner(player)) throw new InvalidOperationException("Another admin owns the current scenario.");
    }

    private void Status(CCSPlayerController player)
    {
        var attempt = _attempt;
        var activity = attempt != null ? $"'{attempt.Definition.Id}' is {attempt.Phase.ToString().ToLowerInvariant()}" : "No scenario active";
        Say(player, $"{activity}. Practice: {(ScenarioBots.InPractice() ? "on" : "off")}. BotController: {(ScenarioRecordings.NativeReady() ? "ready" : "unavailable")}.");
        if (_drafts.TryGetValue(player.SteamID, out var draft))
            Say(player, $"Draft '{draft.Definition.Id}' has {draft.Definition.Bots.Count} bots on {draft.Definition.Map}.");
        if (_playlistProgress.TryGetValue(player.SteamID, out var progress))
            Say(player, $"{progress.Position} · {progress.Scenario}");
        if (_playlistEditors.TryGetValue(player.SteamID, out var editor) && editor.Selected is { } selected)
            Say(player, $"Selected playlist @{selected}.");
        if (_recordings.IsRecording) Say(player, "A recording is in progress or awaiting save.");
    }

    private static void PrintHelp(CCSPlayerController player, string? topic)
    {
        if (string.Equals(topic, "playlist", StringComparison.OrdinalIgnoreCase))
        {
            Say(player, ".sc playlist warmup selects a playlist for editing. Use .sc playlist to list saved playlists.");
            Say(player, ".sc add adds your last saved or started drill. Use .sc add <scenario> to pick one.");
            Say(player, ".sc run starts the selected playlist. Use .sc next or .sc retry.");
            Say(player, ".sc play @warmup starts a named playlist. Use .sc move, .sc remove or .sc edit with @warmup for edits.");
            Say(player, ".sc move @warmup <from> <to> | .sc remove @warmup <position> | .sc edit @warmup <scenarios>");
            return;
        }
        if (string.Equals(topic, "bot", StringComparison.OrdinalIgnoreCase))
        {
            Say(player, ".sc target <id> [stand|crouch] or .sc support <id> [stand|crouch]");
            Say(player, "Targets stand by default. Supports crouch by default.");
            Say(player, ".sc defender <id> [weapon] [stand|crouch] defaults to an AK-47.");
            Say(player, ".sc replay [recording] adds your latest or named take with recorded gear.");
            Say(player, ".sc replay <id> <recording> [weapon|none] sets a custom bot ID.");
            Say(player, ".sc postreplay <hold|defend|combat> [id] | .sc difficulty expert [id] [120-180 ms]");
            Say(player, $".sc {BotUsage}");
            return;
        }

        Say(player, ".sc new <id> | edit <id> | player | save");
        Say(player, ".sc target wide | defender corner | support base | replay");
        Say(player, ".sc help bot for full bot syntax. Use .sc remove <bot-id> to remove a draft bot.");
        Say(player, ".sc delete <scenario-id> permanently deletes a saved scenario and removes it from playlists.");
        Say(player, ".sc list | play [id|@playlist] | retry | next | stop | status");
        Say(player, ".sc playlist <name> | add [scenario] | run | help playlist");
        Say(player, ".sc weapon <weapon|default|keep> | limit <seconds>");
        Say(player, "New drafts give the trainee a knife and a Glock on T or a USP-S on CT.");
        Say(player, ".sc record <name> | recordstop | recordcancel | import <name>");
        Say(player, ".sc trim on|off | postreplay hold|defend|combat [id] | difficulty expert [id] [ms]");
    }

    private static bool ParseChoice(string input, string yes, string no) => input.ToLowerInvariant() switch
    {
        var value when value == yes => true,
        var value when value == no => false,
        _ => throw new ArgumentException($"Use '{yes}' or '{no}'.")
    };

    private static void RequireLength(string[] args, int minimum, int maximum, string usage)
    {
        if (args.Length < minimum || args.Length > maximum) throw new ArgumentException($"Usage: .sc {usage}");
    }

    internal sealed class Draft(ScenarioDefinition definition, bool overwrite)
    {
        public ScenarioDefinition Definition { get; set; } = definition;
        public bool Overwrite { get; set; } = overwrite;
        public string? SelectedReplay { get; set; }

        public ScenarioBot Configure(string verb, string[] args)
        {
            bool mode = verb == "postreplay";
            RequireLength(args, 2, mode ? 3 : 4, mode ? "postreplay <hold|defend|combat> [id]" : "difficulty expert [id] [ms]");
            var bots = Definition.Bots;
            var id = args.Length >= 3 ? ScenarioNames.Id(args[2]) : SelectedReplay;
            if (id == null && bots.Count(b => b.Replay != null) == 1) id = bots.Single(b => b.Replay != null).Id;
            int index = bots.FindIndex(b => b.Id == id && b.Replay != null);
            if (index < 0) throw new ArgumentException("Select a replay bot by ID or add one with .sc replay first.");
            var bot = bots[index];
            if (mode)
            {
                var choice = args[1].ToLowerInvariant() switch
                {
                    "hold" => PostReplayMode.Hold,
                    "defend" => PostReplayMode.Defend,
                    "combat" => PostReplayMode.Combat,
                    _ => throw new ArgumentException("Use hold, defend or combat.")
                };
                bot = bot with { PostReplay = choice };
            }
            else
            {
                int ms = 150;
                if (!args[1].Equals("expert", StringComparison.OrdinalIgnoreCase) ||
                    args.Length == 4 && (!int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out ms) || ms is < 120 or > 180))
                    throw new ArgumentException("Use .sc difficulty expert [id] [120-180].");
                bot = bot with { ReactionMs = ms };
            }
            SelectedReplay = id;
            return bots[index] = bot;
        }
    }
}
