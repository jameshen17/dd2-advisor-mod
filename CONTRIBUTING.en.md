# Contributing

[简体中文](CONTRIBUTING.md)

## Submit changes

Issues and pull requests are welcome in Chinese or English. Give a minimal reproduction, expected and actual results, and the tests you ran. Compare strategy changes in pairs from the same openings with the same seeds, and say whether results come from simulation or the live game. Keep game files, account details, saves and raw recordings on your computer. Follow the [Code of Conduct](CODE_OF_CONDUCT.en.md) and use [private reporting](SECURITY.en.md) for security problems.

## Where the code is

`advisor-mod/` holds the in-game panel and automatic actions, `advisor-service/` checks the fight state and produces advice, and `python/dd2trainer/` holds the move strategies. The source is not published for the combat simulator, including the fast follow-up play used in simulations, some of the scoring and the default weights inside it; everything else is open source under the MIT License. See the [simulator interface](python/simulator-interface.en.md) and [its terms](SIMULATOR-LICENSE.txt).

## Tests

No game or simulator needed. From the repository root with Python 3.11:

```powershell
py -3.11 -B tools/public/check_public.py HEAD --tests
```

Add new public files to the [public file list](tools/public/source-allowlist.json). To change win rate data, edit `docs/public/combat-results.json` and run `py -3.11 -B tools/public/render_combat_results.py` to regenerate the tables and charts.

## Build the C# plugins

You need a legally installed copy of the game, [BepInEx 5.4.23.5 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5), Roslyn, the .NET Framework tools and a .NET 6 or later runtime. Set `$game` to the game folder:

```powershell
./combat-probe/compatibility/compare.ps1 -GameDir $game
./combat-probe/build-suite.ps1 -GameDir $game -OutputDir (Join-Path $PWD 'local/build')
```

If the game version does not match, review the differences; do not remove the version guard to get past it. Do not commit or distribute game files.
