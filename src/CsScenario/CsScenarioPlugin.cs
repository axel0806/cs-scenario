using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsScenario;

public sealed partial class CsScenarioPlugin : BasePlugin
{
    private const string Prefix = "[CsScenario] ";
    private const string Permission = "@css/root";
    private const PlayerButtons Directions = PlayerButtons.Forward | PlayerButtons.Back |
        PlayerButtons.Moveleft | PlayerButtons.Moveright;
    private static readonly HashSet<string> UtilityEntities = new(StringComparer.Ordinal)
    {
        "flashbang_projectile", "hegrenade_projectile", "smokegrenade_projectile", "decoy_projectile",
        "molotov_projectile", "incgrenade_projectile", "inferno"
    };

    private readonly ScenarioBots _bots = new();
    private readonly Dictionary<ulong, string> _last = new();
    private ScenarioCatalog _catalog = null!;
    private ScenarioRecordings _recordings = null!;
    private Attempt? _attempt;
    private bool _restoreBuddha;

    public override string ModuleName => "CsScenario";
    public override string ModuleVersion => "0.1.4";
    public override string ModuleAuthor => "CsScenario contributors";
    public override string ModuleDescription => "Author and run single-player, map-specific bot encounters in practice.";

    public override void Load(bool hotReload)
    {
        var data = Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "configs", "plugins", "CsScenario"));
        _catalog = new ScenarioCatalog(Path.Combine(data, "scenarios"));
        _playlists = new ScenarioPlaylistCatalog(Path.Combine(data, "playlists"), _catalog);
        _recordings = new ScenarioRecordings(Path.Combine(data, "recordings"));

        foreach (var name in new[] { "css_sc", "css_scenario" })
            AddCommand(name, "Manage practice scenarios", (player, command) =>
                Execute(player, Enumerable.Range(1, command.ArgCount - 1).Select(command.GetArg).ToArray()));
        AddCommandListener("say", OnChat);
        AddCommandListener("say_team", OnChat);
        RegisterListener<Listeners.OnTick>(Tick);
        RegisterListener<Listeners.OnPlayerButtonsChanged>(OnButtons);
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnDamage);
        RegisterListener<Listeners.OnMapStart>(_ => ResetMap());
        RegisterListener<Listeners.OnMapEnd>(ResetMap);
        RegisterEventHandler<EventPlayerDeath>(OnDeath);
        RegisterEventHandler<EventSmokegrenadeDetonate>((smoke, _) =>
        {
            if (_attempt?.Phase == Phase.Live)
                _bots.Smokes.Add(smoke.Entityid, smoke.X, smoke.Y, smoke.Z, Server.CurrentTime);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventSmokegrenadeExpired>((smoke, _) =>
        {
            _bots.Smokes.Remove(smoke.Entityid);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            if (_attempt is { Phase: not Phase.Preparing } attempt)
                attempt.Result ??= "Session ended because the round restarted.";
            return HookResult.Continue;
        });
    }

    public override void Unload(bool hotReload)
    {
        CloseAttempt();
        TryCleanup(_recordings.Cancel);
        TryCleanup(_bots.Unload);
    }

    private void Start(CCSPlayerController owner, ScenarioDefinition definition, PlaylistProgress? progress = null)
    {
        if (owner.TeamNum is not (2 or 3)) throw new InvalidOperationException("Join T or CT first.");
        if (HasOtherPlayer(owner)) throw new InvalidOperationException("Move other human players to spectators first.");
        if (_recordings.IsRecording) throw new InvalidOperationException("Finish or cancel the current recording first.");
        if (!ScenarioRecordings.NativeReady()) throw new InvalidOperationException("BotController is unavailable. Check meta list and bc_status.");

        var tracks = definition.Bots.Select(bot => bot.Replay).OfType<string>().Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, name => _recordings.Load(definition.Map, name), StringComparer.Ordinal);
        var bots = definition.Bots.Select(bot =>
        {
            if (bot.Replay is not { } replay) return bot;
            var track = tracks[replay];
            if (bot.Weapon == ScenarioBot.RecordedLoadout)
                ScenarioReplayLoadout.ForTrack(track, owner.TeamNum == (byte)CsTeam.CounterTerrorist);
            return bot with { Start = track.Start };
        }).ToArray();

        CloseAttempt();
        var now = Server.TickedTime;
        _attempt = new Attempt(owner, definition, bots, tracks, now);
        try
        {
            _bots.Start(owner, bots, Server.CurrentTime);
            if (!IsAlive(owner)) owner.Respawn();
        }
        catch
        {
            CloseAttempt();
            throw;
        }

        _last[owner.SteamID] = definition.Id;
        GetPlaylistEditor(owner.SteamID, definition.Map).LastScenario = definition.Id;
        Say(owner, progress == null ? $"Setting up '{definition.Id}'…" : $"{progress.Position} · Setting up '{definition.Id}'…");
    }

    private void Tick()
    {
        var attempt = _attempt;
        CCSPlayerController? owner = null;
        try
        {
            _bots.TickCleanup();
            if (attempt == null && !_recordings.IsRecording) return;

            owner = attempt?.Owner();
            var practice = ScenarioBots.InPractice();
            _recordings.Tick(Server.CurrentTime, practice);
            if (attempt == null) return;
            if (!practice || owner == null || owner.TeamNum != attempt.Team ||
                !AdminManager.PlayerHasPermissions(owner, Permission) || HasOtherPlayer(owner))
            {
                Finish(owner, "Session ended because the player or practice mode changed.");
                return;
            }

            TickAttempt(attempt, owner, Server.TickedTime);
        }
        catch (Exception ex)
        {
            Log(ex);
            if (attempt != null) Finish(owner, $"Session ended. {ex.Message}");
            else if (_recordings.IsRecording) TryCleanup(_recordings.Cancel);
        }
    }

    private void TickAttempt(Attempt attempt, CCSPlayerController owner, double now)
    {
        if (attempt.Result is { } result)
        {
            Finish(owner, result);
            return;
        }

        if (attempt.Phase == Phase.Preparing)
        {
            if (now - attempt.StartedAt >= 12 + attempt.Bots.Length * 8)
                throw new InvalidOperationException("Timed out waiting for the player and bots to spawn.");
            if (owner.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } preparingPawn) return;

            if (preparingPawn.Handle != attempt.PlayerPawn)
            {
                PlaceAtStart(preparingPawn, attempt.Definition.PlayerStart);
                attempt.PlayerPawn = preparingPawn.Handle;
            }
            else
            {
                KeepAtStart(preparingPawn, attempt.Definition.PlayerStart);
            }

            if (_bots.TickSpawn(owner, attempt.Tracks, Server.CurrentTime)) Arm(attempt, owner);
            return;
        }

        if (!IsAlive(owner) || owner.PlayerPawn.Value?.Handle != attempt.PlayerPawn)
        {
            Finish(owner, attempt.Phase == Phase.Live ? "You died. Use .sc retry or .sc next." : "Player respawned before the start.");
            return;
        }

        foreach (var spec in attempt.Bots)
        {
            if (attempt.Eliminated.Contains(spec.Id)) continue;
            if (_bots.Find(spec.Id) is not { IsValid: true } bot)
                throw new InvalidOperationException($"Bot '{spec.Id}' left the scenario.");
            if (attempt.Phase == Phase.Live && attempt.Playing.Contains(spec.Id) && _recordings.Finished(bot) is { } progress)
            {
                attempt.Playing.Remove(spec.Id);
                _bots.FinishReplay(spec.Id, progress);
            }
        }

        var pawn = owner.PlayerPawn.Value!;
        if (attempt.Phase == Phase.Countdown &&
            (pawn.MoveType != MoveType_t.MOVETYPE_NONE || pawn.ActualMoveType != MoveType_t.MOVETYPE_NONE))
            throw new InvalidOperationException("The player's movement mode changed during the countdown.");
        if (attempt.Phase is Phase.Waiting or Phase.Countdown) KeepAtStart(pawn, attempt.Definition.PlayerStart);
        if (attempt.Phase == Phase.Countdown && now >= attempt.LiveAt)
            GoLive(attempt, owner, pawn, now);
        else
            _bots.TickBehavior(owner, attempt.Phase == Phase.Live);

        if (attempt.Phase != Phase.Live) return;

        if (ConVar.Find("buddha")?.GetPrimitiveValue<bool>() != false)
            Finish(owner, "Session ended because the server damage settings changed.");
        else if (now - attempt.LiveAt >= attempt.Definition.TimeLimit)
            Finish(owner, "Time expired. Use .sc retry or .sc next.");
    }

    private void Arm(Attempt attempt, CCSPlayerController owner)
    {
        var pawn = owner.PlayerPawn.Value!;
        var weapon = attempt.Definition.PlayerWeapon;
        if (weapon != "keep")
        {
            owner.RemoveWeapons();
            if (weapon == ScenarioDefinition.DefaultPlayerLoadout)
            {
                bool terrorist = attempt.Team == (int)CsTeam.Terrorist;
                GiveTraineeWeapon(owner, terrorist ? "weapon_knife_t" : "weapon_knife");
                GiveTraineeWeapon(owner, terrorist ? "weapon_glock" : "weapon_usp_silencer");
            }
            else GiveTraineeWeapon(owner, weapon);
        }

        pawn.Health = pawn.MaxHealth;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        PlaceAtStart(pawn, attempt.Definition.PlayerStart);
        attempt.PlayerPawn = pawn.Handle;
        attempt.EnableInfiniteAmmo();
        ClearUtility(attempt, pawn);
        attempt.Phase = Phase.Waiting;
        Say(owner, "Ready. Press a movement key to start the countdown. Movement unlocks at Go!");
    }

    private static void GiveTraineeWeapon(CCSPlayerController owner, string weapon)
    {
        if (owner.GiveNamedItem(weapon) == nint.Zero)
            throw new InvalidOperationException($"Could not equip '{weapon}'.");
    }

    private static void PlaceAtStart(CCSPlayerPawn pawn, ScenarioPoint start) =>
        pawn.Teleport(start.ToOrigin(), start.ToAngles(), new Vector(0, 0, 0));

    private void OnButtons(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if ((pressed & Directions) == 0 || _attempt is not { Phase: Phase.Waiting, Result: null } attempt ||
            !attempt.IsOwner(player) || player.PlayerPawn.Value is not { IsValid: true, LifeState: 0 } pawn ||
            pawn.Handle != attempt.PlayerPawn || player.TeamNum != attempt.Team || !ScenarioBots.InPractice() ||
            !AdminManager.PlayerHasPermissions(player, Permission) || HasOtherPlayer(player)) return;

        attempt.LiveAt = Server.TickedTime + 1;
        attempt.Phase = Phase.Countdown;
        try
        {
            attempt.FreezeMovement(pawn);
            pawn.Teleport(attempt.Definition.PlayerStart.ToOrigin(), null, new Vector(0, 0, 0));
            player.PrintToCenter("1 second to Go!");
        }
        catch (Exception ex)
        {
            Log(ex);
            Finish(player, $"Session ended. {ex.Message}");
        }
    }

    private static void KeepAtStart(CCSPlayerPawn pawn, ScenarioPoint start)
    {
        if (pawn.AbsOrigin is { } origin &&
            (Math.Abs(origin.X - start.X) > .01f || Math.Abs(origin.Y - start.Y) > .01f || Math.Abs(origin.Z - start.Z) > .01f))
            pawn.Teleport(start.ToOrigin(), null, new Vector(0, 0, 0));
    }

    private void ClearUtility(Attempt attempt, CCSPlayerPawn trainee)
    {
        var bots = attempt.Bots.Select(spec => _bots.RequireStagedPawn(spec.Id)).ToArray();
        ClearFlash(trainee);
        foreach (var pawn in bots) ClearFlash(pawn);

        var grenades = Utilities.GetAllEntities()
            .Where(entity => entity.IsValid && UtilityEntities.Contains(entity.DesignerName))
            .Select(entity => new CHandle<CBaseEntity>(entity.EntityHandle.Raw))
            .ToArray();
        foreach (var grenade in grenades)
            if (grenade.Value is { IsValid: true } entity && UtilityEntities.Contains(entity.DesignerName)) entity.Remove();
    }

    private static void ClearFlash(CCSPlayerPawn pawn)
    {
        var now = Server.CurrentTime;
        if (pawn.BlindUntilTime > now) pawn.BlindUntilTime = now;
        if (pawn.FlashDuration <= 0) return;
        pawn.FlashDuration = 0;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_flFlashDuration");
    }

    private void GoLive(Attempt attempt, CCSPlayerController owner, CCSPlayerPawn pawn, double now)
    {
        ClearUtility(attempt, pawn);
        var buddha = ConVar.Find("buddha") ?? throw new InvalidOperationException("Server damage settings are unavailable.");
        if (buddha.GetPrimitiveValue<bool>())
        {
            _restoreBuddha = true;
            buddha.SetValue(false);
        }
        if (buddha.GetPrimitiveValue<bool>()) throw new InvalidOperationException("Could not enable lethal damage.");

        _bots.TickBehavior(owner, true);
        foreach (var spec in attempt.Bots)
        {
            if (spec.Replay is not { } recording) continue;
            var bot = _bots.Find(spec.Id) ?? throw new InvalidOperationException($"Replay bot '{spec.Id}' is missing.");
            _recordings.Play(bot, attempt.Tracks[recording]);
            attempt.Playing.Add(spec.Id);
        }

        attempt.ReleaseMovement();
        attempt.LiveAt = now;
        attempt.Phase = Phase.Live;
        owner.PrintToCenter("Go!");
    }

    private HookResult OnDamage(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (_attempt is not { } attempt) return HookResult.Continue;
        var owner = attempt.Owner();
        var attacker = info.Attacker.Value?.Handle ?? nint.Zero;
        var ownerVictim = pawn.Handle == owner?.PlayerPawn.Value?.Handle;
        var ownerAttacker = attacker != nint.Zero && (attacker == owner?.Handle || attacker == owner?.PlayerPawn.Value?.Handle);
        var botVictim = false;
        var botAttacker = false;

        foreach (var spec in attempt.Bots)
        {
            if (_bots.Find(spec.Id) is not { } bot) continue;
            botVictim |= pawn.Handle == bot.PlayerPawn.Value?.Handle;
            botAttacker |= attacker != nint.Zero && (attacker == bot.Handle || attacker == bot.PlayerPawn.Value?.Handle);
        }

        if (!(ownerVictim || ownerAttacker || botVictim || botAttacker)) return HookResult.Continue;
        if (attempt.Phase != Phase.Live || attempt.Result != null) return HookResult.Handled;
        return (ownerAttacker && botVictim) || (botAttacker && ownerVictim) ||
            (ownerVictim && (ownerAttacker || info.Attacker.Value?.DesignerName is null or "worldspawn"))
            ? HookResult.Continue : HookResult.Handled;
    }

    private HookResult OnDeath(EventPlayerDeath gameEvent, GameEventInfo eventInfo)
    {
        if (_attempt is not { Phase: Phase.Live, Result: null } attempt || gameEvent.Userid is not { } victim)
            return HookResult.Continue;

        if (attempt.IsOwner(victim))
        {
            attempt.Result = "You died. Use .sc retry or .sc next.";
            return HookResult.Continue;
        }

        foreach (var spec in attempt.Bots)
        {
            if (_bots.Find(spec.Id)?.Handle != victim.Handle || !attempt.Eliminated.Add(spec.Id)) continue;
            if (attempt.Playing.Remove(spec.Id)) TryCleanup(() => _recordings.Stop(victim));
            _bots.MarkEliminated(spec.Id);
            if (spec.Objective && (gameEvent.Attacker is not { } killer || !attempt.IsOwner(killer)))
                attempt.Result = $"Target '{spec.Id}' died without being eliminated by you. Use .sc retry.";
            else if (attempt.Bots.All(bot => !bot.Objective || attempt.Eliminated.Contains(bot.Id)))
                attempt.Result = $"Cleared in {Math.Max(0, Server.TickedTime - attempt.LiveAt):F2}s. Use .sc retry or .sc next.";
            break;
        }
        return HookResult.Continue;
    }

    private void Finish(CCSPlayerController? owner, string message)
    {
        CloseAttempt();
        if (owner is { IsValid: true }) Say(owner, message);
    }

    private void CloseAttempt()
    {
        var attempt = _attempt;
        if (attempt == null && !_restoreBuddha) return;
        _attempt = null;
        if (attempt != null)
        {
            TryCleanup(attempt.ReleaseMovement);
            TryCleanup(attempt.RestoreInfiniteAmmo);
        }
        TryCleanup(_recordings.StopAll);
        TryCleanup(_bots.Clear);
        if (_restoreBuddha)
        {
            _restoreBuddha = false;
            TryCleanup(() =>
            {
                if (ScenarioBots.InPractice() && ConVar.Find("buddha") is { } buddha && !buddha.GetPrimitiveValue<bool>())
                    buddha.SetValue(true);
            });
        }
    }

    private void ResetMap()
    {
        CloseAttempt();
        TryCleanup(_recordings.ResetMap);
        TryCleanup(_bots.ResetMap);
        _last.Clear();
        _playlistProgress.Clear();
        _playlistEditors.Clear();
        _drafts.Clear();
    }

    private static bool IsAlive(CCSPlayerController player) => player.PlayerPawn.Value is { IsValid: true, LifeState: 0 };

    private static bool HasOtherPlayer(CCSPlayerController owner) => Utilities.GetPlayers()
        .Any(player => player is { IsValid: true, IsBot: false, IsHLTV: false, TeamNum: 2 or 3 } && player.Handle != owner.Handle);

    private static void Say(CCSPlayerController player, string message) => player.PrintToChat(Prefix + message);
    private static void Log(Exception exception) => Server.PrintToConsole($"{Prefix}{exception}");

    private static void TryCleanup(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception ex) { Log(ex); }
    }

    private enum Phase { Preparing, Waiting, Countdown, Live }

    private sealed class Attempt(CCSPlayerController owner, ScenarioDefinition definition, ScenarioBot[] bots,
        IReadOnlyDictionary<string, ScenarioTrack> tracks, double now)
    {
        private const string InfiniteAmmoCvar = "sv_infinite_ammo";
        private const int ScenarioAmmoMode = 2;
        private readonly int _slot = owner.Slot;
        private readonly nint _handle = owner.Handle;
        private readonly ulong _steamId = owner.SteamID;
        private (uint Pawn, MoveType_t MoveType, MoveType_t ActualMoveType)? _movementBeforeCountdown;
        private int? _previousInfiniteAmmo;

        public int Team { get; } = owner.TeamNum;
        public ScenarioDefinition Definition { get; } = definition;
        public ScenarioBot[] Bots { get; } = bots;
        public IReadOnlyDictionary<string, ScenarioTrack> Tracks { get; } = tracks;
        public double StartedAt { get; } = now;
        public HashSet<string> Eliminated { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Playing { get; } = new(StringComparer.Ordinal);
        public Phase Phase { get; set; }
        public nint PlayerPawn { get; set; }
        public double LiveAt { get; set; }
        public string? Result { get; set; }

        public bool IsOwner(CCSPlayerController player) => player is { IsValid: true, IsBot: false } &&
            player.Slot == _slot && player.Handle == _handle && player.SteamID == _steamId;

        public void EnableInfiniteAmmo()
        {
            var ammo = ConVar<int>.Find(InfiniteAmmoCvar) ??
                throw new InvalidOperationException("The server's infinite ammo setting is unavailable.");
            int previous = ammo.Value;
            if (previous == ScenarioAmmoMode) return;

            _previousInfiniteAmmo = previous;
            ammo.Value = ScenarioAmmoMode;
            if (ammo.Value != ScenarioAmmoMode) throw new InvalidOperationException("Could not set sv_infinite_ammo to 2.");
        }

        public void RestoreInfiniteAmmo()
        {
            if (_previousInfiniteAmmo is not { } previous) return;
            _previousInfiniteAmmo = null;
            if (ScenarioBots.InPractice() && ConVar<int>.Find(InfiniteAmmoCvar) is { Value: ScenarioAmmoMode } ammo)
                ammo.Value = previous;
        }

        public void FreezeMovement(CCSPlayerPawn pawn)
        {
            _movementBeforeCountdown = (pawn.EntityHandle.Raw, pawn.MoveType, pawn.ActualMoveType);
            pawn.MoveType = MoveType_t.MOVETYPE_NONE;
            pawn.ActualMoveType = MoveType_t.MOVETYPE_NONE;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
        }

        public void ReleaseMovement()
        {
            if (_movementBeforeCountdown is not { } movement) return;
            _movementBeforeCountdown = null;
            if (Owner()?.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != movement.Pawn) return;

            if (pawn.ActualMoveType == MoveType_t.MOVETYPE_NONE) pawn.ActualMoveType = movement.ActualMoveType;
            if (pawn.MoveType == MoveType_t.MOVETYPE_NONE)
            {
                pawn.MoveType = movement.MoveType;
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
            }
        }

        public CCSPlayerController? Owner()
        {
            var player = Utilities.GetPlayerFromSlot(_slot);
            return player != null && IsOwner(player) ? player : null;
        }
    }
}
