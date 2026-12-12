using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CsScenario;

internal static class BotControllerModule
{
    [ModuleInitializer]
    internal static void RegisterResolver() =>
        NativeLibrary.SetDllImportResolver(typeof(BotControllerModule).Assembly, (name, _, _) =>
            name == "BotController"
                ? Utilities.MetaFactory("BotController_ModuleHandle001") ??
                    throw new DllNotFoundException("Metamod did not provide BotController v0.9.2. Check meta list and bc_status.")
                : 0);
}

internal sealed class ScenarioRecordings(string directory)
{
    private sealed record Actor(int Slot, int UserId, uint Controller, uint Pawn, ulong SteamId, bool Bot)
    {
        internal static Actor From(CCSPlayerController player, bool bot)
        {
            if (!player.IsValid || player.IsBot != bot || player.IsHLTV || player.TeamNum is not (2 or 3) ||
                player.UserId is not int userId || player.PlayerPawn.Value is not { IsValid: true, LifeState: 0 })
                throw new InvalidOperationException(bot ? "Replay needs a living scenario bot." : "Join T or CT and stay alive to record.");
            return new Actor(player.Slot, userId, player.EntityHandle.Raw, player.PlayerPawn.Raw, player.SteamID, bot);
        }

        internal bool Controls(CCSPlayerController player) =>
            player.IsValid && player.Slot == Slot && player.UserId == UserId && player.EntityHandle.Raw == Controller &&
            player.IsBot == Bot && player.SteamID == SteamId;

        internal CCSPlayerController? Resolve()
        {
            var player = Utilities.GetPlayerFromSlot(Slot);
            return player != null && Controls(player) && player.PlayerPawn.Raw == Pawn ? player : null;
        }
    }

    private sealed class Capture(Actor owner, string map, string name, float deadline, ulong generation, bool trim)
    {
        internal readonly Actor Owner = owner;
        internal readonly string Map = map;
        internal readonly string Name = name;
        internal readonly float Deadline = deadline;
        internal readonly ulong Generation = generation;
        internal readonly bool Trim = trim;
        internal ScenarioTrack? PendingSave;
    }

    private sealed record Playback(Actor Bot, ReplayProgress Progress, MovementSnapshot End);

    private Capture? _capture;
    private readonly Dictionary<int, Playback> _playing = new();
    private readonly Dictionary<ulong, (string Map, string Name)> _recent = new();
    private readonly HashSet<ulong> _untrimmed = [];
    public bool TrimEnabled(ulong owner) => !_untrimmed.Contains(owner);

    public void SetTrim(ulong owner, bool enabled)
    {
        if (enabled) _untrimmed.Remove(owner);
        else _untrimmed.Add(owner);
    }
    public bool IsRecording => _capture != null;

    public static bool NativeReady()
    {
        try { return BotController.RecordedTickCount(0) >= 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }

    private string PathFor(string map, string name) =>
        Path.Combine(directory, ScenarioNames.MapDirectory(map), ScenarioNames.Id(name) + ".csrec");

    public void Begin(CCSPlayerController player, string map, string name, ScenarioPoint start, float now)
    {
        if (_capture != null) throw new InvalidOperationException("A recording is in progress. Finish or cancel it first.");
        if (!string.Equals(map, Server.MapName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The recording map changed.");
        var owner = Actor.From(player, bot: false);
        name = ScenarioNames.Id(name);
        start.Validate();
        // Native playback uses the first captured command as its exact origin and facing.
        // A registered human slot may already belong to BotReplay or another input provider.
        if (BotController.PawnGeneration(owner.Slot) != 0)
            throw new InvalidOperationException("Your pawn already has a BotController session. Finish it before recording.");
        if (!BotController.SetReplayPawn(owner.Slot, player.PlayerPawn.Value!.Handle))
            throw new InvalidOperationException("BotController could not bind the recording pawn.");
        ulong boundGeneration = BotController.PawnGeneration(owner.Slot);
        if (!BotController.StartRecord(owner.Slot))
        {
            if (owner.Resolve() != null && boundGeneration != 0 && BotController.PawnGeneration(owner.Slot) == boundGeneration)
                BotController.ResetPawn(owner.Slot);
            throw new InvalidOperationException("BotController rejected recording. Check bc_status.");
        }
        _capture = new Capture(owner, map, name, now + 120, BotController.PawnGeneration(owner.Slot), TrimEnabled(owner.SteamId));
    }

    public bool OwnedBy(CCSPlayerController player) => _capture?.Owner.Controls(player) == true;

    public string Finish(CCSPlayerController player)
    {
        var capture = _capture ?? throw new InvalidOperationException("There is no active recording.");
        if (!capture.Owner.Controls(player)) throw new InvalidOperationException("Only the recording's owner can finish it.");
        if (!string.Equals(capture.Map, Server.MapName, StringComparison.OrdinalIgnoreCase) ||
            capture.Owner.Resolve()?.PlayerPawn.Value is not { IsValid: true, LifeState: 0 })
        {
            Cancel();
            throw new InvalidOperationException("Your recording pawn or map changed. Start a new recording.");
        }

        int slot = capture.Owner.Slot;
        if (capture.PendingSave == null)
        {
            if (capture.Generation == 0 || BotController.PawnGeneration(slot) != capture.Generation)
            {
                _capture = null;
                throw new InvalidOperationException("BotController ended or replaced this capture. Start a new recording.");
            }
            if (!BotController.StopRecord(slot)) throw new InvalidOperationException("BotController could not stop the capture.");
            try
            {
                var track = ScenarioTrack.CaptureStopped(slot);
                capture.PendingSave = capture.Trim ? track.TrimIdle() : track;
            }
            catch { _capture = null; throw; }
        }
        // Keep the copied track on an I/O failure so the owner can retry recordstop.
        capture.PendingSave.Save(PathFor(capture.Map, capture.Name), capture.Map);
        RememberSaved(capture.Owner.SteamId, capture.Map, capture.Name);
        _capture = null;
        return capture.Name;
    }

    public void Cancel(CCSPlayerController player)
    {
        if (!OwnedBy(player)) throw new InvalidOperationException("Only the recording's owner can cancel it.");
        Cancel();
    }

    public void Cancel()
    {
        var capture = _capture;
        _capture = null;
        if (capture is { PendingSave: null, Generation: > 0 } && capture.Owner.Resolve() != null &&
            BotController.PawnGeneration(capture.Owner.Slot) == capture.Generation)
            BotController.StopRecord(capture.Owner.Slot);
    }

    public void Tick(float now, bool inPractice)
    {
        if (_capture is { } capture)
        {
            var player = capture.Owner.Resolve();
            if (!inPractice || player?.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } ||
                !string.Equals(Server.MapName, capture.Map, StringComparison.OrdinalIgnoreCase))
            {
                Cancel();
                player?.PrintToChat("[CsScenario] Recording cancelled because practice, your map or your pawn changed.");
            }
            else if (capture.PendingSave != null)
            {
                if (now >= capture.Deadline + 120)
                {
                    Cancel();
                    player.PrintToChat("[CsScenario] Unsaved recording expired.");
                }
            }
            else if (BotController.PawnGeneration(capture.Owner.Slot) != capture.Generation)
            {
                _capture = null;
                player.PrintToChat("[CsScenario] BotController ended the recording. Start a new capture.");
            }
            else if (now >= capture.Deadline || BotController.RecordedTickCount(capture.Owner.Slot) >= ScenarioTrack.MaximumTicks)
            {
                try { player.PrintToChat($"[CsScenario] Recording limit reached. Saved '{Finish(player)}'."); }
                catch (Exception ex)
                {
                    string retry = capture.PendingSave == null ? "" : " Retry recordstop after correcting the file error.";
                    player.PrintToChat($"[CsScenario] Recording could not be saved. {ex.Message}{retry}");
                }
            }
        }
    }

    public ScenarioTrack Load(string map, string name)
    {
        if (!string.Equals(map, Server.MapName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The replay map changed.");
        var path = PathFor(map, name);
        if (!File.Exists(path)) throw new InvalidOperationException($"No recording '{name}' on this map.");
        return ScenarioTrack.Read(path, map);
    }

    public string RecentRecording(CCSPlayerController player, string map)
    {
        if (OwnedBy(player)) throw new InvalidOperationException("Finish your take with .sc recordstop before using .sc replay.");
        if (_recent.TryGetValue(player.SteamID, out var saved) && saved.Map == map) return saved.Name;
        throw new InvalidOperationException("Use .sc replay <recording> for a saved take, or record a new one with .sc record <name>.");
    }

    private void RememberSaved(ulong owner, string map, string name)
    {
        var saved = (map, name);
        foreach (var previous in _recent.Where(entry => entry.Value == saved).Select(entry => entry.Key).ToArray())
            _recent.Remove(previous);
        _recent[owner] = saved;
    }

    public void ResetMap()
    {
        _untrimmed.Clear();
        _recent.Clear();
        Cancel();
    }

    public string ImportBotReplay(CCSPlayerController player, string map, string name)
    {
        name = ScenarioNames.Id(name);
        var plugin = PracticeBotRequest.FindLoadedPlugin("BotReplay.BotReplayPlugin");
        var export = plugin?.GetType().GetMethod("ExportScenarioRecordingV1", [typeof(CCSPlayerController), typeof(string)]);
        if (export == null) throw new InvalidOperationException("Import requires a BotReplay build with the scenario export API.");
        if (export.Invoke(plugin, [player, map]) is not ValueTuple<byte[], byte[], byte[], byte[]> data)
            throw new InvalidOperationException("BotReplay has no completed recording for this map. Use .botrec and .botstop first.");

        ScenarioTrack.FromBotReplay(data.Item1, data.Item2, data.Item3, data.Item4).Save(PathFor(map, name), map);
        RememberSaved(player.SteamID, map, name);
        return name;
    }

    public void Play(CCSPlayerController bot, string map, string name) => Play(bot, Load(map, name));

    public void Play(CCSPlayerController bot, ScenarioTrack track)
    {
        var actor = Actor.From(bot, bot: true);
        int slot = actor.Slot;
        if (BotController.IsReplaying(slot)) throw new InvalidOperationException("This bot is already replaying a recording.");
        bool alreadyBound = BotController.PawnGeneration(slot) != 0;
        if (!BotController.SetReplayPawn(slot, bot.PlayerPawn.Value!.Handle))
            throw new InvalidOperationException("Could not bind the replay bot's pawn.");
        ulong generation = BotController.PawnGeneration(slot);
        if (generation == 0 || !BotController.LoadReplay(slot, track.Ticks, track.Subticks, track.Commands, track.History, generation) ||
            !BotController.StartReplay(slot))
        {
            if (!alreadyBound && actor.Resolve() != null && generation != 0 && BotController.PawnGeneration(slot) == generation)
                BotController.ResetPawn(slot);
            throw new InvalidOperationException("BotController rejected this recording or pawn. Check bc_status and the server log.");
        }
        var progress = new ReplayProgress(BotController.PawnGeneration(slot), track.Ticks.Length);
        _playing[slot] = new Playback(actor, progress, track.Ticks[^1].Post);
        progress.Finished(progress.Generation, BotController.ReplayCursor(slot), false);
    }

    public ReplayProgress? Finished(CCSPlayerController bot)
    {
        if (!bot.IsValid || !_playing.TryGetValue(bot.Slot, out var playback) || !playback.Bot.Controls(bot) ||
            playback.Bot.Resolve() == null)
            throw new InvalidOperationException("The replay actor changed during playback.");
        int cursor = BotController.ReplayCursor(bot.Slot);
        bool atEnd = cursor < 0 && bot.PlayerPawn.Value is { IsValid: true, LifeState: 0, AbsOrigin: { } pos } pawn &&
            ReplayProgress.MatchesEnd(playback.End, pos.X, pos.Y, pos.Z, pawn.EyeAngles.X, pawn.EyeAngles.Y);
        if (!playback.Progress.Finished(BotController.PawnGeneration(bot.Slot), cursor, atEnd)) return null;
        _playing.Remove(bot.Slot);
        return playback.Progress;
    }

    public void Stop(CCSPlayerController bot)
    {
        if (!bot.IsValid || !_playing.TryGetValue(bot.Slot, out var playback) || !playback.Bot.Controls(bot)) return;
        _playing.Remove(bot.Slot);
        if (playback.Bot.Resolve() != null && playback.Progress.Generation != 0 && BotController.PawnGeneration(bot.Slot) == playback.Progress.Generation)
            BotController.StopReplay(bot.Slot);
    }

    public void StopAll()
    {
        Cancel();
        foreach (var playback in _playing.Values)
            if (playback.Bot.Resolve() is { } bot) Stop(bot);
        _playing.Clear();
    }
}

// v0.9.2 reports the next command while playing, then clears the binding (generation 0)
// and cursor on StopReplay. A replacement binding or an early stop must never take control.
internal sealed class ReplayProgress(ulong generation, int length)
{
    internal ulong Generation { get; } = generation;
    private int _next;

    internal static bool MatchesEnd(in MovementSnapshot end, float x, float y, float z, float pitch, float yaw) =>
        Math.Abs(x - end.OriginX) < 1 && Math.Abs(y - end.OriginY) < 1 && Math.Abs(z - end.OriginZ) < 1 &&
        Math.Abs(pitch - end.Pitch) < 1 && Math.Abs(MathF.IEEERemainder(yaw - end.Yaw, 360)) < 1;

    internal bool Finished(ulong current, int cursor, bool atEnd)
    {
        if (Generation != 0 && current == Generation && cursor >= _next && cursor < length)
        {
            _next = cursor;
            return false;
        }
        // A two-command batch can skip the last cursor sample. Require independent
        // endpoint evidence in that case, and for single-command takes.
        if (Generation != 0 && current == 0 && cursor == -1 &&
            (length > 1 && _next == length - 1 || atEnd && _next >= length - 2)) return true;
        throw new InvalidOperationException("Replay stopped early or its BotController session changed.");
    }

    internal void VerifyRebound(ulong rebound)
    {
        // v0.9.2 InvalidateSlot runs once at StopReplay and once on a fresh SetReplayPawn.
        if (rebound == 0 || rebound != Generation + 2)
            throw new InvalidOperationException("Another BotController session intervened after playback.");
    }
}
