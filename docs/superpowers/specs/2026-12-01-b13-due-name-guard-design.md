# A name list with a property guard on the due list fast path (batch B13) — design (short)

Date: 2026-12-01. Branch `b13-due-region-guard` (from master `c346980`, B12 merged). Wishlist item 115 (related 62, 109, 113). Batch
autonomy granted by the user: open choices are marked "decided".

## Problem

B12's name-index fast path takes only a filter that is solely `name() == "text"` joined by `or`. A pack whose arrival zone is a region of
one big map (a track drawn on the main map) needs a property guard so a row lists only the genuinely waiting counters, for example
`(name() == "A" or name() == "B") and not (has(Placed) and Placed == 1) and not (has(Gone) and Gone >= 1)`. Such a filter takes the general
path: every piece on the zone map is evaluated for every row (about 400 ms per refresh with a couple of hundred rows on a large map).

## Decided: (b) the guard fast path only

A filter that is a chain of `and` conjuncts (any nesting, any parentheses) at least one of which is a name list (`name() == "text"`, either
way round, joined by `or`) is answered by **looking up the named pieces first** (the B12 name index, ordinal ignoring case, state order),
then evaluating **the whole filter** on those few pieces only (the shared compile, side map and aggregate indexes of the computation). When
several conjuncts are name lists their texts are intersected. A pure name list keeps B12's path (no evaluation).

Why it is exact: `and` is true only when every conjunct is truthy, and a name-list conjunct is a boolean that is false for any other name,
so a piece outside the named set never matches (false, or an evaluation error, which is no match); for a named piece the same filter is
evaluated with the same context as the general path. Order is the state's order, as before. Masking is unchanged: the pool is the same
(no masked placeholder on a player view), the guard reads the state given (a view's own values), and `PieceAccess.CanAct` is applied after.

The guard may use anything a filter may use (has(), property values, side(), table lookups such as a due-stage column looked up by name,
aggregates); its cost is paid only on the named pieces.

### Why not (a) a region zone

A `zoneRegion` would change what Arrive and Return mean (which pieces count, where Place puts them), need a region resolver for every map
kind and a validator and Workbench editor, and still list a counter that is eliminated or withdrawn but kept on the track. The guard
expresses the pack's real rule (not placed, not training, not withdrawn) and with the fast path costs no more than a name-only row. No
pack or save format change: old packs and saves are untouched.

## Budgets

`ScheduleDuePerfTests`: a new case of 250 reached, not-done rows, each a name list (one or two names) joined by `and` with a guard of
`has()` and property comparisons and a table lookup, over 2000 pieces on one zone map. Asserted budget (CI) 150 ms per refresh, as B12;
target locally well under 20 ms. Equivalence with the per-row reference over solo, each side, both and each side's player view, and edge
cases (guard first, two name lists intersected, a name list inside `or` with a guard: general path, a guard that errors).
