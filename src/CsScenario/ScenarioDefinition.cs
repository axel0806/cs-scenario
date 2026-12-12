using System.Security.Cryptography;
using System.Text;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsScenario;

internal enum BotBehavior { Passive, Defender, Replay }
internal enum PostReplayMode { Hold, Defend, Combat }

internal sealed record ScenarioPoint(float X, float Y, float Z, float Pitch, float Yaw, float Roll = 0)
{
    public Vector ToOrigin() => new(X, Y, Z);
    public QAngle ToAngles() => new(Pitch, Yaw, Roll);

    public void Validate()
    {
        if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z) ||
            !float.IsFinite(Pitch) || !float.IsFinite(Yaw) || !float.IsFinite(Roll))
            throw new InvalidDataException("Starting positions and angles must be finite.");
    }

    public static ScenarioPoint Capture(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value is not { IsValid: true, LifeState: 0, AbsOrigin: { } origin } pawn)
            throw new InvalidOperationException("You must be alive to capture a starting point.");

        var angles = pawn.EyeAngles;
        return new ScenarioPoint(origin.X, origin.Y, origin.Z, angles.X, angles.Y, angles.Z);
    }
}

internal sealed record ScenarioBot(
    string Id, ScenarioPoint Start, BotBehavior Behavior, bool Crouch, bool Objective, string Weapon, string? Replay = null,
    PostReplayMode PostReplay = PostReplayMode.Hold, int ReactionMs = 150)
{
    internal const string RecordedLoadout = "recorded";

    internal static ScenarioBot ConfigureReplay(ScenarioBot bot, ScenarioBot? previous) =>
        bot.Behavior != BotBehavior.Replay ? bot : bot with
        {
            PostReplay = previous?.Behavior == BotBehavior.Replay ? previous.PostReplay :
                bot.Weapon == "none" ? PostReplayMode.Hold : PostReplayMode.Combat,
            ReactionMs = previous?.ReactionMs ?? 150
        };
}

internal sealed record ScenarioDefinition(
    string Id, string Map, ScenarioPoint PlayerStart, List<ScenarioBot> Bots, string PlayerWeapon = "keep", int TimeLimit = 30)
{
    internal const string DefaultPlayerLoadout = "default";
    public const int MaxBots = 8;
    public const int MaxTimeLimit = 300;

    public void Validate()
    {
        if (Id is null || Id != ScenarioNames.Id(Id)) throw new InvalidDataException("Invalid scenario ID.");
        if (string.IsNullOrWhiteSpace(Map)) throw new InvalidDataException("A scenario needs a map.");
        if (PlayerStart == null) throw new InvalidDataException("Set the player's starting point first.");
        PlayerStart.Validate();
        if (PlayerWeapon is null || (PlayerWeapon != DefaultPlayerLoadout && PlayerWeapon != ScenarioNames.Weapon(PlayerWeapon, "keep")))
            throw new InvalidDataException("Invalid trainee weapon.");
        if (TimeLimit is < 1 or > MaxTimeLimit) throw new InvalidDataException($"The time limit must be 1–{MaxTimeLimit} seconds.");
        if (Bots is null || Bots.Count is < 1 or > MaxBots)
            throw new InvalidDataException($"Add between one and {MaxBots} bots.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hasTarget = false;
        foreach (var bot in Bots)
        {
            if (bot is null || bot.Id is null || bot.Id != ScenarioNames.Id(bot.Id) || !ids.Add(bot.Id))
                throw new InvalidDataException("Bot IDs must be valid and unique within the scenario.");
            if (bot.Start is null) throw new InvalidDataException($"Bot '{bot.Id}' needs a starting point.");
            bot.Start.Validate();
            if (bot.Weapon is null || bot.Weapon != ScenarioNames.BotWeapon(bot.Weapon, bot.Behavior))
                throw new InvalidDataException($"Bot '{bot.Id}' has an invalid weapon.");
            if (!Enum.IsDefined(bot.Behavior) || (bot.Behavior == BotBehavior.Replay) != !string.IsNullOrWhiteSpace(bot.Replay))
                throw new InvalidDataException($"Bot '{bot.Id}' needs a valid behavior and a recording only for replay.");
            if (bot.Behavior == BotBehavior.Defender && bot.Weapon == "none")
                throw new InvalidDataException($"Defender '{bot.Id}' needs a firearm.");
            if (!Enum.IsDefined(bot.PostReplay) || bot.Behavior != BotBehavior.Replay && bot.PostReplay != PostReplayMode.Hold ||
                bot.ReactionMs is < 120 or > 180)
                throw new InvalidDataException($"Bot '{bot.Id}' has invalid post-replay settings.");
            hasTarget |= bot.Objective;
        }

        if (!hasTarget) throw new InvalidDataException("Mark at least one bot as a target.");
    }
}

internal static class ScenarioNames
{
    public static string Id(string value)
    {
        var id = value.ToLowerInvariant();
        if (id.Length is < 1 or > 48 || !IsLetterOrDigit(id[0]) || !id.All(IsNameCharacter))
            throw new ArgumentException("Use 1–48 lowercase letters, digits, hyphens or underscores, starting with a letter or digit.");
        return id;
    }

    public static string Weapon(string value, string sentinel)
    {
        var weapon = value.ToLowerInvariant();
        if (weapon != sentinel && (!weapon.StartsWith("weapon_", StringComparison.Ordinal) ||
            weapon.Length is <= 7 or > 48 || !weapon.All(character => IsLetterOrDigit(character) || character == '_')))
            throw new ArgumentException($"Use a weapon classname such as weapon_ak47 or '{sentinel}'.");
        return weapon;
    }

    public static string BotWeapon(string value, BotBehavior behavior) =>
        behavior == BotBehavior.Replay && value.Equals(ScenarioBot.RecordedLoadout, StringComparison.OrdinalIgnoreCase)
            ? ScenarioBot.RecordedLoadout : Weapon(value, "none");

    public static string MapDirectory(string map)
    {
        var normalized = map.ToLowerInvariant();
        return normalized.Length is > 0 and <= 80 && normalized.All(IsNameCharacter)
            ? normalized
            : "@" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static bool IsNameCharacter(char value) => IsLetterOrDigit(value) || value is '_' or '-';
    private static bool IsLetterOrDigit(char value) => value is >= 'a' and <= 'z' or >= '0' and <= '9';
}
