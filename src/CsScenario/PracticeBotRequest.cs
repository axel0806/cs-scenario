using System.Collections;
using System.Reflection;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Plugin;
using CounterStrikeSharp.API.Core.Plugin.Host;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsScenario;

// MatchZy 0.9.2 has no public bot capability. Its queue stores the exact Position
// object in pracUsedBots after a claim. This token distinguishes our request even
// from a simultaneous .bot issued by the same player at the same coordinates.
internal sealed class PracticeBotRequest
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? ManagerField = typeof(Application).GetField("_pluginManager", Instance);
    private readonly object match;
    private readonly CCSPlayerController owner;
    private readonly object spot;
    private readonly byte team;
    private readonly uint ownerPawn;
    private readonly byte ownerGroup;
    private readonly byte ownerAttributeGroup;
    private readonly FieldInfo? collisionTimerField;
    private object? collisionTimer;
    private readonly Dictionary<string, string> botSettings = new();
    internal readonly ScenarioBot Spec;

    private PracticeBotRequest(object match, CCSPlayerController owner, object spot, byte team, ScenarioBot spec)
    {
        this.match = match;
        this.owner = owner;
        this.spot = spot;
        this.team = team;
        Spec = spec;
        var pawn = owner.PlayerPawn.Value!;
        ownerPawn = pawn.EntityHandle.Raw;
        ownerGroup = pawn.Collision.CollisionGroup;
        ownerAttributeGroup = pawn.Collision.CollisionAttribute.CollisionGroup;
        collisionTimerField = match.GetType().GetField("collisionGroupTimer", Instance);
        foreach (var name in new[] { "bot_stop", "bot_freeze", "bot_zombie" })
            if (ConVar.Find(name) is { } setting)
                botSettings[name] = setting.StringValue;
    }

    internal static object? FindLoadedPlugin(string fullName) =>
        (ManagerField?.GetValue(Application.Instance) as IPluginManager)?.GetLoadedPlugins()
            .SingleOrDefault(p => p.State == PluginState.Loaded && p.Plugin?.GetType().FullName == fullName)?.Plugin;

    private static object? CurrentMatch() => FindLoadedPlugin("MatchZy.MatchZy");

    public static bool InPractice()
    {
        try
        {
            var match = CurrentMatch();
            return match?.GetType().GetField("isPractice", Instance)?.GetValue(match) is true;
        }
        catch { return false; }
    }

    private static Dictionary<int, Dictionary<string, object>>? Roster(object match) =>
        match.GetType().GetField("pracUsedBots", Instance)?.GetValue(match) as Dictionary<int, Dictionary<string, object>>;

    private static InvalidOperationException Incompatible() =>
        new("The installed MatchZy practice bot manager is incompatible. The scenario requires the MatchZy 0.9.2 request queue.");

    // All operations execute synchronously on the server thread. Leave an existing
    // request alone. The caller retries when MatchZy finishes servicing it.
    public static void Submit(CCSPlayerController owner, ScenarioBot spec, Action<PracticeBotRequest> remember)
    {
        var match = CurrentMatch() ?? throw Incompatible();
        var type = match.GetType();
        if (type.GetField("isPractice", Instance)?.GetValue(match) is not true)
            throw new InvalidOperationException("MatchZy practice ended.");
        if (type.GetField("isSpawningBot", Instance)?.GetValue(match) is not bool busy ||
            type.GetField("pendingBotRequests", Instance)?.GetValue(match) is not ICollection queue)
            throw Incompatible();
        if (busy || queue.Count != 0) return;
        var roster = Roster(match) ?? throw Incompatible();
        // MatchZy sweeps untracked bots after every bot_add. Refuse to trigger
        // that sweep if it could kick an unrelated bot, including a connecting one.
        if (Utilities.FindAllEntitiesByDesignerName<CCSPlayerController>("cs_player_controller").Any(p =>
                p.IsValid && p.IsBot && !p.IsHLTV && (p.Connected is PlayerConnectedState.Connecting or PlayerConnectedState.Connected) &&
                (p.UserId is not int id || !roster.TryGetValue(id, out var row) ||
                 !row.TryGetValue("controller", out var value) || value is not CCSPlayerController tracked ||
                 !tracked.IsValid || tracked.EntityHandle.Raw != p.EntityHandle.Raw)))
            throw new InvalidOperationException("A bot outside MatchZy's practice roster is present. Starting would let MatchZy kick it.");
        if (ConVar.Find("bot_quota_mode")?.StringValue != "normal" || ConVar.Find("bot_quota")?.GetPrimitiveValue<int>() != roster.Count)
            throw new InvalidOperationException("MatchZy's bot quota and tracked practice roster differ. The scenario cannot safely request another bot.");

        var hasOption = type.GetMethod("HasLaunchOption", BindingFlags.Public | BindingFlags.Static);
        if (hasOption?.Invoke(null, ["-nobots"]) is not bool disabled) throw Incompatible();
        if (disabled) throw new InvalidOperationException("The server was started with -nobots.");
        if (type.GetMethod("HasFreeSlotForBot", Instance)?.Invoke(match, null) is not bool space) throw Incompatible();
        if (!space) throw new InvalidOperationException("MatchZy has no free slot for another practice bot.");

        var team = (byte)(owner.TeamNum == (byte)CsTeam.Terrorist ? CsTeam.CounterTerrorist : CsTeam.Terrorist);
        var positionType = type.Assembly.GetType("MatchZy.Position") ?? throw Incompatible();
        var requestType = type.GetNestedType("BotRequest", BindingFlags.NonPublic) ?? throw Incompatible();
        var enqueue = queue.GetType().GetMethod("Enqueue", [requestType]) ?? throw Incompatible();
        var dispatch = type.GetMethod("StartNextBotRequest", Instance) ?? throw Incompatible();
        var spot = Activator.CreateInstance(positionType, spec.Start.ToOrigin(), spec.Start.ToAngles()) ?? throw Incompatible();
        var nativeRequest = Activator.CreateInstance(requestType, owner, spec.Crouch, false, (CsTeam)team, spot) ?? throw Incompatible();
        var pending = new PracticeBotRequest(match, owner, spot, team, spec);
        enqueue.Invoke(queue, [nativeRequest]);
        remember(pending); // A dispatch exception may still leave a delayed MatchZy claim.
        dispatch.Invoke(match, null);
    }

    public bool TeamMatches(CCSPlayerController bot) => bot.TeamNum == team;

    // MatchZy freezes all bots during allocation. Its server commands are applied
    // before the claim timer fires. Undo only the settings still at that value.
    public void RestoreBotSettings()
    {
        if (ReferenceEquals(CurrentMatch(), match) && InPractice() &&
            match.GetType().GetField("isSpawningBot", Instance)?.GetValue(match) is false)
            foreach (var (name, before) in botSettings)
                if (ConVar.Find(name) is { } cv && cv.StringValue is "1" or "true" && cv.StringValue != before)
                    cv.StringValue = before;
        botSettings.Clear();
    }

    public void RestoreOwnerCollision()
    {
        // MatchZy normally restores the pair once they stop overlapping. If we
        // disconnect the bot first, its timer sees an invalid pawn and exits.
        if (collisionTimer == null || !ReferenceEquals(collisionTimerField?.GetValue(match), collisionTimer) ||
            !owner.IsValid || owner.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != ownerPawn) return;
        const byte debris = (byte)CollisionGroup.COLLISION_GROUP_DEBRIS;
        if (pawn.Collision.CollisionGroup == debris) pawn.Collision.CollisionGroup = ownerGroup;
        if (pawn.Collision.CollisionAttribute.CollisionGroup == debris)
            pawn.Collision.CollisionAttribute.CollisionGroup = ownerAttributeGroup;
    }

    public Dictionary<int, Dictionary<string, object>>? CurrentRoster() =>
        ReferenceEquals(CurrentMatch(), match) ? Roster(match) : null;

    public static Dictionary<int, Dictionary<string, object>>? ActiveRoster() =>
        CurrentMatch() is { } active ? Roster(active) : null;

    public bool Owns(Dictionary<string, object> row) =>
        row.TryGetValue("owner", out var player) && ReferenceEquals(player, owner) &&
        row.TryGetValue("position", out var position) && ReferenceEquals(position, spot);

    public CCSPlayerController? Claimed()
    {
        var roster = CurrentRoster();
        if (roster == null) return null;
        foreach (var (uid, row) in roster)
        {
            if (Owns(row) && row.TryGetValue("controller", out var value) &&
                value is CCSPlayerController bot && bot.IsValid && bot.IsBot && !bot.IsHLTV &&
                bot.UserId == uid)
            {
                collisionTimer ??= collisionTimerField?.GetValue(match);
                return bot;
            }
        }
        return null;
    }
}
