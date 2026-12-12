using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.ValveConstants.Protobuf;

namespace CsScenario;

internal sealed partial class ScenarioBots
{
    private sealed class Actor(PracticeBotRequest request, CCSPlayerController bot)
    {
        public readonly PracticeBotRequest Request = request;
        public readonly int Slot = bot.Slot;
        public readonly int UserId = bot.UserId!.Value;
        public readonly uint Controller = bot.EntityHandle.Raw;
        public readonly byte Team = bot.TeamNum;
        public uint Pawn;
        public bool Eliminated;
        public bool Released;
        public bool FinishedReplay;
        public bool Crouch = request.Spec.Crouch;
        public ScenarioPoint HoldAt = request.Spec.Start;
        public bool Locked;
        public ulong Generation;
        public long Suppression;
        public long DuckInjection;
        public long ActionInjection;
        public long Movement;
        public (float Forward, float Left) LastMove;
        public readonly CombatState Combat = new();
        public float NextDuck;
        public bool RespawnRequested;

        public CCSPlayerController? ExactController()
        {
            var bot = Utilities.GetPlayerFromSlot(Slot);
            if (bot is not { IsValid: true, IsBot: true, IsHLTV: false } ||
                bot.EntityHandle.Raw != Controller || bot.UserId != UserId || bot.TeamNum != Team) return null;
            return bot;
        }

        public CCSPlayerController? Resolve()
        {
            var bot = ExactController();
            if (bot == null) return null;
            var roster = Request.CurrentRoster();
            return roster != null && roster.TryGetValue(UserId, out var row) && Request.Owns(row) &&
                row.TryGetValue("controller", out var value) && value is CCSPlayerController tracked &&
                tracked.IsValid && tracked.EntityHandle.Raw == Controller ? bot : null;
        }

        public CCSPlayerController RequirePawn()
        {
            var bot = Resolve();
            if (bot?.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } pawn || pawn.EntityHandle.Raw != Pawn)
                throw new InvalidOperationException($"Scenario bot '{Request.Spec.Id}' lost its staged pawn.");
            return bot;
        }
    }

    private readonly Dictionary<string, Actor> actors = new(StringComparer.Ordinal);
    internal readonly SmokeClouds Smokes = new();
    private readonly Queue<ScenarioBot> waiting = new();
    private PracticeBotRequest? pending;
    private Actor? staging;
    private bool cancelling;
    private float deadline;
    private float requestedAt;
    private float nextRequest;
    private uint ownerController;
    private ulong ownerSteam;
    private byte ownerTeam;
    private string? map;
    private const float SpawnTimeout = 8f;

    public static bool InPractice() => PracticeBotRequest.InPractice();

    public void Start(CCSPlayerController owner, IReadOnlyList<ScenarioBot> specs, float now)
    {
        TickCleanup();
        if (pending != null || waiting.Count != 0 || actors.Count != 0)
            throw new InvalidOperationException("The previous scenario bot request is still being cleaned up. Retry shortly.");
        if (!InPractice() || !owner.IsValid || owner.IsBot || owner.TeamNum is not (2 or 3))
            throw new InvalidOperationException("Join a playing team in MatchZy practice to start a scenario.");
        ownerController = owner.EntityHandle.Raw;
        ownerSteam = owner.SteamID;
        ownerTeam = owner.TeamNum;
        map = Server.MapName;
        cancelling = false;
        nextRequest = now;
        foreach (var spec in specs.OrderBy(b => b.Start.Z)) waiting.Enqueue(spec);
        deadline = now + SpawnTimeout;
    }

    private void CheckOwner(CCSPlayerController owner)
    {
        if (!owner.IsValid || owner.IsBot || owner.EntityHandle.Raw != ownerController ||
            owner.SteamID != ownerSteam || owner.TeamNum != ownerTeam || Server.MapName != map || !InPractice())
            throw new InvalidOperationException("The scenario owner, team, map or MatchZy practice state changed.");
    }

    public bool TickSpawn(CCSPlayerController owner, IReadOnlyDictionary<string, ScenarioTrack> tracks, float now)
    {
        CheckOwner(owner);
        if (now >= deadline) throw new InvalidOperationException("Timed out waiting for a MatchZy bot to spawn. Check bot slots and practice mode.");
        if (pending == null && staging == null && now >= nextRequest && waiting.TryPeek(out var spec))
        {
            if (owner.PlayerPawn.Value is not { IsValid: true, LifeState: 0 }) return false;
            requestedAt = now;
            PracticeBotRequest.Submit(owner, spec, request => pending = request);
        }
        if (pending != null && pending.Claimed() is { } bot)
        {
            pending.RestoreBotSettings();
            staging = new Actor(pending, bot);
            actors.Add(pending.Spec.Id, staging);
            waiting.Dequeue();
            pending = null;
            if (!staging.Request.TeamMatches(bot))
                throw new InvalidOperationException("MatchZy could not allocate a bot on the opposing team.");
        }
        if (staging is { } actor)
        {
            var current = actor.Resolve() ?? throw new InvalidOperationException("A scenario bot disconnected while spawning.");
            if (current.PlayerPawn.Value is { IsValid: true, LifeState: 0 } pawn)
            {
                actor.Pawn = pawn.EntityHandle.Raw;
                Bind(actor, pawn);
                var track = actor.Request.Spec.Replay is { } replay ? tracks[replay] : null;
                Equip(actor, track);
                current = actor.RequirePawn();
                ApplyHold(actor, current, current.PlayerPawn.Value!);
                staging = null;
                nextRequest = now + .16f; // Let MatchZy's 0.1s collision timer finish before another claim replaces it.
                deadline = now + SpawnTimeout;
            }
            else if (!actor.RespawnRequested && now >= requestedAt + 1f)
            {
                actor.RespawnRequested = true;
                current.Respawn();
            }
        }
        TickBehavior(owner, false);
        return waiting.Count == 0 && staging == null && pending == null;
    }

    public CCSPlayerController? Find(string id) =>
        actors.TryGetValue(id, out var actor) && !actor.Eliminated ? actor.Resolve() : null;

    public CCSPlayerPawn RequireStagedPawn(string id) =>
        actors.TryGetValue(id, out var actor) && !actor.Eliminated
            ? actor.RequirePawn().PlayerPawn.Value!
            : throw new InvalidOperationException($"Scenario bot '{id}' is missing.");

    private static void Bind(Actor actor, CCSPlayerPawn pawn)
    {
        if (BotController.PawnGeneration(actor.Slot) != 0 || !BotController.SetReplayPawn(actor.Slot, pawn.Handle) ||
            (actor.Generation = BotController.PawnGeneration(actor.Slot)) == 0)
            throw new InvalidOperationException("BotController could not exclusively bind the scenario bot's pawn.");
    }

    private static void Equip(Actor actor, ScenarioTrack? track)
    {
        var spec = actor.Request.Spec;
        actor.RequirePawn().RemoveWeapons();
        actor.RequirePawn().GiveNamedItem("item_assaultsuit");
        var pawn = actor.RequirePawn().PlayerPawn.Value!;
        if (pawn.ArmorValue < 100 || pawn.ItemServices?.As<CCSPlayer_ItemServices>().HasHelmet != true)
            throw new InvalidOperationException($"Could not give full kevlar and a helmet to '{spec.Id}'.");

        if (spec.Weapon == "none") return;
        bool terrorist = actor.Team == (byte)CsTeam.Terrorist;
        if (spec.Weapon == ScenarioBot.RecordedLoadout)
        {
            foreach (var item in ScenarioReplayLoadout.ForTrack(track!, terrorist)) GiveWeapon(actor, item);
            // A trimmed stationary throw may have no draw time before the first attack.
            SelectInitial(actor, ScenarioReplayLoadout.InitialDefinition(track!.Ticks[0].WeaponDefIndex, terrorist));
            return;
        }

        var weapon = GiveWeapon(actor, spec.Weapon);
        if (spec.Behavior == BotBehavior.Defender && (weapon.Clip1 <= 0 ||
                weapon.VData?.GearSlot is not (gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL)))
            throw new InvalidOperationException($"'{spec.Id}' requires a loaded firearm for defender behavior.");

        int def = weapon.AttributeManager.Item.ItemDefinitionIndex;
        // The Zeus shares the knife slot and keeps its own definition in BotController.
        if (weapon.VData?.GearSlot == gear_slot_t.GEAR_SLOT_KNIFE && def != 31) def = BotController.KnifeDef;
        if (track != null)
        {
            var configuredEquipment = ScenarioTrack.ReplayEquipmentName(def, terrorist);
            foreach (var item in track.RecordedEquipment(terrorist))
                if (item != configuredEquipment) GiveWeapon(actor, item);
            def = ScenarioReplayLoadout.InitialDefinition(track.Ticks[0].WeaponDefIndex, terrorist, def);
        }
        SelectInitial(actor, def);
    }

    private static void SelectInitial(Actor actor, int def)
    {
        if (def <= 0) return;
        var bot = actor.RequirePawn();
        if (BotController.BotActiveWeaponDef(bot.Slot) != def && !BotController.SwitchBotWeapon(bot.Slot, def))
            throw new InvalidOperationException($"Could not select initial item {def} on '{actor.Request.Spec.Id}'.");
    }

    private static CCSWeaponBase GiveWeapon(Actor actor, string classname)
    {
        var given = actor.RequirePawn().GiveNamedItem(classname);
        var bot = actor.RequirePawn();
        var owned = bot.PlayerPawn.Value?.WeaponServices?.MyWeapons.FirstOrDefault(handle =>
            handle.IsValid && handle.Value is { IsValid: true } item && item.Handle == given)?.Value;
        return owned?.As<CCSWeaponBase>() ??
            throw new InvalidOperationException($"Could not give {classname} to '{actor.Request.Spec.Id}'. Check inventory and grenade limits.");
    }

    private static void ApplyHold(Actor actor, CCSPlayerController bot, CCSPlayerPawn pawn)
    {
        if (BotController.IsLocked(bot.Slot, LockKind.All) || !BotController.Lock(bot.Slot, LockKind.All))
            throw new InvalidOperationException($"BotController could not pause '{actor.Request.Spec.Id}'.");
        actor.Locked = true;
        Suppress(actor);
        SetFacing(pawn, actor.HoldAt.ToAngles(), actor.HoldAt.ToOrigin());
        if (pawn.Bot is { } ai) ai.IsCrouching = actor.Crouch;
        if (actor.Crouch && pawn.MovementServices is { } services)
            new CCSPlayer_MovementServices(services.Handle).DuckAmount = 1;
    }

    private static void SetFacing(CCSPlayerPawn pawn, QAngle angles, Vector? origin)
    {
        if (pawn.Bot is { } ai)
        {
            ai.LookPitch = angles.X;
            ai.LookYaw = angles.Y;
        }
        pawn.Teleport(origin, angles, origin == null ? null : new Vector(0, 0, 0));
    }

    private static void Suppress(Actor actor)
    {
        actor.Suppression = BotController.StartUsercmdSuppression(actor.Slot, (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2));
        if (actor.Suppression <= 0) throw new InvalidOperationException("BotController rejected attack suppression.");
    }

    private static void Unsuppress(Actor actor)
    {
        if (actor.Suppression <= 0) return;
        if (!BotController.CancelUsercmdSuppression(actor.Slot, actor.Suppression))
            throw new InvalidOperationException("BotController could not release attack suppression.");
        actor.Suppression = 0;
    }

    private static void ReleasePose(Actor actor)
    {
        if (actor.DuckInjection > 0)
        {
            BotController.CancelUsercmdInjection(actor.Slot, actor.DuckInjection);
            actor.DuckInjection = 0;
        }
        Unsuppress(actor);
    }

    private static void Release(Actor actor)
    {
        if (actor.Generation == 0) return;
        ulong current = BotController.PawnGeneration(actor.Slot);
        if (current != 0 && current != actor.Generation) return;
        // StopReplay clears the binding and all usercmd tokens, but not the independent AI lock.
        try
        {
            if (current == 0) return;
            CancelAction(actor);
            if (actor.Movement > 0) BotController.CancelUsercmdMovement(actor.Slot, actor.Movement);
            ReleasePose(actor);
        }
        finally
        {
            if (actor.Locked && !BotController.Unlock(actor.Slot, LockKind.All))
                throw new InvalidOperationException("BotController could not release the scenario bot.");
            actor.Locked = false;
        }
    }

    public void TickBehavior(CCSPlayerController owner, bool live)
    {
        CheckOwner(owner);
        foreach (var actor in actors.Values)
        {
            if (actor.Eliminated)
            {
                Remove(actor);
                actors.Remove(actor.Request.Spec.Id);
                continue;
            }
            if (actor.Pawn == 0) continue; // An identified bot may still be waiting for its initial pawn.
            var bot = actor.Resolve() ?? throw new InvalidOperationException($"Scenario bot '{actor.Request.Spec.Id}' left the roster.");
            if (bot.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } pawn || pawn.EntityHandle.Raw != actor.Pawn)
                throw new InvalidOperationException($"Scenario bot '{actor.Request.Spec.Id}' lost its staged pawn.");

            var spec = actor.Request.Spec;
            if (live && spec.Behavior == BotBehavior.Replay && actor.Released && !actor.FinishedReplay) continue;
            if (actor.Generation != BotController.PawnGeneration(actor.Slot) || !BotController.IsLocked(actor.Slot, LockKind.All))
                throw new InvalidOperationException($"BotController lost control of '{spec.Id}'.");
            if (live && spec.Behavior == BotBehavior.Replay && !actor.FinishedReplay)
            {
                // Keep All across playback. It blocks AI Update/Upkeep, not the recorder's command hook.
                ReleasePose(actor);
                actor.Released = true;
                continue;
            }
            if (!actor.FinishedReplay || spec.PostReplay == PostReplayMode.Hold) MaintainPose(actor, pawn);
            if (live && (spec.Behavior == BotBehavior.Defender || actor.FinishedReplay && spec.PostReplay != PostReplayMode.Hold))
            {
                Unsuppress(actor);
                Defend(actor, bot, pawn, owner);
            }
        }
    }

    private static void MaintainPose(Actor actor, CCSPlayerPawn pawn)
    {
        var start = actor.HoldAt;
        if (pawn.AbsOrigin is not { } pos) throw new InvalidOperationException("A staged bot lost its position.");
        if (Math.Abs(pos.X - start.X) > .25f || Math.Abs(pos.Y - start.Y) > .25f || Math.Abs(pos.Z - start.Z) > .25f)
            pawn.Teleport(start.ToOrigin(), null, new Vector(0, 0, 0));
        MaintainCrouch(actor);
    }

    private static void MaintainCrouch(Actor actor)
    {
        if (actor.Crouch && Server.CurrentTime >= actor.NextDuck)
        {
            if (actor.DuckInjection > 0) BotController.CancelUsercmdInjection(actor.Slot, actor.DuckInjection);
            actor.DuckInjection = BotController.InjectUsercmd(actor.Slot, (ulong)PlayerButtons.Duck, 250);
            if (actor.DuckInjection <= 0)
                throw new InvalidOperationException("BotController could not hold the authored crouch.");
            actor.NextDuck = Server.CurrentTime + .2f;
        }
    }

    public void MarkEliminated(string id)
    {
        if (actors.TryGetValue(id, out var actor)) actor.Eliminated = true;
    }

    public void FinishReplay(string id, ReplayProgress progress)
    {
        if (!actors.TryGetValue(id, out var actor) || actor.Eliminated || actor.FinishedReplay) return;
        if (actor.Resolve() is not { } bot || bot.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } pawn ||
            pawn.EntityHandle.Raw != actor.Pawn || actor.Request.Spec.Behavior != BotBehavior.Replay)
            throw new InvalidOperationException("The replay bot changed at the end of playback.");
        if (!actor.Locked || !BotController.IsLocked(actor.Slot, LockKind.All) || BotController.IsReplaying(actor.Slot))
            throw new InvalidOperationException("The replay bot lost its AI lock.");
        Bind(actor, pawn);
        progress.VerifyRebound(actor.Generation);
        actor.NextDuck = 0;
        actor.HoldAt = ScenarioPoint.Capture(bot);
        actor.Crouch = pawn.MovementServices is { } services && new CCSPlayer_MovementServices(services.Handle).DuckAmount >= .5f;
        // Preserve the actual final view, including when there is no visible target.
        if (pawn.Bot is { } ai)
        {
            ai.LookPitch = actor.HoldAt.Pitch;
            ai.LookYaw = actor.HoldAt.Yaw;
            ai.IsCrouching = actor.Crouch;
        }
        if (actor.Request.Spec.PostReplay == PostReplayMode.Hold) Suppress(actor);
        actor.FinishedReplay = true;
    }

    private static void Remove(Actor actor)
    {
        var bot = actor.ExactController();
        if (bot == null) return;
        var roster = PracticeBotRequest.ActiveRoster();
        var registered = roster != null && roster.ContainsKey(actor.UserId);
        if (registered && !actor.Request.Owns(roster![actor.UserId])) return;
        actor.Request.RestoreOwnerCollision();
        try { if (bot.PlayerPawn.Raw == actor.Pawn) Release(actor); }
        catch (Exception ex) { Server.PrintToConsole($"[CsScenario] Release on bot removal: {ex.Message}"); }
        var quota = ConVar.Find("bot_quota");
        var count = roster?.Count;
        var ownsQuota = registered && InPractice() && quota?.GetPrimitiveValue<int>() == count;
        bot.Disconnect(NetworkDisconnectionReason.NETWORK_DISCONNECT_KICKED);
        if (registered && roster!.TryGetValue(actor.UserId, out var remaining) && actor.Request.Owns(remaining))
            roster.Remove(actor.UserId);
        if (ownsQuota && quota!.GetPrimitiveValue<int>() == count)
            quota.SetValue(roster!.Count);
    }

    public void Clear()
    {
        Smokes.Clear();
        waiting.Clear();
        staging = null;
        foreach (var actor in actors.Values.ToArray()) Remove(actor);
        actors.Clear();
        cancelling = pending != null;
        TickCleanup();
    }

    // A MatchZy claim runs on its own timer; cancellation during bot_add must wait
    // for the original token instead of guessing at a newly connected slot.
    public void TickCleanup()
    {
        if (!cancelling || pending == null) return;
        if (Server.MapName == map && pending.Claimed() is { } bot)
        {
            Remove(new Actor(pending, bot));
        }
        else if (Server.MapName == map && InPractice() && Server.CurrentTime < deadline + SpawnTimeout)
        {
            return;
        }
        if (Server.MapName == map) pending.RestoreBotSettings();
        pending = null;
        cancelling = false;
    }

    public void ResetMap()
    {
        Clear();
        pending = null;
        cancelling = false;
        map = null;
    }

    public void Unload()
    {
        Clear();
        // Keep checking a dispatched request after hot-unload using CSS's
        // main-thread scheduler. MatchZy's marker and map guard survive slot reuse.
        void Drain()
        {
            TickCleanup();
            if (cancelling) Server.NextWorldUpdate(Drain);
        }
        if (cancelling) Server.NextWorldUpdate(Drain);
    }
}
