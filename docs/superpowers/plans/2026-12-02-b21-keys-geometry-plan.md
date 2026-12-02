# B21 keys, geometry and run counts — plan

Spec: `docs/superpowers/specs/2026-12-02-b21-keys-geometry-design.md`. One commit per item, TDD (RED then GREEN), `-c Release`, headless.
Before each commit: every touched test project in full, one at a time; build Core, Render, Desktop, App with 0 errors.

## Task 1 — #92 distance across aligned zones (Vassal, Core)
1. RED: Vassal tests on an invented zoned board (no background grid): two hex zones aligned (distance across the seam equals the count on
   one continuous grid), a zone shifted by half a hex and a zone with another hex size (misaligned), square zones aligned; same-zone
   unchanged. Core test: `distance()` across zones and the misaligned error text.
2. GREEN: `BoardCells.Cells(grid, a, b, out misaligned)`, `ZonedGrid` zone grids for two points, alignment test; `KeyedValues.Distance`
   error text.
3. Wiki: Formula-Reference `distance` section and error table.

## Task 2 — #85 attachment relation (Rules, Core, Render)
1. RED: Rules parser arity and validator tails; Core: sum/count/max/min over a relation across maps, unset relation not attached,
   non-whole key error, filter first; B11 verdicts: own-side Public relation visible, Private relation of another side hidden, unseen self
   hidden, Private key of another side hidden, phantom ruled out by side() first; host/view agreement; FormulaMasking on a relation call.
2. GREEN: `ExprFacts.Relation`, `AggregateReads` 4-tuple, `IEvalContext.AggregateBy`, `PieceAggregates.Evaluate(relation)`,
   `AggregateFilters.HiddenInView(relation)`, `AggregateVisibility.Hidden(relation)`, static overloads, masking/SeenBy.
3. Wiki: Formula-Reference, Making-a-Rules-Pack recipe.

## Task 3 — #89 two-part keys (Rules, Core, Render, Desktop)
1. RED: KeyedFacts parse/display; validator; `keyed2()` read; output Key2 write/preview; normalise; `DropPastTurns.Parts` pruning (and an
   old one-part command's JSON unchanged); KeyedTable pair rows; edits through LocalActions and the host intent; PlayerView hides a
   Private pair value of another side; pack JSON round trip (Key2 omitted when null).
2. GREEN: as the spec.
3. Workbench: Keyed by combo items, `Key 2` column; wiki.

## Task 4 — #96 runs() periods and per target (Rules, Core, Render, Desktop)
1. RED: Rules period/arity/validator; Core: "phase" (two phases of one stage, a phase after a block), "stages:N" across turns, pack
   without a fixed block errors, keyed counts across counters, undo/replay determinism, old stamps without a phase id, PlayerView clears
   members, keyed runs() hidden in a view; Render: FormulaMasking adds `runs()` for a keyed call.
2. GREEN: stamps, `RunIndex` periods and keyed index, `FormulaDef.RunKey` evaluated in the runner, `IEvalContext.RunsBy`.
3. Workbench `Run key` column; wiki.

## Task 5 — self-review
Whole diff vs master for hidden-info leaks, old packs/saves, determinism, silent wrong values, perf for packs not using the features. Write
`.superpowers/b21-report.md`. Delete own test/App bin+obj.
