# Win rate test conditions

[简体中文](combat-results.md) · [Win rate table and chart](../../README.en.md#win-rates)

All are offline experiments compiled for advisor 0.2.0, without a rerun using the final package or the live game. “Before” and “after” are compared in pairs from the same openings with the same random seeds.

## Conditions per fight

<!-- combat-results:start -->

| Chapter | Fight | Conditions |
| --- | --- | --- |
| Denial | Boss | Jester and Flagellant parties, synthetic injured starts, Denial and extended Denial |
| Denial | Boss (independent retest) | Independent seeds, 8 parties and 9 conditions |
| Resentment | Boss | Jester and Flagellant parties, each with full-health and injured starts |
| Obsession | Boss | Jester and Flagellant parties, each with full-health and injured starts |
| Obsession | Boss (second seed batch) | Same 4 categories, independent seeds, original strategy |
| Obsession | Regular fights | Obsession regular fights, one fixed four-hero party, 15 fixed starts and 400 paired seeds per start; revised ranking adopted |
| Ambition | Boss | Jester, Flagellant and all-Wanderer parties, each with full-health and injured starts; paired |
| Cowardice | Boss (two earlier versions) | Flagellant duel and all-Wanderer sustain parties, each with full-health and injured starts; the simulation picks by strategy, while players make their own choices. Compares two earlier versions, not the current strategy; simulated wins went from 17 to 50 (240 pairs) |
| Cowardice | Boss | Two fixed builds of Highwayman, Hellion, Plague Doctor and Flagellant, each at full health and injured; the simulation picks the duelist by strategy |
| Cowardice | Boss (independent retest) | Two fixed builds of Highwayman, Hellion, Plague Doctor and Flagellant, each at full health and injured; the simulation picks the duelist by strategy |
| Guardians | Exemplar | 3 fixed parties, moderate injuries, no added equipment; offline simulation of current strategy, without covering all guardian combinations |
| Guardians | Cardinal | 3 fixed parties, moderate injuries, no added equipment; offline simulation of the current strategy, without covering all guardian combinations. Excludes the third region of the longer Resentment chapter |
| Guardians | Cardinal (extended Resentment) | 3 fixed parties, moderate injuries, no added equipment; offline simulation of the current strategy, only the third region of the longer Resentment chapter, counted separately, small sample |
| Lairs | 3 fights in a row | No trinkets, fixed supplies, stress test attempting to win 3 fights in a row; 4 regions, 5 chapter groups, 3 parties and 3 condition bands |
| Lairs | 3 fights in a row (retest) | No trinkets, fixed supplies, stress test attempting to win 3 fights in a row; 1 additional pair unresolved |
| Lairs | Obsession chapter only | No trinkets, fixed supplies, stress test attempting to win 3 fights in a row; analyzed separately |

<!-- combat-results:end -->

## Reading the numbers

For lair chains, the count is the number of attempts at the whole run of fights; some attempts fail before the third fight. The lair item numbers predate a later fix; a further 540 pairs after the fix went from 59 to 72 wins, the same direction with a small sample. Among the chains each strategy won, average survivor stress rose slightly from 4.40 to 4.42.

In Obsession regular fights, wins with everyone alive rose from 5644 to 5718. The simulation picks the Cowardice duelist by strategy, and the player picks in-game. Earlier and final comparisons used different seeds. Five other parties with a Highwayman were tested over 2600 pairs, with wins going from 316 to 352. Parties without a Highwayman won 4/300.

Two further changes, to guardian move choice and to the Obsession boss, failed acceptance, were withdrawn and are not in the release.

## The win rate on the panel

The panel estimates the chance of winning if you use this move from the current position and the simulated policy plays on. With at most 80 simulations, or incomplete battle information, it is rounded to 5 percentage points and marked “约” (about). With missing data there may be no number, which does not mean certain defeat. Approximations of special effects and enemy choices in the simulator, and your own later moves differing from the simulated policy, can make real results differ from the estimate.
