using System.Buffers.Binary;
using BotControllerApi;
using CounterStrikeSharp.API;

namespace CsScenario;

internal sealed partial record ScenarioTrack
{
    private const float ViewThreshold = .25f;
    private const float AnalogThreshold = .02f;
    private const ulong Modifiers = (ulong)(PlayerButtons.Duck | PlayerButtons.Speed | PlayerButtons.Walk);
    private const ulong Actions = (ulong)(PlayerButtons.Attack | PlayerButtons.Attack2 | PlayerButtons.Attack3 |
        PlayerButtons.Jump | PlayerButtons.Duck | PlayerButtons.Forward | PlayerButtons.Back |
        PlayerButtons.Moveleft | PlayerButtons.Moveright | PlayerButtons.Left | PlayerButtons.Right |
        PlayerButtons.Use | PlayerButtons.Reload | PlayerButtons.Speed | PlayerButtons.Walk |
        PlayerButtons.Zoom | PlayerButtons.Weapon1 | PlayerButtons.Weapon2 | PlayerButtons.Inspect |
        PlayerButtons.Grenade1 | PlayerButtons.Grenade2 | PlayerButtons.Alt1 | PlayerButtons.Alt2);

    private static bool Moving(in MovementSnapshot s) =>
        s.VelX * s.VelX + s.VelY * s.VelY + s.VelZ * s.VelZ >= 1f;

    private static bool Changed(in MovementSnapshot a, in MovementSnapshot b) =>
        Math.Abs(a.OriginX - b.OriginX) >= .02f || Math.Abs(a.OriginY - b.OriginY) >= .02f ||
        Math.Abs(a.OriginZ - b.OriginZ) >= .02f || Math.Abs(a.DuckAmount - b.DuckAmount) >= .005f ||
        a.Ducked != b.Ducked || a.Ducking != b.Ducking || a.DesiresDuck != b.DesiresDuck ||
        a.MoveType != b.MoveType || a.ActualMoveType != b.ActualMoveType;

    private static bool Turned(float pitch, float yaw, float oldPitch, float oldYaw) =>
        Math.Abs(pitch - oldPitch) >= ViewThreshold || Math.Abs(MathF.IEEERemainder(yaw - oldYaw, 360)) >= ViewThreshold;

    // Called only on a validated, stopped capture. Never modify a shared or imported track.
    internal ScenarioTrack TrimIdle()
    {
        int first = Ticks.Length, last = -1, sub = 0;
        float anchorPitch = Ticks[0].Pre.Pitch, anchorYaw = Ticks[0].Pre.Yaw;
        int turnStart = 0;
        float priorPitchStep = 0, priorYawStep = 0;
        bool sustainedTurn = false;
        for (int i = 0; i < Ticks.Length; i++)
        {
            ref readonly var tick = ref Ticks[i];
            ref readonly var pre = ref tick.Pre;
            ref readonly var post = ref tick.Post;
            ref readonly var cmd = ref Commands[i];
            // A stationary held modifier is part of the initial pose. Its edges still count.
            ulong held = pre.Buttons | post.Buttons | cmd.Buttons;
            ulong buttons = (held & ~Modifiers) | (pre.Buttons ^ post.Buttons) | pre.Buttons1 | pre.Buttons2 |
                post.Buttons1 | post.Buttons2 | cmd.Buttons1 | cmd.Buttons2;
            bool active = tick.EventFlags != 0 || Moving(pre) || Moving(post) || Changed(pre, post) ||
                Math.Abs(cmd.ForwardMove) >= AnalogThreshold || Math.Abs(cmd.LeftMove) >= AnalogThreshold ||
                Math.Abs(cmd.UpMove) >= AnalogThreshold || (cmd.Fields & WeaponSelectField) != 0 && cmd.WeaponSelect > 0;

            if (i > 0)
            {
                ref readonly var previous = ref Commands[i - 1];
                active |= Changed(Ticks[i - 1].Post, pre) || ((cmd.Buttons ^ previous.Buttons) & Actions) != 0 ||
                    (cmd.Fields & previous.Fields & 128) != 0 && cmd.LeftHandDesired != previous.LeftHandDesired;
                // WeaponDefIndex is sampled AFTER the command. Keep the prior item for a first-tick switch.
                if (Ticks[i - 1].WeaponDefIndex != tick.WeaponDefIndex)
                {
                    first = Math.Min(first, i - 1);
                    active = true;
                }
            }

            // Compare against a stable reference as well as within a tick, so slow turns accumulate.
            ref readonly var prior = ref (i == 0 ? ref pre : ref Ticks[i - 1].Post);
            float pitchStep = post.Pitch - prior.Pitch;
            float yawStep = MathF.IEEERemainder(post.Yaw - prior.Yaw, 360);
            // Only extend the edges along continuous motion in the same direction.
            if (pitchStep * priorPitchStep + yawStep * priorYawStep <= 0)
            {
                turnStart = i;
                sustainedTurn = false;
            }
            priorPitchStep = pitchStep;
            priorYawStep = yawStep;
            if (Turned(pre.Pitch, pre.Yaw, anchorPitch, anchorYaw) ||
                Turned(post.Pitch, post.Yaw, anchorPitch, anchorYaw) ||
                Turned(post.Pitch, post.Yaw, pre.Pitch, pre.Yaw))
            {
                first = Math.Min(first, turnStart);
                sustainedTurn = true;
                anchorPitch = post.Pitch;
                anchorYaw = post.Yaw;
            }
            active |= sustainedTurn ||
                (cmd.Fields & 32) != 0 && (cmd.MouseDx is < -8 or > 8 || cmd.MouseDy is < -8 or > 8) ||
                (cmd.Fields & 8) != 0 && Turned(cmd.Pitch, cmd.Yaw, pre.Pitch, pre.Yaw);
            float pitch = 0, yaw = 0;
            for (int j = 0; j < tick.NumSubtick; j++)
            {
                ref readonly var move = ref Subticks[sub++];
                buttons |= move.Button;
                pitch += move.PitchDelta;
                yaw += move.YawDelta;
                active |= Math.Abs(move.AnalogForward) >= AnalogThreshold || Math.Abs(move.AnalogLeft) >= AnalogThreshold ||
                    Math.Abs(pitch) >= ViewThreshold || Math.Abs(yaw) >= ViewThreshold;
            }
            if (!active && (buttons & Actions) == 0) continue;
            first = Math.Min(first, i);
            last = i;
        }

        if (last < 0)
            throw new InvalidOperationException("No activity recorded. Previous take unchanged. Use .sc trim off for an idle take.");
        if (first == 0 && last == Ticks.Length - 1) return this;

        // History messages carry their own command clock. BotController rebases each on replay.
        int subStart = 0, subEnd = 0, historyStart = 0, historyEnd = 0;
        for (int i = 0; i <= last; i++)
        {
            if (i == first) (subStart, historyStart) = (subEnd, historyEnd);
            subEnd += (int)Ticks[i].NumSubtick;
            if (History.Length > 0)
                historyEnd += 4 + BinaryPrimitives.ReadInt32LittleEndian(History.AsSpan(historyEnd));
        }
        var trimmed = new ScenarioTrack(Ticks[first..(last + 1)], Subticks[subStart..subEnd],
            Commands[first..(last + 1)], History[historyStart..historyEnd]);
        trimmed.Validate();
        return trimmed;
    }
}
