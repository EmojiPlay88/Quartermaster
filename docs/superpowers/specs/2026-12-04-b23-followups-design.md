# B23: follow-ups after the wishlist (perf, reveal names, sealed question cap)

Date: 2026-12-04. Branch `b23-followups` from master `d5c6ecb` (B22 merged). Three items left open by the B22 final review and the
downstream pack's budget check.

## 1. Aggregate visibility pass: one side per counter (perf)

**Problem.** A downstream pack's recalc budget check found the hidden-input recalc of an aggregate formula about 3x over its budget
(the worst formula: 378 ms against 131). Timing the parts showed every `AggregateVisibility` data pass over about 1200 counters cost about
60 ms, even with a filter of `1 == 2`. The cost was per counter: the side of a counter (every side's unit filter run in turn) was worked
out about five times per counter and pass: `PieceAccess.CanSee`, `Viewer.Seen`, the pass itself, and each `side()` in the filter. Nothing
cached it. A pack with many sides (one per role) pays this many times over.

**Change.**
- `PieceAccess.SideOf` remembers each counter's side for the life of the object. That is the same lifetime its visibility answers
  already have (one instance per state version; `ModuleSession` drops its instance on every game change).
- `AggregateVisibility.Cache` keeps one side memo per counter (`Sides`, `SideOf`). `Refresh` drops it with the other state memos. Its
  viewers' `PieceAccess` and every pass and filter context use it.
- `FormulaMasking.HiddenVariables` with no cache given shares one cache across the formula's aggregate calls, so a repeated filter reuses
  its pass. The app's own path already passed the state's shared cache.
- Test counter `Ownership.SideEvaluations`; test `Pass_works_out_each_side_once` (RED: 30 evaluations for 8 counters).

**Result** (the downstream pack's budget test, engine built in Debug as the pack builds it): recalc 378 -> 111 ms (budget 131),
sum-limit formulas 64 -> 19 ms (budget 40), SeenBy 184 -> 34 ms.

## 2. Every Reveal names a masked counter "Unknown piece"

B22 review I3 made the stated reveal name a masked (or hidden) counter `Unknown piece`, so its line reaches the sides it is masked from.
The random-window and exact (margin 0) Reveal still used the real name, so `PlayerView` dropped the line for those sides. Now every
Reveal on a masked counter uses `PieceChoices.UnknownName`; the owner reads the same line. Two B7 tests that pinned the owner's real
name are updated (`Reveal_piece_target_uses_shown_name`, `Reveal_line_of_a_masked_counter_names_it_as_the_others_see_it`).

## 3. One open sealed question per asker and formula (B22 review M2)

A sealed question keeps the asked sides' runs open, and a guest's Next Phase waits while another side's run is open. A guest could ask
the same formula on every counter and hold another side back. Now:
- `PendingRun.AskedBy` (sorted asker's sides; omitted when null, so old saves and other runs are unchanged) is set on a sealed
  question's runs when the asker has sides (a player view, or a guest through `SealedAskIntent`).
- `PhaseController.AskSealed` refuses with `Your question with that formula is still waiting for answers.`
  (`SealedAskLimitText`) while an open sealed question of that formula has an asker side in common with the actor. Once answered (released
  or discarded), the asker may ask again. No asker sides (solo) means no cap.
- `PlayerView` keeps `AskedBy` only for a viewer holding one of its sides. On a masked counter the asker tells whose counter it is.

## Not in this batch

- The downstream pack builds the engine projects in Debug (they are not in its `.slnx`, so `dotnet test -c Release` builds them in their
  default configuration). Its timing budgets are Debug figures. This is a pack-side matter, noted for the pack.
