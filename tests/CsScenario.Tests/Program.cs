using System.Runtime.InteropServices;
using System.Text.Json;
using System.Numerics;
using BotControllerApi;
using CounterStrikeSharp.API;
using CsScenario;

var folder = Directory.CreateTempSubdirectory("scenario-test-");
int passed = 0;
try
{
    Run("aligned frames, signed subticks, variable history and round trip", Alignment);
    Run("noise, wrapped angles and idle overwrite", Idle);
    Run("slow turns, subtick input and duck", Views);
    Run("stationary throw, release, initial switch and gear", Grenade);
    Run("maximum capture and residual velocity", Coasting);
    Run("legacy JSON, draft selection and mixed settings", Settings);
    Run("end cursor, replacement and retries", Handoff);
    Run("smoke, reacquisition, bursts and braking", Combat);
    Console.WriteLine($"{passed} checks passed");
}
finally { folder.Delete(true); }

void Run(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
    passed++;
}

static void Check(bool ok)
{
    if (!ok) throw new Exception("Assertion failed");
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static ScenarioTrack Take(int length)
{
    var track = new ScenarioTrack(new ReplayTick[length], [], new ReplayCommandFrame[length], []);
    for (int i = 0; i < length; i++) track.Ticks[i].WeaponDefIndex = 7;
    return track;
}

static byte[] Bytes<T>(T[] data) where T : struct => MemoryMarshal.AsBytes(data.AsSpan()).ToArray();

void Alignment()
{
    var track = Take(9) with { Subticks = new SubtickMove[5] };
    var frames = new List<byte[]>();
    for (int i = 0; i < 9; i++)
    {
        byte[] payload = Enumerable.Repeat((byte)i, i % 3).ToArray();
        frames.Add([.. BitConverter.GetBytes(payload.Length), .. payload]);
        track.Commands[i].MouseDx = i;
        track.Ticks[i].Pre = track.Ticks[i].Post = new MovementSnapshot { OriginX = 77, Yaw = 173, Pitch = -7 };
    }
    track = track with { History = frames.SelectMany(x => x).ToArray() };
    track.Ticks[0].NumSubtick = track.Ticks[6].NumSubtick = track.Ticks[8].NumSubtick = 1;
    track.Ticks[2].NumSubtick = 2;
    track.Subticks[1] = new SubtickMove { When = -.35f, Button = (ulong)PlayerButtons.Jump, Pressed = 1 };
    track.Subticks[2].When = .75f;
    track.Ticks[2].Pre.VelX = 22;
    track.Commands[6].Buttons2 = (ulong)PlayerButtons.Attack;
    var copy = ScenarioTrack.FromBotReplay(Bytes(track.Ticks), Bytes(track.Subticks), Bytes(track.Commands), track.History);
    var trimmed = copy.TrimIdle();
    Check(copy.Ticks.Length == 9 && trimmed.Ticks.Length == 5);
    Check(trimmed.Start == new ScenarioPoint(77, 0, 0, -7, 173) && trimmed.Ticks[0].Pre.VelX == 22);
    Check(trimmed.History.SequenceEqual(frames.Skip(2).Take(5).SelectMany(x => x)));
    Check(Bytes(trimmed.Subticks).SequenceEqual(Bytes(track.Subticks[1..4])));
    Check(Bytes(trimmed.Commands).SequenceEqual(Bytes(track.Commands[2..7])));
    var path = Path.Combine(folder.FullName, "aligned.csrec");
    trimmed.Save(path, "de_test");
    var read = ScenarioTrack.Read(path, "de_test");
    Check(Bytes(read.Ticks).SequenceEqual(Bytes(track.Ticks[2..7])));
    Check(read.History.SequenceEqual(trimmed.History));
    Reject<InvalidDataException>(() => ScenarioTrack.Read(path, "another_map"));
    Reject<InvalidDataException>(() => ScenarioTrack.FromBotReplay(Bytes(track.Ticks), Bytes(track.Subticks),
        Bytes(track.Commands), track.History[..^1]));
}

void Idle()
{
    var track = Take(5);
    foreach (ref var t in track.Ticks.AsSpan())
    {
        t.Pre.Yaw = 179.99f;
        t.Post.Yaw = -179.99f;
        t.Pre.VelZ = .04f;
    }
    track.Commands[1] = new ReplayCommandFrame { Fields = 32 | 64, MouseDx = 1, LeftMove = .001f };
    var path = Path.Combine(folder.FullName, "existing.csrec");
    track.Save(path, "map");
    var before = File.ReadAllBytes(path);
    Reject<InvalidOperationException>(() => track.TrimIdle().Save(path, "map"));
    Check(before.SequenceEqual(File.ReadAllBytes(path)) && ScenarioTrack.Read(path, "map").Ticks.Length == 5);
    var recordings = new ScenarioRecordings(folder.FullName);
    Check(recordings.TrimEnabled(1));
    recordings.SetTrim(1, false);
    Check(!recordings.TrimEnabled(1) && recordings.TrimEnabled(2));
    recordings.ResetMap();
    Check(recordings.TrimEnabled(1));
}

static void Views()
{
    var track = Take(10);
    for (int i = 0; i < 10; i++)
    {
        track.Ticks[i].Pre.Yaw = i * .1f;
        track.Ticks[i].Post.Yaw = (i + 1) * .1f;
    }
    Check(track.TrimIdle().Ticks.Length == 10);
    track = Take(20);
    for (int i = 0; i < 20; i++)
    {
        track.Commands[i].Buttons = (ulong)(PlayerButtons.Duck | PlayerButtons.Walk);
        track.Ticks[i].Pre = track.Ticks[i].Post = new MovementSnapshot { Ducked = 1, DuckAmount = 1 };
    }
    track.Commands[8].Buttons1 = (ulong)PlayerButtons.Attack2;
    Check(track.TrimIdle().Ticks is [{ Pre.DuckAmount: 1 }]);
    track = Take(9) with { Subticks = [new SubtickMove { PitchDelta = .4f }] };
    track.Ticks[3].NumSubtick = 1;
    track.Ticks[5].Post.Ducking = 1;
    track.Ticks[6].Pre.Ducking = 1;
    Check(track.TrimIdle().Ticks.Length == 4);
    var cmd = Take(8);
    cmd.Commands[3].Fields = 8;
    cmd.Commands[3].Pitch = 15;
    Check(cmd.TrimIdle().Ticks.Length == 1);
}

static void Grenade()
{
    Check(ScenarioReplayLoadout.InitialDefinition(46, false) == 48);
    Check(ScenarioReplayLoadout.InitialDefinition(48, true, 7) == 46);
    Check(ScenarioReplayLoadout.InitialDefinition(45, false, 7) == 45);
    Check(ScenarioReplayLoadout.InitialDefinition(16, false, 7) == 7);
    var track = Take(100);
    for (int i = 0; i < 100; i++)
        track.Ticks[i].WeaponDefIndex = i < 12 ? BotController.KnifeDef : i < 57 ? 45 : 7;
    track.Commands[12] = new ReplayCommandFrame { Fields = 64, WeaponSelect = 45 };
    for (int i = 28; i < 38; i++) track.Commands[i].Buttons = (ulong)PlayerButtons.Attack;
    track.Commands[38].Buttons1 = (ulong)PlayerButtons.Attack;
    var trimmed = track.TrimIdle();
    Check(trimmed.Ticks.Length == 47 && trimmed.Commands[1].WeaponSelect == 45);
    Check(trimmed.Commands[27].Buttons1 == 1 && trimmed.History.Length == 0);
    Check(ScenarioReplayLoadout.ForTrack(track, true).SequenceEqual(ScenarioReplayLoadout.ForTrack(trimmed, true)));
    foreach (ref var t in track.Ticks.AsSpan()) t.WeaponDefIndex = 45;
    track.Commands[12] = default;
    Check(track.TrimIdle().Ticks.Length == 11);
}

static void Coasting()
{
    var track = Take(ScenarioTrack.MaximumTicks);
    track.Commands[10].ForwardMove = 1;
    track.Ticks[11].Post.VelX = 55;
    track.Ticks[12].Pre.VelX = 5;
    track.Ticks[13].Pre.VelX = 1;
    Check(track.TrimIdle().Ticks.Length == 4);
    track.Commands[0].Buttons1 = (ulong)PlayerButtons.Duck;
    track.Commands[^1].Buttons = (ulong)PlayerButtons.Reload;
    Check(ReferenceEquals(track, track.TrimIdle()));
}

void Settings()
{
    var catalog = new ScenarioCatalog(folder.FullName);
    var map = Directory.CreateDirectory(Path.Combine(folder.FullName, "de_test"));
    var path = Path.Combine(map.FullName, "test.json");
    File.WriteAllText(path, """
        {"id":"test","map":"de_test","playerStart":{},"bots":[
        {"id":"old","start":{},"behavior":"replay","objective":true,"weapon":"recorded","replay":"swing"}]}
        """);
    var scenario = catalog.Load("de_test", "test");
    var old = scenario.Bots.Single();
    Check(old.PostReplay == PostReplayMode.Hold && old.ReactionMs == 150);
    Check(ScenarioBot.ConfigureReplay(old with { Replay = "changed" }, old).PostReplay == PostReplayMode.Hold);
    var added = ScenarioBot.ConfigureReplay(old with { Id = "new", Objective = false }, null);
    Check(added.PostReplay == PostReplayMode.Combat);
    var draft = new CsScenarioPlugin.Draft(scenario, true);
    scenario.Bots.Add(added);
    Reject<ArgumentException>(() => draft.Configure("postreplay", ["postreplay", "combat"]));
    draft.Configure("postreplay", ["postreplay", "defend", "new"]);
    draft.Configure("difficulty", ["difficulty", "expert", "new", "120"]);
    Reject<ArgumentException>(() => draft.Configure("difficulty", ["difficulty", "expert", "new", "1"]));
    draft.Configure("postreplay", ["postreplay", "combat"]);
    catalog.Save(scenario, true);
    var bots = catalog.Load("de_test", "test").Bots;
    Check(bots[0] == old && bots[1] == (added with { ReactionMs = 120 }));
    File.WriteAllText(path, File.ReadAllText(path).Replace("\"combat\"", "2"));
    Reject<JsonException>(() => catalog.Load("de_test", "test"));
}

static void Handoff()
{
    Check(ReplayProgress.MatchesEnd(new MovementSnapshot { Yaw = 180 }, 0, 0, 0, 0, -180));
    Check(!ReplayProgress.MatchesEnd(default, 0, 5, 0, 0, 0));
    for (ulong i = 1; i <= 20; i++)
    {
        var a = new ReplayProgress(i, 3);
        var b = new ReplayProgress(i + 1, 1);
        Check(!a.Finished(i, 0, false) && !b.Finished(i + 1, 0, false) && b.Finished(0, -1, true));
        Check(!a.Finished(i, 1, false) && !a.Finished(i, 2, false) && a.Finished(0, -1, true));
        a.VerifyRebound(i + 2);
        Reject<InvalidOperationException>(() => a.VerifyRebound(i + 4));
        var batched = new ReplayProgress(i, 5);
        Check(!batched.Finished(i, 3, false) && batched.Finished(0, -1, true));
        Reject<InvalidOperationException>(() => batched.Finished(0, -1, false));
        Reject<InvalidOperationException>(() => new ReplayProgress(i, 5).Finished(0, -1, true));
        Reject<InvalidOperationException>(() => new ReplayProgress(i, 1).Finished(0, -1, false));
        Reject<InvalidOperationException>(() => new ReplayProgress(i, 1).Finished(i + 1, -1, true));
        Reject<InvalidOperationException>(() => new ReplayProgress(i, 1).Finished(i + 1, 0, true));
    }
}

static void Combat()
{
    var smoke = new SmokeClouds();
    smoke.Add(1, 200, 0, 0, 0);
    var from = new Vector3(0, 0, 64);
    var to = new Vector3(400, 0, 64);
    Check(smoke.Blocks(from, to, 1) && !smoke.Blocks(from, to, 21));
    Check(!smoke.Blocks(from, from - to, 1));
    smoke.Remove(1);
    Check(!smoke.Blocks(from, to, 1));
    var state = new CombatState();
    Check(!state.Ready(true, 1, 150) && !state.Ready(true, 1.14f, 150) && state.Ready(true, 1.16f, 150));
    Check(!state.Fired(2, .1f, 2));
    Check(state.StrafeUntil == 0);
    Check(state.Fired(2.1f, .1f, 2));
    state.Strafe(2.1f, -1);
    Check(state.StrafeUntil > 2.1f && state.NextAction > state.StrafeUntil);
    Check(!state.Ready(false, 2.2f, 150) && state.StrafeUntil == 0 && !state.Ready(true, 3, 150));
    Check(CombatState.Brake(100, 0, 0) == (-1f, 0f) && CombatState.Brake(0, 0, 0) == default);
    Check(CombatState.Brake(100, 0, 90).Left > .99f);
}
