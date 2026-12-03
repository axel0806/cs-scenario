# Scenario practice development plan

The first playable drill is a repeatable peek. An admin chooses a starting position and facing, places an opponent, saves the drill, then practices it from the same start. The same setup supports a second defender, a crouching boost partner or an opponent following a recorded route.

## Implementation sequence

| Step | Work | Acceptance criterion |
| --- | --- | --- |
| 1. Author a drill | Capture the trainee and bot origins and view angles in game. Give every bot a stable ID, role, stance, weapon and behavior. Validate and save the drill under its map. | After a plugin reload, the author can edit the drill and play it from the original start. |
| 2. Stage the attempt | Check the caller and MatchZy practice state, reserve the session, create the scenario bots, and place the actors. Wait for all required actors to be ready before arming. | An unrelated bot survives completion, cancellation and a failed setup. A retry recreates the same lineup. |
| 3. Start on movement | Clear deployed utility and arm at the saved start. Detect a fresh directional movement input and hold the trainee at the start for one second. Clear any new utility, then enable movement, bot behavior, damage and the attempt clock together. | Looking around, holding an old key through reset or waiting at the start leaves the drill armed. The first new direction starts a one-second countdown in place. |
| 4. Resolve the drill | Count the deaths of objective bots. End the attempt on the last objective kill, trainee death or timeout. Make retry and progression explicit commands. | A surviving support bot does not block success. The trainee can retry a loss and advance manually after success. |
| 5. Exercise the opponent types | Hold passive bots in the authored pose. Let a stationary defender aim and fire at the moving trainee. Save a named movement recording and play it back on the same map. | Demonstrate a passive angle, a stationary defender, a two-bot boost and a recorded peek on a staging server. |
| 6. Reuse an existing take | Add a read-only BotReplay export. Import the completed current-map take into a named scenario recording. | `.botplay` still runs the original take. CsScenario can replay the imported copy after both plugins reload. |
| 7. Qualify against the server build | Exercise MatchZy practice transitions, native recording/playback, bot ownership, damage timing, cleanup and restoration. Record exact component versions and outcomes. | Each applicable case in the [staging checklist](STAGING.md) has a result from a real game server. |

## Decisions that affect gameplay

- **Placement.** Capture positions on the running map so each server can author drills for its map build. Save facing along with position. For a static boost, author the base and upper actor separately at legal feet heights, with a clear standing or crouching pose for each.
- **Start timing.** Use server time for the grace period and elapsed attempt time. The trainee can cross a corner during the grace period. A defender can only engage once the drill is live and it has line of sight.
- **Recording semantics.** Exact playback submits the recorded movement, view and attack inputs. The map, collisions, recoil and other actors can change the outcome. A stationary defender uses live aim. Combining a recorded route with live aim requires separate evidence that the controller can preserve movement while replacing recorded view and attack input.
- **Lifetime.** Scope one session to its owning trainee and map. Track only bots created for that attempt. On delayed spawn, death, disconnect or teardown, recheck entity identity before touching a player slot. Release plugin-owned state on every exit path.

## Follow-up after staging

Collect a short drill pack using positions captured on the actual maps. Start with one corner and one static boost. Save a recording of a strafe peek and qualify it after a CS2 or BotController update. Revisit hybrid recorded movement with live aim only after testing how the native controller resolves locomotion, view angles and attacks in the same tick.
