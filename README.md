# CS Scenario

CS Scenario is a CounterStrikeSharp plugin for repeatable CS2 drills in MatchZy practice. An admin saves a trainee start, places opponents and plays the drill against passive targets, stationary defenders or bots following recorded inputs. Each map has its own scenarios. One trainee can run an attempt at a time.

## Set up a first peek

Join T or CT, enter MatchZy practice with `.prac` and use an account with the `@css/root` permission. The trainee must be the only human on a playing team. Spectators can watch. If someone joins T or CT during an attempt, the plugin aborts it. Type the commands below in chat.

1. Stand at the start of the peek, face the intended angle and enter `.sc new corner-peek`. This captures your feet position and view angles.
2. Walk to the defender's position, face the approach and enter `.sc defender corner`. This places a standing defender with an AK-47 at your position and facing.
3. Enter `.sc limit 20`, then `.sc save`.
4. Enter `.sc play corner-peek` and wait for the drill to arm. Release any held movement key and press a direction. You stay at your saved start for one second. At **Go!**, movement, defenders and damage become live and your 20 seconds begin.
5. Kill the target to succeed. Death or timeout ends the run. Enter `.sc retry` for another attempt or `.sc next` to play the next saved drill on this map.

To move the defender later, use `.sc edit corner-peek`, walk to the new location, repeat `.sc defender corner` and save. Capture positions on the map version where you intend to practice.

Each attempt clears grenade projectiles, smokes and fire across the practice map when the drill arms and again at **Go!**. It also clears flash effects on the trainee and staged scenario bots. Players and replay bots keep their staged loadouts.

New scenarios equip the trainee with a knife and a Glock on T or a USP-S on CT. Use `.sc weapon ak47` to choose a single weapon, `.sc weapon keep` to use your current inventory or `.sc weapon default` to restore the team loadout. Previously saved scenarios retain their weapon setting.

An armed attempt sets `sv_infinite_ammo 2` for unlimited reserve ammo with normal reloads. When the attempt ends in practice, the plugin restores the previous value if the setting still matches what it applied.

## Playlists

1. `.sc playlist warmup` selects a playlist on the current map.
2. `.sc add` adds the drill you last saved or started. To pick a named drill, use `.sc add boost`. The first addition saves the playlist.
3. `.sc run` starts at the first entry. Use `.sc next` to advance and `.sc retry` to repeat the current drill. The list wraps around and can contain repeat entries.

| Command | Effect |
| --- | --- |
| `.sc playlist` | List this map’s playlists. |
| `.sc playlist warmup` | Select `warmup` and show its numbered entries. |
| `.sc play @warmup` | Start `warmup` from the first entry. |
| `.sc add @warmup boost` | Append directly to `warmup`. |
| `.sc move @warmup 3 1` | Move entry 3 to the first position. |
| `.sc remove @warmup 2` | Remove entry 2. |
| `.sc edit @warmup boost peek` | Replace the list in the order given. |

Playlist edits save immediately. Use `.sc run` again to start the selected playlist with its edited order. You can also give scenario names after a new playlist’s name to save a list in one command. `.sc save` saves the scenario draft. Starting a standalone drill with `.sc play peek` returns `.sc next` to alphabetical order.

Deleting a scenario removes all its entries from the current map's saved playlists. An emptied playlist is still available for `.sc add`. If your current playlist entry is deleted, use `.sc run` or `.sc play @warmup` to start the updated playlist.

## Commands

Use `.sc` in chat or `css_sc` in the client console before each action. The `.scenario` and `css_scenario` prefixes also work. Weapon arguments accept both `ak47` and `weapon_ak47`. Choose short IDs such as `corner-peek` or `boost_base`. Scenario and bot IDs allow up to 48 letters, digits, hyphens or underscores and must start with a letter or digit. A saved drill holds one to eight bots with unique IDs.

| Action | Effect |
| --- | --- |
| `new <id>` | Start a draft for the current map and capture your start. |
| `edit <id>` | Load a saved scenario for editing. Each admin has a separate draft. |
| `player` | Replace the draft's trainee start with your current origin and facing. |
| `weapon <weapon_name\|default\|keep>` | Equip a single weapon, the team knife and sidearm, or the trainee's current inventory. |
| `limit <seconds>` | Set the live attempt limit from 1 to 300 seconds. Defaults to 30. |
| `target <id> [stand\|crouch]` | Place an unarmed objective at your position and facing. Defaults to standing. |
| `defender <id> [weapon] [stand\|crouch]` | Place a stationary armed objective at your position and facing. Defaults to standing with an AK-47. |
| `support <id> [stand\|crouch]` | Place an unarmed support bot at your position and facing. Defaults to crouching. |
| `replay [recording]` | Use your latest saved or imported take on this map, or name a saved take. The bot uses the take's name, start and recorded gear. |
| `replay <id> <recording> [weapon\|none]` | Choose a bot ID for a saved replay. Leave the weapon blank for recorded gear or use `none` for an unarmed replay. |
| `bot <id> <passive\|defender\|replay> <stand\|crouch> <target\|support> <weapon_name\|none\|recorded> [recording]` | Set every bot option. Passive bots and defenders use your position and facing. Replay bots use the take's start and accept `recorded` for automatic gear. A manually armed replay carries its recorded knife and grenade types alongside the configured weapon. |
| `remove <bot-id>` | Remove the named bot from the draft. |
| `save` | Validate the draft and persist it for this map. Include at least one target. |
| `delete <scenario-id>` | Permanently delete a saved scenario on this map, close drafts editing it and remove its playlist entries. If it is running, its owner can delete it to stop the attempt. |
| `list` | List this map's saved scenarios. |
| `play [id\|@playlist]` | Start a saved scenario or the first entry in a playlist. Omitting the ID chooses a random scenario on the current map. |
| `retry` | Restage the current playlist entry or most recent drill. |
| `next` | Advance in playlist order, or alphabetically when playing standalone drills. Wraps to the first entry. |
| `stop` | End the scenario session and clean up its bots. |
| `status` | Inspect the session, playlist position, draft, practice flag and native controller availability. |
| `help [bot\|playlist]` | Show the in-game command summary, bot syntax or playlist commands. |
| `trim on` / `trim off` | Automatically trim new takes (default on). Applies to this admin's next captures until map change or plugin reload. |
| `postreplay <hold\|defend\|combat> [id]` | Set a draft replay bot's behavior after the take ends. |
| `difficulty expert [id] [ms]` | Set an expert replay bot's reaction time to 150 ms, or specify 120–180 ms after its ID. |
| `record <name>` | Start capturing your inputs for a named recording on this map. |
| `recordstop` | Finish and save the recording. |
| `recordcancel` | Discard the active capture. |
| `import <name>` | Save a copy of the current map's latest completed BotReplay take. Requires BotReplay 1.5.0 with the export API. |

## Choose the bot for the drill

All scenario bots start each attempt with full kevlar and a helmet, including unarmed targets and support bots.

- **Passive target.** For crosshair placement, use `.sc target wide`. It holds the authored pose. The run ends when you kill every bot marked `target`.
- **Stationary defender.** For a contested peek, use `defender` with a firearm. Its scripted aim and fire use line of sight to the trainee and real weapon shots while its position stays fixed.
- **Static boost.** At the base position enter `.sc support base`. Move to the legal position for the upper bot's feet and enter `.sc defender top`. Use a practice partner or the map geometry to reach the intended height. A standing base needs a correspondingly higher upper position. Support bots do not count toward the objective.
- **Recorded peek with a grenade.** Carry an AK-47 and a grenade, draw your knife, and enter `.sc record swing` at the opponent's start. Run with the knife, throw the grenade, switch to the AK-47, and enter `.sc recordstop`. Enter `.sc replay` to add `swing` to your draft with its recorded gear, then `.sc save`. The bot follows the recorded inputs, including weapon switches and attacks, and then fights with its remaining gear. Automatic loadouts support standard grenades and one item per other gear slot. The knife and Zeus share a slot in BotController's lookup. The server's carry limits and ammo settings apply.

If you already record with BotReplay, run `.botrec` and `.botstop`, then use `.sc import swing` and `.sc replay` on the same map. The original take is also available through `.botplay`. After a plugin reload or map change, select a saved take by name, for example `.sc replay swing`. If a different bot already uses that ID, give the replay a custom one with `.sc replay swinger swing`.

## Record a move and fight the replay

In practice, stand at the trainee start for `new`, then move to the enemy start before `record`. With a rifle drawn, wait a few seconds, select and throw a smoke, run into position, draw the rifle again and wait before `recordstop`.

```text
.prac
.sc new instamid
.sc record swing
.sc recordstop
.sc replay swing
.sc save
.sc play instamid
```

Press a fresh direction once armed. Playback starts at **Go!**. Use `.sc retry` for another attempt.

**Trim** runs once when a new capture stops, including the two-minute automatic stop. It keeps a single interval from the first action through the last, including pauses, button releases, subticks, switches, drops and deceleration. A switch may need one preceding frame to retain the original item. Small analog inputs below 0.02 and view jitter below 0.25° are filtered. Held attacks still count. A stationary held walk or crouch modifier alone does not extend the take. An idle-only trimmed take is rejected without replacing the old file. Use `.sc trim off` before recording deliberate waits at either end, then `.sc trim on` to restore the default. Imports and existing files keep their original timing.

**Choose the handoff** in the draft and use `.sc save`. The shorthand addresses the last replay you added or selected, or the only replay in a loaded draft. Specify an ID to select a different bot. Reassigning an existing replay ID keeps its settings. Each bot has its own reaction timer and controls, even when two bots share a take.

```text
.sc edit instamid
.sc postreplay hold
.sc postreplay defend
.sc postreplay combat
.sc difficulty expert
.sc difficulty expert swing 135
.sc save
```

- `hold` retains the final pose with attacks suppressed. Older scenarios that omit `postReplay` and new explicitly unarmed replays default to this mode.
- `defend` brakes and fights from the end of the route. Residual momentum and external forces can move the pawn.
- `combat` is the default for new armed replays. It adds short lateral steps between bursts with clearance and floor checks. This is local movement without navigation or pursuit behind cover.
- Both combat modes use a sight trace to the trainee's eyes and restart reaction time after losing sight or being flashed. Smoke uses approximate spheres from detonation to expiry. Irregular smoke, temporary holes, shot spread and weapon-specific animations need live verification. Expert fire uses engine cycle times, approximate aim-punch correction, speed checks, bursts, reloads and inventory switches. The reaction setting is a minimum delay, rounded to the next tick. Deployment, movement and reloads can delay the shot.
- Only items seen in the recording can be inferred. Draw a firearm during the take or use `.sc replay swing swing ak47` before saving for a grenade-only recording. Without a usable firearm the bot cannot shoot. The handoff does not grant items, refill ammo or reset health.

**Compatibility.** The binary format stays `CSSREC01`. The new `postReplay` and `reactionMs` JSON fields are optional. Older plugin versions ignore these fields and can discard them when resaving. Back up the scenario and its recordings together.

BotController [v0.9.2](https://github.com/XBribo/CS2-Bot-Controller/tree/v0.9.2/src/features) skips native AI updates under an All lock and applies replay commands separately. Unlocking would leave combat subject to practice cvars and the native profile, which this API can only read. The plugin keeps the AI lock, releases staging inputs for playback and rebinds the same pawn after native playback clears its binding. It checks the native generation sequence and the last observed cursor. For one-command takes or a skipped final cursor sample, it also checks the final position and view. Larger cursor gaps or a replacement binding abort the attempt. The API cannot conclusively distinguish an interruption near the last command from normal completion. Qualify cursor timing, aiming and input behavior on the server before rollout.

## Build and stage

The target stack is Linux CS2 with Metamod:Source, CounterStrikeSharp 1.0.379 (.NET 10), MatchZy 0.9.2 and the native BotController v0.9.2 shared module distributed with BotReplay. MatchZy integration reads practice state and creates practice bots through its bot manager. Game and plugin updates can change these interfaces. Check the actual staging versions with `meta list`, `css_plugins list` and `bc_status`. The reference Compose image falls back to CounterStrikeSharp 1.0.378 if managed updates cannot fetch a newer release.

From the project root, use a .NET 10 SDK with access to the project's package references.

```sh
dotnet build src/CsScenario/CsScenario.csproj -c Release -o ./dist
dotnet run --project tests/CsScenario.Tests -c Release
```

For an explicitly designated staging server, install `CsScenario.dll` and its generated `CsScenario.deps.json` in `game/csgo/addons/counterstrikesharp/plugins/CsScenario/` inside the game volume. Load the plugin with `css_plugins load CsScenario` at the server console. If already loaded, use `css_plugins reload CsScenario`. The existing BotReplay installation provides the shared native module. Verify the managed plugin appears in `css_plugins list`, then perform the [in-game acceptance checklist](STAGING.md).

To stage `import`, install [BotReplay 1.5.0](https://github.com/axel0806/botreplay/releases/tag/v1.5.0) or a compatible later release with the scenario export API.

## Release conventions

Use the same installable ZIP layout as BotReplay and RoundSummary. [BotReplay v1.0.0](https://github.com/axel0806/botreplay/releases/tag/v1.0.0), [RoundSummary v1.0.0](https://github.com/axel0806/roundsummary/releases/tag/v1.0.0), [CS Scenario v0.1.0](https://github.com/axel0806/cs-scenario/releases/tag/v0.1.0).

1. Match the Git tag `v<version>` to the plugin's `ModuleVersion` and title the GitHub release `CS Scenario v<version>`. Build the commit targeted by the tag in Release configuration using the command above.
2. Attach one installable archive named `CsScenario-v<version>.zip`. Arrange the contents so operators can extract it directly into the server's `game/csgo/` directory.

   ```text
   addons/counterstrikesharp/plugins/CsScenario/CsScenario.dll
   addons/counterstrikesharp/plugins/CsScenario/CsScenario.deps.json
   CsScenario-LICENSE.txt
   CsScenario-BotController-NOTICE.txt
   ```

   Copy the license from `LICENSE` and the notice from `src/CsScenario/vendor/LICENSE`. The server supplies the shared BotController native module.

3. Keep the release notes brief. Summarize the changes, give the `game/csgo/` extraction path and `css_plugins load CsScenario` command, list the runtime requirements, and link to the README at the release tag.
4. Verify that the published tag points to the built commit, then download the ZIP and check its contents against the build output.

## Data and updates

Use `.sc save` to write the draft to `game/csgo/addons/counterstrikesharp/configs/plugins/CsScenario/scenarios/<map>/<id>.json`. For example, `dust2-nest` on Dust2 is saved as `scenarios/de_dust2/dust2-nest.json` under that plugin's config directory. Saved scenarios persist across map changes and server restarts. Map names containing paths use a hashed directory name. Named recordings live in the sibling `recordings/<map>/<name>.csrec` tree. Recording names follow the same rules as scenario IDs. Capture attempts to save automatically at two minutes, and each map can hold up to 128 named recordings. Saving over a recording name updates the route used by drills that reference it. Back up the entire `configs/plugins/CsScenario/` directory to keep scenarios and their referenced recordings together.

Use `.sc delete dust2-nest` in chat or `css_sc delete dust2-nest` in the client console with `@css/root` in MatchZy practice. When the command reports success, `.sc list` reflects the deletion immediately and any associated bot recordings remain available for other drills.

Save bots with explicit weapons for scenarios you need to open with CsScenario v0.1.1. Automatic loadouts store `recorded` as the bot weapon and use the existing recording file.

Playlists live in the sibling `playlists/<map>/<name>.json` tree. They reference saved scenario IDs and survive server restarts. A map can hold up to 128 playlists, each with up to 64 entries.

Before reverting to v0.1.3, save a named weapon or `keep` for scenarios using the `default` loadout, and refill playlists emptied by scenario deletion. Those values require v0.1.4 or later.

In the reference Compose stack, the `cs2` service stores the game in the `cs2-data` volume. The managed entrypoint overlays the Metamod, CounterStrikeSharp, MatchZy and BotReplay packages on restart. A separate `plugins/CsScenario/` directory survives that overlay. The stack's config backup includes the `configs/` tree. Keep the matching plugin build separately so you can restore it alongside the data after replacing a volume.

MatchZy practice normally enables `buddha`. The plugin temporarily disables it during the live attempt so death can end the drill, then restores its prior value while practice is still active. The attempt ends on the trainee's death even if MatchZy subsequently respawns the trainee.

## Project and license

The [development plan](PLAN.md) covers gameplay sequencing and integration decisions. The project includes code adapted from BotReplay under the GNU Affero General Public License v3 and bindings originating in CS2-Bot-Controller. See the [license](LICENSE), [BotController vendor notice](src/CsScenario/vendor/LICENSE), [BotReplay source](https://github.com/axel0806/botreplay) and [BotController source](https://github.com/XBribo/CS2-Bot-Controller).
