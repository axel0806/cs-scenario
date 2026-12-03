# Working on CS Scenario

This directory is the project root. Keep source, build instructions and scenario runtime code portable so the directory can be checked out separately from the server stack. Keep the optional BotReplay export compatible with its existing commands. Deployments, server commands and changes to a running instance require a request from the operator.

## Gameplay contract

- Use MatchZy's actual practice state as the gate. If MatchZy is absent or its state cannot be read, decline to start. Recheck practice during setup, recording and play.
- Keep each attempt owned by one trainee. Check the caller's permission and ownership before mutating a session. Validate the scenario's map and actors before changing the game.
- Preserve the authored origin and facing of each actor. A static boost needs distinct saved positions for base and upper bot. Distinguish objective bots from support bots throughout the death and cleanup paths.
- Arm only after staging is complete and clear deployed utility as the attempt is readied. Require a new directional input to start a single one-second countdown. Hold the trainee at the saved origin throughout the countdown, then clear any new utility and enable movement, behavior, damage and elapsed attempt time together. Evaluate success, death and timeout only in the live attempt.
- Scope cleanup to the session. Revalidate bot identity after callbacks, spawns and slot reuse. Keep unrelated players, bots and external cvar changes intact. Check cancellation while waiting for a spawn as well as after it completes.
- Use map-specific, bounded storage and validate identifiers before constructing paths. Preserve existing valid files when a save, recording or replacement fails. Treat files as input on read as well as on write.

## Verification

Keep an Astra agent auditing major decisions as work proceeds. Ask it to review proposed workflows, compatibility and rollout choices, then audit the implemented changes before calling the work complete.

Build against the project's .NET target and the CounterStrikeSharp version used by the target server. Read the actual command registration, storage model and native bindings before changing syntax, data formats or replay behavior. Keep the README examples in sync. Record compatibility assumptions when relying on MatchZy internals or BotController's ABI.

Run available build and local logic checks from the project root. For engine behavior, use the [staging checklist](STAGING.md) on an explicitly designated server. Report the exact checks completed and any remaining live verification. Preserve operator-authored scenarios and recordings across updates.

For GitHub releases, use the `game/csgo/` ZIP layout and publishing steps in the [README release conventions](README.md#release-conventions).
