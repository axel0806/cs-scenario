using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec3 = System.Numerics.Vector3;

namespace CsScenario;

// CS2's collision trace doesn't expose volumetric smoke. Approximate a deployed cloud
// for the lifetime of its detonation event. Never scan the entity list in the aim loop.
internal sealed class SmokeClouds
{
    private readonly Dictionary<int, (Vec3 Center, float Expires)> _clouds = new();
    public void Add(int id, float x, float y, float z, float now) =>
        _clouds[id] = (new Vec3(x, y, z + 48), now + 20);
    public void Remove(int id) => _clouds.Remove(id);
    public void Clear() => _clouds.Clear();

    internal bool Blocks(Vec3 from, Vec3 to, float now)
    {
        if (_clouds.Count == 0) return false;
        Vec3 line = to - from;
        float lengthSquared = Math.Max(.001f, line.LengthSquared());
        foreach (var (center, expires) in _clouds.Values)
        {
            if (now >= expires) continue;
            float t = Math.Clamp(Vec3.Dot(center - from, line) / lengthSquared, 0, 1);
            if (Vec3.DistanceSquared(center, from + t * line) <= 144 * 144) return true;
        }
        return false;
    }
}

internal sealed class CombatState
{
    private float? _acquired;
    private int _shots;
    public float NextAction;
    public float StrafeUntil;
    public int Side = 1;
    public float NextSwitch;

    internal bool Ready(bool visible, float now, int reactionMs)
    {
        if (!visible)
        {
            _acquired = null;
            _shots = 0;
            StrafeUntil = 0;
            return false;
        }
        _acquired ??= now;
        return now >= _acquired + reactionMs / 1000f;
    }

    internal bool Fired(float now, float cycle, int burst)
    {
        NextAction = now + cycle;
        if (++_shots < burst) return false;
        _shots = 0;
        NextAction = now + Math.Max(cycle, .23f);
        return true;
    }

    internal void Strafe(float now, int side)
    {
        NextAction = Math.Max(NextAction, now + .32f);
        Side = side;
        StrafeUntil = now + .14f;
    }

    // Project velocity onto Source's forward/left axes and brake before the next burst.
    internal static (float Forward, float Left) Brake(float x, float y, float yaw)
    {
        float speed = MathF.Sqrt(x * x + y * y);
        if (speed < 15) return default;
        var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180f);
        return (-(x * cos + y * sin) / speed, (x * sin - y * cos) / speed);
    }
}

internal sealed partial class ScenarioBots
{
    private static readonly TraceOptions Sight = new() { InteractsWith = Masks.Shot | Contents.BlockLos };
    private static readonly TraceOptions Path = new() { InteractsWith = Masks.PlayerSolid };

    private static Vec3 Eye(CCSPlayerPawn pawn)
    {
        var origin = pawn.AbsOrigin ?? throw new InvalidOperationException("A player lost their position.");
        var offset = pawn.ViewOffset;
        return new Vec3(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z);
    }

    // Trace and view calls are synchronous on the game thread. Reuse their native buffers.
    private readonly Vector _from = new(0, 0, 0);
    private readonly Vector _to = new(0, 0, 0);
    private readonly QAngle _view = new(0, 0, 0);

    private void Aim(CCSPlayerPawn pawn, float pitch, float yaw)
    {
        _view.X = Math.Clamp(pitch, -89f, 89f);
        _view.Y = MathF.IEEERemainder(yaw, 360);
        SetFacing(pawn, _view, null);
    }

    private bool Visible(CCSPlayerPawn pawn, CCSPlayerPawn target, float now, out Vec3 delta)
    {
        delta = default;
        if (pawn.BlindUntilTime > now) return false;
        var from = Eye(pawn);
        var aim = Eye(target);
        if (Smokes.Blocks(from, aim, now)) return false;
        (_from.X, _from.Y, _from.Z) = (from.X, from.Y, from.Z);
        (_to.X, _to.Y, _to.Z) = (aim.X, aim.Y, aim.Z);
        var trace = Trace.TraceEndShape(_from, _to, pawn, Sight);
        if (trace.IsAllSolid || trace.DidHit() && trace.HitEntity()?.Handle != target.Handle) return false;
        delta = aim - from;
        return true;
    }

    private static void CancelAction(Actor actor)
    {
        if (actor.ActionInjection <= 0) return;
        // A consumed single-command token can already have expired.
        BotController.CancelUsercmdInjection(actor.Slot, actor.ActionInjection);
        actor.ActionInjection = 0;
    }

    private static void Press(Actor actor, PlayerButtons button)
    {
        CancelAction(actor);
        actor.ActionInjection = BotController.InjectUsercmd(actor.Slot, (ulong)button);
        if (actor.ActionInjection <= 0) throw new InvalidOperationException("BotController rejected defender input.");
    }

    private void Defend(Actor actor, CCSPlayerController bot, CCSPlayerPawn pawn, CCSPlayerController owner)
    {
        var now = Server.CurrentTime;
        var state = actor.Combat;
        var spec = actor.Request.Spec;
        Vec3 delta = default;
        bool visible = owner.PlayerPawn.Value is { IsValid: true, LifeState: 0 } target &&
            Visible(pawn, target, now, out delta);
        bool ready = state.Ready(visible, now, actor.FinishedReplay ? spec.ReactionMs : 180);
        if (!visible) CancelAction(actor);
        float pitch = 0, yaw = 0;
        if (visible)
        {
            const float degrees = 180f / MathF.PI;
            pitch = -MathF.Atan2(delta.Z, MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y)) * degrees;
            yaw = MathF.Atan2(delta.Y, delta.X) * degrees;
        }

        // Preserve the original steady cadence for authored stationary defenders.
        if (!actor.FinishedReplay)
        {
            if (!visible) return;
            Aim(pawn, pitch, yaw);
            if (!ready || now < state.NextAction) return;
            bool empty = pawn.WeaponServices?.ActiveWeapon.Value is { Clip1: 0 };
            Press(actor, empty ? PlayerButtons.Reload : PlayerButtons.Attack);
            state.NextAction = now + (empty ? .5f : .16f);
            return;
        }

        MaintainCrouch(actor);
        bool mobile = spec.PostReplay == PostReplayMode.Combat;
        var velocity = pawn.AbsVelocity;
        bool grounded = (pawn.Flags & 1) != 0;
        bool strafe = mobile && grounded && ready && now < state.StrafeUntil;
        var move = strafe ? (0f, (float)state.Side) :
            grounded ? CombatState.Brake(velocity.X, velocity.Y, pawn.EyeAngles.Y) : default;
        Move(actor, move.Item1, move.Item2);

        var weapon = SelectFirearm(actor, pawn, now, visible);
        if (weapon?.VData is not { } data || !ready) return;
        if (pawn.ShotsFired > 0 && pawn.AimPunchServices is { } punch)
        {
            var recoil = punch.PredictableBaseAngle;
            pitch -= recoil.X * 2;
            yaw -= recoil.Y * 2;
        }
        // Only update view after the reaction interval. Never write position or velocity.
        Aim(pawn, pitch, yaw);
        if (!grounded || strafe || now < state.NextAction || weapon.InReload || weapon.Clip1 <= 0 ||
            weapon.NextPrimaryAttackTick > bot.TickBase) return;

        int mode = weapon.WeaponMode == 0 ? 0 : 1;
        float maxSpeed = data.MaxSpeed.Values[mode] * .28f;
        if (velocity.X * velocity.X + velocity.Y * velocity.Y > maxSpeed * maxSpeed) return;
        bool sniper = data.WeaponType == CSWeaponType.WEAPONTYPE_SNIPER_RIFLE;
        if (sniper && !pawn.IsScoped && weapon.NextSecondaryAttackTick <= bot.TickBase)
        {
            Press(actor, PlayerButtons.Attack2);
            state.NextAction = now + .25f;
            return;
        }

        int burst = !data.IsFullAuto || sniper ? 1 : delta.LengthSquared() > 900 * 900 ? 3 : 5;
        float cycle = Math.Max(.05f, data.CycleTime.Values[mode]);
        Press(actor, PlayerButtons.Attack);
        if (!state.Fired(now, cycle, burst) || !mobile) return;
        if (CanStrafe(pawn, yaw, -state.Side)) state.Strafe(now, -state.Side);
        else if (CanStrafe(pawn, yaw, state.Side)) state.Strafe(now, state.Side);
    }

    private static CCSWeaponBase? SelectFirearm(Actor actor, CCSPlayerPawn pawn, float now, bool visible)
    {
        if (pawn.WeaponServices is not { } inventory) return null;
        var state = actor.Combat;
        var active = inventory.ActiveWeapon.Value is { IsValid: true } item ? item.As<CCSWeaponBase>() : null;
        var slot = active?.VData?.GearSlot;
        bool firearm = slot is gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL;
        if (firearm && (active!.Clip1 > 0 || active.InReload)) return active;
        if (now < state.NextSwitch) return null;
        // Don't interrupt the engine's release animation at the end of a stationary throw.
        if (slot == gear_slot_t.GEAR_SLOT_GRENADES &&
            active!.As<CBaseCSGrenade>() is { PinPulled: true } or { ThrowAnimating: true } or { ThrowTime: > 0 })
            return null;

        state.NextSwitch = now + .4f;
        if (!firearm || visible)
        {
            int best = 0, rank = 0;
            var weapons = inventory.MyWeapons;
            for (int i = 0; i < weapons.Count; i++)
            {
                if (weapons[i].Value is not { IsValid: true } owned || owned.Handle == active?.Handle) continue;
                var candidate = owned.As<CCSWeaponBase>();
                var gear = candidate.VData?.GearSlot;
                if (gear is not (gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL)) continue;
                if (firearm && candidate.Clip1 <= 0) continue;
                int score = (candidate.Clip1 > 0 ? 2 : 0) + (gear == gear_slot_t.GEAR_SLOT_RIFLE ? 2 : 1);
                if (score <= rank) continue;
                rank = score;
                best = candidate.AttributeManager.Item.ItemDefinitionIndex;
            }
            if (best > 0 && BotController.SwitchBotWeapon(actor.Slot, best)) return null;
        }
        if (firearm && active!.Clip1 == 0) Press(actor, PlayerButtons.Reload);
        return null;
    }

    private static void Move(Actor actor, float forward, float left)
    {
        if (actor.Movement == 0)
        {
            actor.Movement = BotController.StartUsercmdMovement(actor.Slot, forward, left);
            if (actor.Movement <= 0) throw new InvalidOperationException("BotController rejected combat movement.");
        }
        else if (actor.LastMove != (forward, left) &&
            !BotController.UpdateUsercmdMovement(actor.Slot, actor.Movement, forward, left))
            throw new InvalidOperationException("BotController lost combat movement.");
        actor.LastMove = (forward, left);
    }

    private static bool CanStrafe(CCSPlayerPawn pawn, float yaw, int side)
    {
        if (pawn.AbsOrigin is not { } origin) return false;
        var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180f);
        var start = new Vector(origin.X, origin.Y, origin.Z + 16);
        var end = new Vector(start.X - sin * side * 48, start.Y + cos * side * 48, start.Z);
        var path = Trace.TraceEndShape(start, end, pawn, Path);
        if (path.IsAllSolid || path.DidHit()) return false;
        var floor = Trace.TraceEndShape(end, new Vector(end.X, end.Y, end.Z - 36), pawn, Path);
        return !floor.IsAllSolid && floor.DidHit();
    }
}
