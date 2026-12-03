# CS Scenario

CS Scenario is a CounterStrikeSharp plugin for repeatable CS2 drills in MatchZy practice. An admin saves a trainee start, places opponents and plays the drill against passive targets, stationary defenders or bots following recorded inputs. Each map has its own scenarios. One trainee can run an attempt at a time.

## Set up a first peek

Join T or CT, enter MatchZy practice with `.prac` and use an account with the `@css/root` permission. The trainee must be the only human on a playing team. Spectators can watch. If someone joins T or CT during an attempt, the plugin aborts it. Type the commands below in your client console. In chat, use `.scenario` in place of `css_scenario`.

1. Stand at the start of the peek, face the intended angle and enter `css_scenario new corner-peek`. This captures your feet position and view angles.
2. Walk to the defender's position, face the approach and enter `css_scenario bot corner defender stand target weapon_ak47`. The plugin captures that position and facing for the bot.
3. Enter `css_scenario limit 20`, then `css_scenario save`.
4. Enter `css_scenario play corner-peek` and wait for the drill to arm. Release any held movement key and press a direction. You move immediately. One second later the defenders activate, damage becomes live and your 20 seconds begin.
5. Kill the target to succeed. Death or timeout ends the run. Enter `css_scenario retry` for another attempt or `css_scenario next` to play the next saved drill on this map.

To move the defender later, use `css_scenario edit corner-peek`, walk to the new location, repeat the `bot corner …` command and save. Capture positions on the map version where you intend to practice.

## Commands

Use the prefix `css_scenario` in the console or `.scenario` in chat before each action. Choose short IDs such as `corner-peek` or `boost_base`. Scenario and bot IDs allow up to 48 letters, digits, hyphens or underscores and must start with a letter or digit. A saved drill holds one to eight bots with unique IDs.

| Action | Effect |
| --- | --- |
| `new <id>` | Start a draft for the current map and capture your start. |
| `edit <id>` | Load a saved scenario for editing. Each admin has a separate draft. |
| `player` | Replace the draft's trainee start with your current origin and facing. |
| `weapon <weapon_name\|keep>` | Select the trainee weapon, e.g. `weapon_m4a1`. The default `keep` uses the available loadout. |
| `limit <seconds>` | Set the live attempt limit from 1 to 300 seconds. Defaults to 30. |
| `bot <id> <passive\|defender\|replay> <stand\|crouch> <target\|support> <weapon_name\|none> [recording]` | Add or replace a bot. Passive bots and defenders use your current position and facing. Replay bots use the recording's start. Armed replay bots carry its knife and grenade types alongside the configured weapon. |
| `remove <bot-id>` | Remove the named bot from the draft. |
| `save` | Validate the draft and persist it for this map. Include at least one target. |
| `list` | List this map's saved scenarios. |
| `play [id]` | Start a saved scenario. Omitting the ID chooses a random scenario on the current map. |
| `retry` | Restage the current or most recent drill. |
| `next` | Advance alphabetically through this map's saved drills and wrap to the first. |
| `stop` | End the scenario session and clean up its bots. |
| `status` | Inspect the session, draft, practice flag and native controller availability. |
| `help` | Show the in-game command summary. |
| `record <name>` | Start capturing your inputs for a named recording on this map. |
| `recordstop` | Finish and save the recording. |
| `recordcancel` | Discard the active capture. |
| `import <name>` | Save a copy of the current map's latest completed BotReplay take. Requires BotReplay 1.5.0 with the export API. |

## Choose the bot for the drill

- **Passive target.** For crosshair placement, use `css_scenario bot wide passive stand target none`. It holds the authored pose. The run ends when you kill every bot marked `target`.
- **Stationary defender.** For a contested peek, use `defender` with a firearm. Its scripted aim and fire use line of sight to the trainee and real weapon shots while its position stays fixed.
- **Static boost.** At the base position enter `css_scenario bot base passive crouch support none`. Move to the legal position for the upper bot's feet and enter `css_scenario bot top defender stand target weapon_m4a1`. Use a practice partner or the map geometry to reach the intended height. A standing base needs a correspondingly higher upper position. Support bots do not count toward the objective.
- **Recorded peek with a grenade.** Carry an AK-47 and a grenade, draw your knife, and enter `css_scenario record swing` at the opponent's start. Run with the knife, throw the grenade, switch to the AK-47, and enter `css_scenario recordstop`. Add the bot to your draft with `css_scenario bot swinger replay stand target weapon_ak47 swing` and save. The bot starts at the captured position and follows the recorded inputs, including weapon switches and attacks. Use the same firearm in the bot command as in the recording. The server's grenade carry limits and ammo settings apply. Use `none` for an unarmed replay. Once the recording ends, the bot holds its final pose. A moving replay with independent live aim is a future investigation.

If you already record with BotReplay, run `.botrec` and `.botstop` as usual, then use `.scenario import swing` while still on the same map. Assign `swing` to a replay bot using the command above. You can still run `.botplay` on the original take. For scenario playback, author the bot with the weapon it needs. BotReplay's own `.botplay` continues to supply grenades for its normal grenade practice workflow.

## Build and stage

The target stack is Linux CS2 with Metamod:Source, CounterStrikeSharp 1.0.379 (.NET 10), MatchZy 0.9.2 and the native BotController v0.9.2 shared module distributed with BotReplay. MatchZy integration reads practice state and creates practice bots through its bot manager. Game and plugin updates can change these interfaces. Check the actual staging versions with `meta list`, `css_plugins list` and `bc_status`. The reference Compose image falls back to CounterStrikeSharp 1.0.378 if managed updates cannot fetch a newer release.

From the project root, use a .NET 10 SDK with access to the project's package references.

```sh
dotnet build src/CsScenario/CsScenario.csproj -c Release -o ./dist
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

Scenario definitions live under `game/csgo/addons/counterstrikesharp/configs/plugins/CsScenario/scenarios/<map>/<id>.json`. Map names containing paths use a hashed directory name. Named recordings live in the sibling `recordings/<map>/<name>.csrec` tree. Recording names follow the same rules as scenario IDs. Capture attempts to save automatically at two minutes, and each map can hold up to 128 named recordings. Saving over a recording name updates the route used by drills that reference it. Back up the entire `configs/plugins/CsScenario/` directory to keep scenarios and their referenced recordings together.

In the reference Compose stack, the `cs2` service stores the game in the `cs2-data` volume. The managed entrypoint overlays the Metamod, CounterStrikeSharp, MatchZy and BotReplay packages on restart. A separate `plugins/CsScenario/` directory survives that overlay. The stack's config backup includes the `configs/` tree. Keep the matching plugin build separately so you can restore it alongside the data after replacing a volume.

MatchZy practice normally enables `buddha`. The plugin temporarily disables it during the live attempt so death can end the drill, then restores its prior value while practice is still active. The attempt ends on the trainee's death even if MatchZy subsequently respawns the trainee.

## Project and license

The [development plan](PLAN.md) covers gameplay sequencing and integration decisions. The project includes code adapted from BotReplay under the GNU Affero General Public License v3 and bindings originating in CS2-Bot-Controller. See the [license](LICENSE), [BotController vendor notice](src/CsScenario/vendor/LICENSE), [BotReplay source](https://github.com/axel0806/botreplay) and [BotController source](https://github.com/XBribo/CS2-Bot-Controller).
