using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;

namespace CsScenario;

public sealed partial class CsScenarioPlugin
{
    private readonly Dictionary<ulong, Draft> _drafts = new();

    private HookResult OnChat(CCSPlayerController? player, CommandInfo command)
    {
        var words = command.GetArg(1).Trim().Trim('"').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !words[0].Equals(".scenario", StringComparison.OrdinalIgnoreCase))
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
                else PrintHelp(player);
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
                if (_catalog.List(map).Contains(id)) throw new InvalidOperationException($"'{id}' already exists. Use .scenario edit {id}.");
                _drafts[player.SteamID] = new Draft(new ScenarioDefinition(id, map, ScenarioPoint.Capture(player), []), false);
                Say(player, $"Draft '{id}' created with your current position and facing.");
                break;
            }
            case "edit":
            {
                RequireLength(args, 2, 2, "edit <id>");
                var id = ScenarioNames.Id(args[1]);
                _drafts[player.SteamID] = new Draft(_catalog.Load(map, id), true);
                Say(player, $"Editing '{id}'. Use .scenario save to keep changes.");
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
                SetBot(player, map, args);
                break;
            case "remove":
            {
                RequireLength(args, 2, 2, "remove <bot-id>");
                var id = ScenarioNames.Id(args[1]);
                if (GetDraft(player).Definition.Bots.RemoveAll(bot => bot.Id == id) == 0)
                    throw new InvalidOperationException($"The draft has no bot '{id}'.");
                Say(player, $"Removed '{id}' from the draft.");
                break;
            }
            case "weapon":
            {
                RequireLength(args, 2, 2, "weapon <weapon_name|keep>");
                var weapon = ScenarioNames.Weapon(args[1], "keep");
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
                Say(player, $"Saved '{draft.Definition.Id}'.");
                break;
            }
            case "list":
            {
                RequireLength(args, 1, 1, "list");
                var ids = _catalog.List(map);
                if (ids.Length == 0) Say(player, $"No saved scenarios on {map}.");
                foreach (var group in ids.Chunk(4)) Say(player, string.Join(", ", group));
                break;
            }
            case "play":
            case "retry":
            case "next":
            {
                RequireLength(args, 1, verb == "play" ? 2 : 1, verb == "play" ? "play [id]" : verb);
                RequireAttemptOwner(player);
                var id = SelectScenario(player, map, verb, args.ElementAtOrDefault(1));
                Start(player, _catalog.Load(map, id));
                break;
            }
            case "record":
                RequireLength(args, 2, 2, "record <name>");
                if (_attempt != null) throw new InvalidOperationException("Stop the current scenario before recording.");
                _recordings.Begin(player, map, args[1], ScenarioPoint.Capture(player), Server.CurrentTime);
                Say(player, "Recording. Use .scenario recordstop to save the take.");
                break;
            case "recordstop":
                RequireLength(args, 1, 1, "recordstop");
                Say(player, $"Saved recording '{_recordings.Finish(player)}'.");
                break;
            case "import":
                RequireLength(args, 2, 2, "import <name>");
                Say(player, $"Imported BotReplay recording '{_recordings.ImportBotReplay(player, map, args[1])}'.");
                break;
            default:
                throw new ArgumentException("Unknown action. Use .scenario help.");
        }
    }

    private void SetBot(CCSPlayerController player, string map, string[] args)
    {
        const string usage = "bot <id> <passive|defender|replay> <stand|crouch> <target|support> <weapon|none> [recording]";
        RequireLength(args, 6, 7, usage);
        var draft = GetDraft(player);
        var id = ScenarioNames.Id(args[1]);
        var behavior = args[2].ToLowerInvariant() switch
        {
            "passive" => BotBehavior.Passive,
            "defender" => BotBehavior.Defender,
            "replay" => BotBehavior.Replay,
            _ => throw new ArgumentException($"Usage: .scenario {usage}")
        };
        var crouch = ParseChoice(args[3], "crouch", "stand");
        var target = ParseChoice(args[4], "target", "support");
        var weapon = ScenarioNames.Weapon(args[5], "none");
        if (behavior == BotBehavior.Defender && weapon == "none") throw new ArgumentException("A defender needs a firearm.");
        if ((behavior == BotBehavior.Replay) != (args.Length == 7)) throw new ArgumentException($"Usage: .scenario {usage}");

        var replay = args.Length == 7 ? ScenarioNames.Id(args[6]) : null;
        var start = replay == null ? ScenarioPoint.Capture(player) : _recordings.GetStart(map, replay);
        var bot = new ScenarioBot(id, start, behavior, crouch, target, weapon, replay);
        var bots = draft.Definition.Bots;
        var index = bots.FindIndex(existing => existing.Id == id);
        if (index >= 0) bots[index] = bot;
        else if (bots.Count < ScenarioDefinition.MaxBots) bots.Add(bot);
        else throw new InvalidOperationException($"A scenario supports up to {ScenarioDefinition.MaxBots} bots.");

        var placement = replay == null ? "authored" : "recorded";
        Say(player, $"Saved '{id}' in the draft at its {placement} start.");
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
        ? draft : throw new InvalidOperationException("Use .scenario new <id> or .scenario edit <id> first.");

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
        if (_recordings.IsRecording) Say(player, "A recording is in progress or awaiting save.");
    }

    private static void PrintHelp(CCSPlayerController player)
    {
        Say(player, ".scenario list | play [id] | retry | next | stop | status");
        Say(player, ".scenario new <id> | edit <id> | player | bot | remove <bot-id> | weapon | limit | save");
        Say(player, ".scenario record <name> | recordstop | recordcancel | import <name>");
    }

    private static bool ParseChoice(string input, string yes, string no) => input.ToLowerInvariant() switch
    {
        var value when value == yes => true,
        var value when value == no => false,
        _ => throw new ArgumentException($"Use '{yes}' or '{no}'.")
    };

    private static void RequireLength(string[] args, int minimum, int maximum, string usage)
    {
        if (args.Length < minimum || args.Length > maximum) throw new ArgumentException($"Usage: .scenario {usage}");
    }

    private sealed class Draft(ScenarioDefinition definition, bool overwrite)
    {
        public ScenarioDefinition Definition { get; set; } = definition;
        public bool Overwrite { get; set; } = overwrite;
    }
}
