# Aggregate masking by what is counted (batch B11) — design (short)

Date: 2026-11-29. Branch `b11-aggregate-masking` (from master `b8e2e91`, B10 merged). Requirement approved by the user on 2026-11-29.
Items the requirement left open are marked "decided". Amended 2026-11-29 by the controller: the rule applies to every pack (also
without hide features), `ViewHeldOnHiddenMaps` accepted, a validator warning for a Private read before the `side()` test.

## Intent

Since #17/#67 every piece aggregate (`sum`/`countof`/`maxof`/`minof`, the `hex*` and `attached*` ones) counts as reading hidden data for
a viewer who does not hold every side as soon as the pack has owned maps or the module a Hideable/Obscurable trait
(`PieceAccess.PiecesMayHide`). A two-player game therefore shows `calculated (inputs hidden)` and `hidden — the host calculates` even
for a sum over the viewer's own counters. B11 decides per evaluation, on the data: an aggregate is hidden from a viewer only when a
counter it may count, or a value it reads, is not fully visible to that viewer.

## Principles (decided)

1. **No result becomes hidden that was visible; no leak (controller, 2026-11-29).** The rule applies to every pack, with or without
   hide features. By construction `Hidden = Today && Data`, where `Today = FormulaVariables.AggregateCallHidden(pack, fn, property,
   filter, PiecesMayHide(pack, model, held))` (unchanged): a call visible today is visible without any data pass (so packs whose
   aggregates are all visible today run no pass, `AggregateVisibility.Passes == 0`, write no new member and keep save bytes); a call
   hidden today is re-decided on the data and may become visible (in a pack without hide features: an own-side `countof`, a sum of the
   viewer's own Private values). No Rules model change: pack bytes and SHA-256 unchanged, `CurrentFormat` 4.
2. **Never a leak.** The verdict
   itself must not tell the viewer anything its view lacks, so it is computed **only from what the viewer can see** (its seen counters
   and their visible values) **plus pack/module facts** — never from whether an unseen counter exists or matches (see "Why phantoms").
3. **One verdict function, the same on the host and on a guest.** `AggregateVisibility.Hidden` gives the same answer on the full state
   for a held set and on that held set's own `PlayerView` (the FormulaMasking invariant: the boxes the host reports hidden are exactly
   the boxes the guest's dialog masks). Every caller (`AggregateFilters.HiddenInView`, `FormulaMasking.HiddenVariables`, the runner's
   `SeenBy`, hence PlayerView) goes through it; no other code reads `PiecesMayHide` for aggregates.

## The rule (decided)

For viewer held set H (B8 closure; null or `HiddenValues.SeesEverything` → nothing hidden) and one call (fn, property, filter, self):

**A. Today first.** `Today` false → visible (no pass). Otherwise `Data` decides (B-D); in a pack without hide features there are no
phantom classes (D), so only B and C apply.

**B. Kept static (hidden whatever the data)** — `FormulaVariables.AggregateCallStaticHidden(pack, fn, property, filter)`: unknown,
Holders-only or keyed property; the property, or a property the filter names, is computed from hidden data (`ComputedFromHidden`); the
filter does not parse, calls `holder()`, another aggregate, `keyed()`, or `lookup()` of a table a non-Public property overrides; any
side's unit filter may read hidden data (`FilterMayHide(pack, side.UnitFilter)`: then `side()` on a view can differ from the host's,
fail closed); no module model. (Each of these is also hidden today, so `Today && Data` stays hidden.) Also hidden: a hex/attached call whose `self` is not seen by H, has no hex/chart, or whose chart map is
owned by a side not in H.

**C. Seen counters, on the data.** The scope is every piece (whole game), the pieces in self's hex, or the pieces on self's chart (as
today). A piece is **seen** by H when it is in H's view as itself: on the full state `PieceAccess.CanSee` and not masked for H (the
test `PlayerView.Filter` uses); on a view, present and not `PlayerView.IsPlaceholder`. The filter is evaluated on each seen piece of the
scope with a tracking context: reading a property whose value `HiddenValues.PieceValueHidden(pack, def, side, H.Contains)` hides (a
non-Public property of a piece of a side not in H; `has()` counts as a read) → hidden, **matched or not** (the filter's outcome leaks the
value). A matched seen piece whose aggregated property value is hidden the same way → hidden. Counts of seen pieces are fine. `name()`,
`marker()`, `side()`, `map()`, `hex()`, `layer()`, `runs()` of a seen piece are visible facts. `and`/`or` short-circuit, so
`side() == "Northern League" and Reserve > 4` never reads an enemy's Reserve; `Reserve > 4 and side() == ...` does (documented).

**D. Unseen counters, by phantoms (never by their data).** The counters H might not see in the scope are classes, from the pack and
module only:
- *trait class*: the module has a Hideable or Obscurable trait (`ScanForHideOrMask`): one phantom per side not in H;
- *map class* (whole-game scope only; a hex or chart scope is on a map H sees): some map is owned by a side not in H: one phantom per
  side not in H, one with no side, and one per side s in H **listed in the view's `ViewHeldOnHiddenMaps`** (s has a counter on a map
  H cannot see; on the full state worked out the same way).
A phantom is evaluated with `PhantomContext`: `side()` gives its side's name ("" for none), non-piece reads (globals, turn, stage,
segment, phaseside) are read as usual, **every other piece read is unknown**. A phantom the filter rejects using only `side()` is safe;
true, an unknown read, or any error → hidden. An empty filter matches every phantom → hidden. Results are cached per (filter, side name).

Data = B or any C hit or any unsafe D phantom. Hidden = Today and Data.

**Why phantoms (decided).** Deciding on the real unseen counters ("hidden only if a hidden counter was actually counted") makes the
verdict itself a leak: `hexsum(Trucks)` would read `hidden` exactly when a masked enemy stands in the hex. Phantoms make the verdict
depend only on whether the filter *could* count an unseen counter, which the viewer can work out itself. The price: a filter must rule
out other sides by `side()` first.

**`ViewHeldOnHiddenMaps` (decided).** Counters of the viewer's own sides on a map it cannot see (a captive on the enemy's chart) are
removed from its view. Without telling the view that some exist, a guest would have to assume they may (then every whole-game own-side
sum in a pack with owned maps stays hidden for guests while hot-seat shows it, and host and guest disagree on boxes). `PlayerView.For`
sets `GameState.ViewHeldOnHiddenMaps` (held side ids with such a counter, ordinal order, null when none; `JsonIgnore` when null; only
ever on a view, so saves never carry it). It tells a player only that its own side has a counter out of its sight. Monotone: holding
more sides never hides more.

**Monotone in H (required for `SeenBy`).** `Today` is monotone (`PiecesMayHide` only falls as H grows). More held sides → more seen counters, more readable values, fewer phantom classes; the held
phantoms appear only for listed sides, and every side not held had that phantom unconditionally. So Hidden(H') ⊆ Hidden(H) for H' ⊇ H.

## Where it is decided

| Place | B11 |
|---|---|
| `PieceAggregates.Evaluate` on a view (warnings, alerts, Ledger filters, a guest's dialog) via `AggregateFilters.HiddenInView(fn, property, filter, self)` | Data verdict for `ViewSides`, cached per call key and self's hex/chart. When visible, placeholders are skipped (phantoms guarantee their real counters do not match), and filters read a held piece's unset Private value as its Default (as the host does) — only in aggregate filters on a view; a call visible today reads no non-Public value, so its result is unchanged |
| `FormulaMasking.HiddenVariables` (hot-seat, host screen, host masking a guest's intent, guest dialog) | `AggregateCallInput` added when any `AggregateReads(f)` call is hidden for (state, sides, self = run piece); `Configure` already runs on each recalc, so the verdict follows the state. Optional `AggregateVisibility.Cache` shared per batch refresh |
| PlayerView working lines (log and ledger history) | Per entry (below) |
| Piece bindings, Draw pools, Piece outputs (`PieceBindingsHidden`/`DrawBindingsHidden`/`PieceOutputInput` with `PiecesMayHide`) | Left (non-goal) |
| Validator | One new **Warning** (controller): an aggregate filter that reads a non-Public property before its `side()` test (below). The B7 choices/piece-filter warning (`FilterMayReadHidden`) keeps its static rule |

## The log: `SeenBy` per entry (decided)

A working line was computed on the state at run time; PlayerView builds views later, so it cannot re-decide. The run records it:
`FormulaTrace.AggregateSeenBy` = the sides s (pack order) for which every aggregate call of the formula is visible to
`SideFacts.Held(pack, [s])` on the run's state, computed only when a player of the game does not see everything and some aggregate
call of the formula is hidden today (`Today`) for that s (null otherwise, and when no side qualifies; a formula whose aggregates are all
visible today never writes it). It is copied as `SeenBy` onto the
run's `LedgerDelta`s and its working `AddLogLine` (FormulaRunner.Commands, PhaseController calc lines), then to `LedgerEntry.SeenBy` /
`LogEntry.SeenBy` (all `JsonIgnore` when null; `FormerSides` maps the ids). PlayerView: a formula hidden **only** by its aggregates (the `AggregateReadsHidden` term, with the viewer's `PiecesMayHide`)
shows its working to a viewer whose held set contains a side of the entry's `SeenBy` (sound by monotonicity: H ∋ s ⇒ H ⊇ Held{s});
no `SeenBy` (older saves, other formulas) → today's rule. A viewer holding several unallied sides that only together see it stays hidden
(conservative).

## What each player sees (decided)

- **Hot-seat** (full state, the current player's held set): an own-alliance aggregate shows its result box, working and errors; its log
  and ledger working show for that player and its allies, `calculated (inputs hidden)` for the other side.
- **Online host** (own screen): the same as hot-seat for the host's held set.
- **Online guest** (its snapshot): the same verdict on its view, so its dialog shows the result, Calculate fills boxes locally, and the
  host masks its intent identically (same boxes, same preview values); after Apply its log working shows. Hidden calls keep today's
  `hidden — the host calculates`, and the host decides.
- An aggregate that may count a counter the viewer cannot see, reads a Private value of a side it does not hold (also only in the
  filter), or rules other sides out after reading their values: hidden, as today.

## Validator warning (controller, decided text)

`{fn}() filter reads Private property "{p}" before its side() test, so players who do not hold every side see the result as hidden`
(prefixed as the site's other aggregate messages, e.g. `Formula "{name}": `), a **Warning**, wherever `AggregateProblems` runs, when the
pack has two or more side groups (`SideFacts.Groups >= 2`), the filter parses and calls `side()`, and in evaluation order (left to right
through `and`/`or`/`not`, comparisons and calls) a read of a non-Public Units property (`PropertyFacts.IsPublic` false; computed counts)
comes before the first `side()` call. One warning per call (the first such property). Helper: Rules
`ExprFacts.PrivateReadBeforeSide(RulesPack pack, Expr filter) : string?` (the property's name, or null). A filter without `side()` gets
no warning (it is hidden from other sides either way, as documented).

## Performance (decided)

Calls visible today: zero passes. With them: one tracked pass over the scope per (held set, call, scope) per evaluation context (the
existing `AggregateFilters` caches: compiled filters, side map, hex/map indexes), phantoms once per (filter, side). `SeenBy`: one pass
per side and call per applied run. Budgets in the plan (1200 pieces).

## Tests

Invented Riverland fixture (exact data in the constraints file): alliances `Northern Pact` (`north` Northern League `NL`, `north-boats`
Northern Boats `NB`) and `Southern Pact` (`south` Southern Compact `SC`, `south-carts` Southern Carts `SK`); maps `Riverland` (public,
hex grid), `North Chart` (owned by north), `South Chart` (owned by south); `Trucks` Public, `Reserve` Private; a masked `SC` counter
(Obscurable). Core verdict tests, view/host agreement, the no-hide variant (newly visible own-side counts and Private sums; everything
visible today still visible), perf; Rules validator warning; Render hot-seat and online (host + guest) dialog and log.

## Non-goals

Piece bindings, Draw pools and Piece outputs (still the static `PiecesMayHide` rule); keyed()/holder()/lookup() inside filters; re-deciding old log entries; reordering filters for the author.

## Anti-goals

The verdict revealing that an unseen counter is in a hex; a guest preview that differs from the host's Apply; any call visible today
becoming hidden; old saves showing more working.

## Addendum 2 (controller, 2026-11-29): phantoms read printed tables

A phantom (D) evaluates `lookup()` and `lookuprange()` of a pack table that **no** property overrides (`PropertyDef.OverridesTable`
naming it; decided: any overriding property, Public too, since an unseen counter's own override value is unknown), reading the printed
cell; the arguments are evaluated through the phantom context first, so an argument that reads the counter (`name()`, a property) stays
an unknown read. A lookup of an overridden table, an unknown table, or any lookup error stays unknown (hidden). Reason: a pack that does
not write side names in formula text tests sides through a table, `side() != "" and lookup(SideAlliance, side(), "Alliance") == 1`;
such a filter is now visible to that alliance (and hidden from the other, which it counts). Static reasons and Today are unchanged (a
lookup of a table a non-Public property overrides is still static hidden).

## Review fix (Task 1, 2026-11-29): applies-to reads, verdict memo

- **Applies-to is a read.** An unset value reads its Default, and a computed value applies, only where the property's applies-to
  matches, so reading a property reveals what its applies-to reads. Rules `PropertyFacts.AppliesToReadsHidden(pack, p)` (recursive,
  cycle-safe; an applies-to that does not parse, names an unknown variable, calls holder()/an aggregate/keyed(), looks up a table a
  non-Public property overrides, or reads a non-Public piece property, or a property whose applies-to does so: hidden; a computed
  property's expression is followed too). In C (seen counters) a read of such a property on a counter of a side not held is a hidden
  read, as is a counted computed value of one.
- **Also fixed (pre-existing, Today).** `PropertyFacts.IsPublic` ignores applies-to, so `sum(Trucks, "Trucks == 0")` with Trucks Public
  and `AppliesTo = "Reserve > 4"` was visible before B11 and leaked which counters have Reserve > 4. `FormulaVariables.FilterMayHide`
  (hence `AggregateCallHidden`, the side unit filter test and Draw pools) now counts a filter variable whose applies-to reads hidden as
  hidden, and `AggregateCallHidden` a computed counted property whose applies-to does. `IsPublic` itself is unchanged.
- **Memo.** `AggregateVisibility.Cache` keeps per held set PiecesMayHide and Today, per call the static reasons (pack and module facts,
  kept across state changes) and drops its state memos when the state's fingerprint (piece, ledger and log collections and their
  counts) changes; `AggregateFilters` answers a call visible today from a set without asking again. `Hidden(held: null)` means "no player
  viewer" (never hidden); callers with a player pass its held set.
