# Combat simulator interface

[简体中文](simulator-interface.md)

The public repository contains action selection, scoring, search, explanations, communication and packaging code. The simulator interprets local combat data and projects changes in battle state. The source is not published for the combat simulator, including the fast follow-up play used in simulations, some of the scoring and the default weights inside it; these ship only as compiled files with the package. We reimplemented the combat rules with reference to the game’s code. Everything else is open source under the MIT License. The following contract describes how to connect an independent implementation.

## Building and checking

- In a clean public checkout, use Python 3.11 or later to run `python -B tools/public/check_public.py HEAD --tests`. No game, native extension or extra Python packages are required.
- Public tests use two fictional actions and controlled outcomes in `tests/advisor/fake_simulator.py` to check candidate mapping, comparison and rejection. Separate tests cover boss tactics and healing items. The test double stays out of the package. Missing extensions or incomplete rules prevent production advice.
- Public CI skips the simulator build. Public tests exclude native unit tests, loading real rules, full combat simulation and recorded-turn regression.
- Assembling a Windows x64 runtime requires a trusted extension and an independently verified SHA-256. Run `python packaging/runtime/build.py --simulator PATH --simulator-sha256 HASH --strategy-version X.Y.Z --output NEW_DIRECTORY`. Pass `--python-zip PATH` for a local embedded interpreter matching `packaging/runtime/inputs.json`. The runtime is one packaging input. Use `advisor-mod/package.ps1` to assemble the full plugin package.
- Generate new manifests and checksums for independent builds. Releases verify the extension path, digest and version. Keep verified directories intact.

## Extension and data

Import `dd2trainer._sim`. The platform and interface versions are defined in `packaging/runtime/strategy_contract.py`. The extension exports `PLAYER_BUILD`, `COMBAT_RULES_REVISION`, `ORDERED_ROLLOUT_ABI` and `NUM_FEATURES`. Weights are finite floating-point values in a fixed order with length `NUM_FEATURES`.

| Call | Inputs and results |
| --- | --- |
| `GameDb(directory)` | Load the player’s local rules. `validate_combat_rules()` returns None on success and raises ValueError for incomplete data. |
| `actor_info(id)`, `skill_info(id)`, `skill_profile(id)`, `token_info(id)` | Accept string identifiers and return JSON object strings, or None for missing entries. The strategy reads actor attributes and skills, targeting and range, effects and conditions, and status properties. |
| `GameDb.dot_profile(id)` | Return damage per tick and duration as a pair. Missing effect references prevent estimation. |
| `Battle.from_snapshot(db, snapshot_json, seed, start_turn, randomize_remaining_order)` | Take a database, JSON snapshot, seed and two flags. Return a battle and warnings. Warnings block recommendations. The `prepare` method in `native-combat-action/simulator_policy.py` builds the snapshot with actors, order, active actor, encounter and items. |
| `state_json()` | Return a JSON string with round, current, queue and actors. Actor fields include index, id, team, rank, hp, max_hp, stress, alive, corpse, tokens and skills. Indices refer to the actors array. Display ranks and external instance identifiers use separate mappings. |
| `legal_actions()`, `action_labels()` | Return action pairs and labels in matching order. Actions pair skill slots with target indices. Item slots start at 128 and 255 means pass. Ineligible actions are excluded from ranking. |
| `copy()`, `reseed(seed)`, `step(slot, target)` | Create an independent copy, set its seed and act on the copy. Probing leaves the source battle and game untouched. |
| `probe_states(slot, target, n, seed)` | Return n JSON strings for resulting states. `probe_eyes` returns compact results in actor order with identifiers, health, stress, ranks, damage over time and status pairs. |
| `heuristic_scores(weights, samples, seed)` | Return action and score pairs. |
| `rollouts(actions, weights, n, seed, key, threads, ordered)` | Return rows in action order. The optional key identifies a priority enemy. Rows include requested, n, invalid, timeouts, win, clean and deaths. Completed, invalid and timed-out counts must sum to the requested count. |
| `rollout_block`, `rollout_prefixes` | Take batches of actions or per-sample action prefixes, respectively. Return aggregates or individual results. Compare candidates at matching seeds and sample positions. |
| `damage_to_break`, `hit_risk`, `lethal_sequence` | Estimate required damage, risk probability or whether a damage sequence can end the battle. Inputs include health and thresholds, attack ranges and protection or ordered damage. `GameDb.lung_risk_inputs()` supplies phase and protection parameters. |

The strategy entry point `choose_prepared` in `python/dd2trainer/combat_policy.py` returns the action, sample statistics and reason. The service maps target indices to observed instance identifiers. The public double implements only the tested paths. A full implementation also needs the equipment, skill history, phase tactics and diagnostic methods used by callers.
