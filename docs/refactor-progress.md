# Refactor progress

Newest entry last. One line per commit: what, tours run, result. Undone changes with the reason.


Start: all tours (label start) match the baseline, except one enemy line in battle at a step already known as unsteady. Baseline kept.

## Block 1
- B4, B8, C12, E20: log-only work, the second route sweep and the skill learning poll no longer run without need. Tours camp-system, camp-arts, worldmap, flower: same. The colour doors of Phynal are in no tour (user test).
- D7: a grid bake (developer only) stops when sealing or entrance clearing fails. Not run in the game.
- E21: quest and mission window share one search, at most twice a second (`UiFinder.FindGameWindow`). Tour camp-system: same.
- C9: wall clearance in one byte per cell. Offline route times: Expel 3.35 to 2.84 s, Nede 2.42 to 1.99 s, routes identical, about 37 MB more memory. The review note was wrong that only two thresholds matter: the exact value feeds a penalty, so it is kept exactly.
- E19: nothing to do, the probe left with ReviewProbes. F10: nothing to do, since review batch 3 `UiFinder` finds closed windows too.
