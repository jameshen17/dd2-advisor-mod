# DD2 Advisor

[简体中文](README.md) · Chinese preview 0.2.0

A local combat advisor for Darkest Dungeon II: it tells you which move to use, on whom and why, and can play the move for you.

[**Download the ZIP**][releases] · [Install in three steps](#install-in-three-steps) · [User guide](docs/public/guide.en.md) · [FAQ](docs/public/guide.en.md#faq)

[releases]: https://github.com/jameshen17/dd2-advisor-mod/releases

![Automatic actions from the recommendation to the hit](docs/public/screenshots/combat.gif)

## Screenshots

| ![The panel suggests 夺目表演, with a gold skill border and an arrow over the target](docs/public/screenshots/03-skill-target.jpg) | ![Recent actions and reasons listed beside the panel](docs/public/screenshots/02-details-history.jpg) |
| :---: | :---: |
| Advice marked right on the skill and target | Look back at recent moves and reasons |
| ![The victory screen still lists recent actions at the top left](docs/public/screenshots/07-post-battle.jpg) | ![Settings for shortcuts, automatic actions and recording](docs/public/screenshots/06-settings.jpg) |
| The action list stays after the fight | Shortcuts, automatic actions and item use on one page |

Game visuals © Red Hook Studios, shown for illustration only and excluded from the MIT License. Captured live on the development PC with advisor 0.2.0 code plus an internal test interface.

## Win rates

These are **offline simulations** of a few **fixed parties**, **not the win rate you will get when playing**. A different lineup, gear or injuries can change the result.

![Chart of simulated win rates before and after changes, with values in the table below](docs/public/winrate-en.svg)

<!-- combat-results:start -->

| Chapter | Fight | Before: win rate (wins) | After: win rate (wins) | Fights |
| --- | --- | --- | --- | --- |
| Denial | Boss | 98% (195) | 100% (200) | 200 pairs |
| Denial | Boss (independent retest) | 70% (154) | 80% (177) | 221 pairs |
| Resentment | Boss | — | 83% (133) | 160 fights |
| Obsession | Boss | — | 58% (93) | 160 fights |
| Obsession | Boss (second seed batch) | — | 56% (134) | 240 fights |
| Obsession | Regular fights | 99.8% (5989) | 99.9% (5995) | 6000 pairs |
| Ambition | Boss | 33% (198) | 47% (282) | 600 pairs |
| Cowardice | Boss | 19% (498) | 22% (583) | 2600 pairs |
| Cowardice | Boss (independent retest) | 20% (314) | 24% (379) | 1600 pairs |
| Guardians | Exemplar | — | 1% (1) | 120 fights |
| Guardians | Cardinal | — | 97% (116) | 120 fights |
| Guardians | Cardinal (extended Resentment) | — | 70% (21) | 30 fights |
| Lairs | 3 fights in a row | 11% (410) | 14% (486) | 3600 pairs |
| Lairs | 3 fights in a row (retest) | 11% (122) | 14% (150) | 1079 pairs |
| Lairs | Obsession chapter only | 16% (558) | 15% (553) | 3600 pairs |

<!-- combat-results:end -->

We’ll keep improving the strategy and update the win-rate data with new releases. [Test conditions for every row](docs/public/combat-results.en.md)

## How it works

![Flow chart from reading combat through simulation, search and comparison to markers or automatic actions](docs/public/flow-en.svg)

1. **Read the fight**: on your turn, it reads both sides’ positions, health, stress and effects, plus the skills, items and targets available for this move.
2. **Simulate**: it tries each candidate move on a copy of the fight. The simulator uses its own random numbers, so the real fight does not advance.
3. **Play ahead** In regular and guardian fights, the advisor usually simulates to the end several times and favors moves with better odds, sometimes weighing the party’s condition when the odds are close.
4. **Adapt to the fight** Lairs and most chapter bosses use tactics tailored to their mechanics. Regular fights usually recommend skills or passing, while other fights may also recommend items.
5. **Hand it to you**: it marks the skill and target, or performs the move if you turned automatic actions on. It checks again before acting, and stale advice is not performed.

**Why no neural network or online AI?** The rules of turn-based combat are explicit and can be simulated directly, with no need for a large set of game records to train a model. Computing locally adds no network delay or fees, and your data stays on your computer. Results can also be explained and compared again with the same random seeds. The follow-up policy in simulations is hand-written, with a small set of tuned weights.

## Install in three steps

**Risks first**: this project has not received written permission from the studio, the game EULA may not allow it, and game access may be restricted. The loader and plugins load even with automatic actions off, and you use them at your own risk. Before installing, read [the game EULA](https://store.steampowered.com/eula/1940340_eula_0) and [Terms and risks](docs/public/disclaimer.en.md).

1. Exit the game. In Steam open Properties → Installed Files → Browse; the folder with `Darkest Dungeon II.exe` is the game folder. Extract the Windows x64 build of the [official BepInEx 5.4.23.5](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5) there. Skip this if you already have a matching version.
2. Download the full advisor ZIP (not the source archive) from [Releases][releases], [verify its SHA-256](advisor-mod/README.en.md#verify-the-download) and extract it into the same folder.
3. Start the game through Steam. Before combat, press F11 at the main menu and check automatic actions in every fight, item use and shortcuts.

[Update, roll back and remove](advisor-mod/README.en.md)

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| F4 | Toggle skill and target markers |
| F7 | Toggle details, including up to 6 recent confirmed automatic actions |
| F8 | Toggle the panel |
| F10 | With advice ready, press alone to start automatic actions; press while running to stop immediately |
| F11 | Settings. Pause the game first if you are in combat |

Shortcuts can be changed in settings.

## Before you use it

- Windows x64 Steam version only. If a game update changes files so they no longer match the verified version, advice and automatic actions are disabled. The build verified on the development PC is 24911282.
- The advisor UI is Simplified Chinese only, and skill names stay in Chinese with an English game. Mac, Linux and Steam Deck are unsupported.
- The advisor covers combat only. You decide routes, shops and expeditions.
- **Automatic actions really consume items, and the results are written to your save.**
- **A stop lasts only for the current game session.** If you restart and reload a fight while automatic actions every fight is on, it acts again. Turn that option off in F11 settings to prevent this.
- The advisor runs only on your computer and uploads no recordings. [Recordings and privacy](docs/public/privacy.en.md)

## In-game verification

| Item | Result |
| --- | --- |
| Release build startup, F10 start and stop, mouse stop, manual takeover | Passed (tested with simulated keyboard and mouse input, not physical presses by a person) |
| Automatic item use | Passed: used 4 times in guardian fights, with matching counts, targets and effects |
| Guardian fight | Passed: the Foetor guardian was won automatically in 29 moves |
| Lair bosses: Librarian and Dreaming General | Recognition, advice and automatic actions worked, including after the Librarian changed form; these fights were lost |
| Second chapter boss | Loaded three older saves from rounds 1, 4 and 10 and won all three fights in 66 automatic moves, with 0 rejected actions |

These checks cover functionality only and say nothing about win rates.

## License and thanks

This unofficial single-player tool is unaffiliated with Red Hook Studios. It is free, non-commercial and meant mainly for learning and technical exchange. The advisor does not change game values or random numbers or read the game’s random generator state.

The source is not published for the combat simulator, including the fast follow-up play used in simulations, some of the scoring and the default weights inside it; these ship only as compiled files with the package. We reimplemented the combat rules with reference to the game’s code. Everything else is open source under the MIT License. [Simulator terms](SIMULATOR-LICENSE.txt)

Generative AI (OpenAI GPT/Codex, Anthropic Claude and Google Gemini) assisted with code, interface text, documentation and diagrams during development; the maintainer sets the direction and makes the trade-offs. Using the advisor does not require an online AI.

Thanks to YuuLuo’s SpireAdvisor for the design reference.

[License](LICENSE.en.md) · [Third-party notices](THIRD_PARTY_NOTICES.en.md) · [Contributing](CONTRIBUTING.en.md) · [Security](SECURITY.en.md)
