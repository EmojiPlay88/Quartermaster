# Keys, geometry and run counts (batch B21) — design (short)

Date: 2026-12-02. Branch `b21-keys-geometry` (from master `1b1efdf`). Engine wishlist #85, #89, #92, #96. The controller set the
defaults; they are marked "decided". Builds on B6 keyed values and geometry, the computed/attached design (2026-11-24), B11 aggregate
masking, B15 #102 (`runs()` in a guest's guard) and B19 #88 (one shared aggregate pass).

Every new pack field is optional and omitted from JSON when null; blank text becomes null on load (`RulesPackIo.Normalise`). Old packs
keep their bytes and SHA-256, `CurrentFormat` stays 4. Every new command, log or state member is omitted when null, so old saves load
and keep their bytes. Invented test data only (Riverland names as in earlier batches).

## #85 Units attached to a counter, wherever they are stored (decided)

- **Shape.** `attachedsum(Prop, "filter", "Relation = Key")`, `attachedmax(...)`, `attachedmin(...)` and `attachedcount("filter",
  "Relation = Key")`: the last text argument names an attachment relation. Arity becomes (1, 3) and (0, 2). Without it the functions are
  unchanged (the organisation chart).
- **Meaning** (decided): ledger values are numbers, so a relation is two Units properties: `Relation` on the attached counter (for example
  `Attached to`) holds a number that names its parent, and `Key` on the parent (for example `HQ number`) holds the same number. The call
  totals every counter of the game, on any map or off-map, whose filter holds, that **has a stored value** of `Relation` (`has()`; an unset
  value never attaches) and whose value equals the evaluated counter's `Key` (its ledger value, else its Default; computed allowed). The
  key must be a whole number (`{piece}'s {Key} must be a whole number to name its attached counters`). The evaluated counter counts only if
  its own `Relation` names its own key (a pack should not do that). Where the counter is stored plays no part.
- **One rule, by rewriting** (decided): a relation call is the whole-game call `sum`/`countof`/`maxof`/`minof` with the filter
  `(filter) and has(Relation) and Relation == k` (k = the key, invariant integer text); the user's filter comes first, so a `side()` test in
  it rules phantoms out before the relation is read (B11 rule: write the side test first). Evaluation, the B11/B19 verdict (shared pass,
  phantoms, seen counters) and the static rules all run on that rewritten call; the error texts keep the user's function and filter.
- **Hidden information.** On top of the rewritten call's verdict: the evaluated counter must be seen by the viewer, and its `Key` value
  visible to it (`HiddenValues.PieceValueHidden`, and the applies-to rule of B11 for a counter of a side not held); else hidden. Static
  (`FormulaVariables.AggregateCallHidden` / `AggregateCallStaticHidden` with a relation): a relation that does not parse or names an
  unknown, Holders-only, keyed property, a `Key` that is not Public, computed from hidden data or has an applies-to that reads hidden data,
  is hidden; otherwise the rewritten call's static rule (so a Private `Relation` hides the call from players not holding every side, as any
  filter read of a Private property).
- **Plumbing.** `ExprFacts.AggregateReads` / `FormulaVariables.AggregateReads` tuples gain a fourth element `Relation` (null for the old
  forms); every consumer passes it on: `AggregateVisibility.Hidden(..., relation)`, `SeenBy`, `FormulaMasking`, `AggregateReadsHidden`.
  `IEvalContext.AggregateBy(fn, property, filter, relation)` (default: `{fn}() is not available here`); the formula runner and the filter
  context implement it, the game context errors, the B11 tracking context passes it on, the phantom is unknown. New Rules helper
  `ExprFacts.Relation(string text) : (string Relation, string Key)?` (`a = b`, `a == b`, names trimmed).
- **Validator** (tails on the aggregate's prefix): `{fn}() relation must read "Relation = Key"`; `{fn}() relation names unknown property
  "{p}"`; `{fn}() relation needs piece properties, not "{p}"`; `{fn}() relation cannot use keyed property "{p}"`; `{fn}() relation
  "{p}" is computed; a counter is attached by a stored value`.
- **Docs.** Formula-Reference (attached functions), Making-a-Rules-Pack recipe "Units attached to a headquarters" (`Attached to`,
  `HQ number`, `Ferry company`), the error table.

## #89 Keyed properties with a key of two parts (decided)

- **Pack.** `PropertyDef.KeyedBy` may hold two forms joined by a comma: `"turn, table:t-hulls"`, `"table:t-yards, turn"`,
  `"table:t-yards, table:t-hulls"` (decided: parts are `turn` or `table:<id>`; at most one `turn`; `hex` cannot be a part, so places stay
  one-part). `FormulaOutput.Key2 : string?` (`WhenWritingNull`, blank → null): the second key of a Write to such a property.
- **Rules facts.** `KeyKind.Pair` (appended); `KeyedFacts.Parse` gives `(Pair, null)` for a valid pair, so `IsKeyed` is true and every
  B6 rule for keyed properties (no bare read, no aggregate, no sheet field, Ledger columns) holds unchanged; `KeyedFacts.Parts(keyedBy)`
  gives the one or two `(Kind, TableId)` parts (empty when not keyed); `IsPair`; `Display` (`Turn, Table: Hulls`) and `FromDisplay`.
- **Storage** (decided): the stored value key is the two normalised parts joined by U+001F (`KeyedValues.PairSeparator`), so
  `GameState.Keyed`, `LedgerDelta.ValueKey`, history, undo, `PlayerView` and the edit intent carry it unchanged. A part may not contain
  U+001F. `KeyedValues.ShowKey(key)` shows it as `k1, k2` (log working `{Prop}[k1, k2]`, Ledger key column).
- **Read.** `keyed2(Prop, k1, k2)` / `keyed2(Prop, k1, k2, Holder)` (decided: a separate name, because `keyed()`'s third argument already
  names a holder and the parser cannot tell a key variable from a holder name). Arity (3, 4); `Parser.Variables` skips arguments 0 and 3;
  `ExprFacts.KeyedReads` reports it as a keyed read (property, holder), so the B6/B19 masking, `IsGameLevel` and the filter rules treat
  it as `keyed()`. `IEvalContext.Keyed2(property, k1, k2, holder)` (default not available); every context that implements `Keyed` implements
  it through one `KeyedValues.Read`. `keyed()` of a pair: `keyed(): {P} has a key of two parts; read it with keyed2()`; `keyed2()` of a
  one-part property: `keyed2(): {P} does not have a key of two parts`.
- **Normalisation.** `KeyedValues.NormaliseKeys(pack, model, def, k1, k2)` normalises each part by its kind (B6 rules), errors prefixed
  `first key: ` / `second key: `; `KeyedValues.NormaliseStored(pack, model, def, valueKey)` (local and host edits) splits a stored key and
  normalises each part (one-part properties: as before).
- **Turn pruning.** `DropCommand` includes a pair with a turn part; `DropPastTurns.Parts : IReadOnlyList<int>?` (body init,
  `WhenWritingNull`, aligned with `PropertyIds`: 0 one-part, 1 or 2 the turn part) — null for commands without a pair, so old saves keep
  their bytes and replay as before; the reducer drops a pair key whose turn part is below the turn.
- **Runner.** A Write to a pair property evaluates `Key` and `Key2`; a pair property without `Key2`, or `Key2` on a one-part property, fails
  the run with the validator's text.
- **Ledger.** The keyed panel (`KeyedTable.For`) lists, for a pair, every combination of the parts' candidates (table: its row keys;
  turn: stored turn parts and the current turn) when there are at most 400, plus every stored key; Key column `k1, k2`; edits as before.
- **Validator.** `Property "{p}" is keyed by "{kb}"; use table:<id>, turn or hex, or two of table:<id> and turn joined by a comma`;
  `... keyed by turn twice`; table parts checked as one-part tables; outputs: `output {n} writes property "{p}", whose key has two parts,
  but has no second key`; `output {n} has a second key but writes property "{p}", whose key has one part`; `output {n} has a second key
  but does not write a value`; constant key problems per part (`output {n} key ...`, `output {n} second key ...`); `keyed2()` tails as
  `keyed()`'s plus `keyed2() reads "{p}", whose key does not have two parts` and `keyed() reads "{p}", whose key has two parts; use keyed2()`.
- **Workbench.** Properties `Keyed by` combo gains `Turn, Table: {name}` and `Table: {name}, Turn` per table (other pairs typed or set in
  JSON); Outputs grid column `Key 2` after `Key` (`FormulaEdit.WithKey2`; `WithOutputAction` clears it for a non-Write).

## #92 distance() across the zones of one board (decided)

- `BoardCells.Cells(grid, a, b, out bool misaligned)` (new overload; the old one delegates): on a zoned grid, two points in different zones
  that `GridFor` gives no grid for (no background grid, the case that failed) are measured on the first point's zone grid when the two
  zones' grids **line up**: both hex (same hex width and height within 0.01 px, same orientation) or both square (same cell size), and the
  second grid's origin is a cell centre of the first (within 1 px), which is what "offset from zone positions" means on one board (zones
  share the board's coordinates). Then the second point's cell is the same cell in both grids, and the cube (hex) or king-move (square)
  distance over the first grid is exact. Not lined up: `misaligned`, null.
- `distance()` errors with `distance(): the grids of "{a}" and "{b}" do not line up`. Same zone, or a background grid: unchanged.
  The Render range tool (`HexDistance`) gets the same measure.
- Tests: invented boards (two hex zones side by side, aligned; one shifted by half a hex; one with another hex size).

## #96 runs() periods and per target (decided)

- **Periods.** `"stage"`, `"turn"`, `"game"` unchanged. New:
  - `"phase"`: the same turn, stage, phase (by id) and segment (`PhasePosition.Inner`) as now. A phase outside every block no longer
    shares stage 1's count here (each phase is its own period).
  - `"stages:N"` (N a whole number 1-1000): the current stage and the N−1 stages before it, across turns. Stages are counted in play
    order as `(turn − 1) × C + slot`, where C is the fixed repeat count of the pack's one outer block; slot is the repeat inside the
    block, 1 for a phase before it and C for a phase after it (so a phase outside the block no longer counts as stage 1 when it follows
    the block). A pack without exactly one outer block with a fixed count errors: `runs(): "stages:N" needs one block of phases with a
    fixed number of repeats` (validator: the same text as an error).
  - `"month"`: not built (decided): the engine has no named calendar. Documented as a non-goal.
- **Per target.** `runs("formula-id", period, key)` (arity 1-3) counts the applied runs of that formula by **any** counter (or none)
  in the period whose **run key** equals `key` (trimmed text, numbers as invariant text, ordinal ignore-case). The run key is a new formula
  field `FormulaDef.RunKey : string?` (an expression, `WhenWritingNull`), evaluated with the run's context when the run is applied (for
  example `hex()` or a picked target's hex) and stamped `LogEntry.RunKey`. A formula without a run key: `runs() counts formula "{id}" per
  key, but it has no run key` (validator and runtime).
- **Stamps.** The one stamped line per applied run (`LogBuilder.Stamp`) also records `LogEntry.RunPhase` (phase id), `LogEntry.Segment`
  (Inner when not 0) and `LogEntry.RunKey`, carried by `LedgerDelta.RunKey` / `AddLogLine.RunKey` (all `WhenWritingNull`). A stamp written
  before B21 has no phase id: "phase" matches it by its logged phase name and ignores the segment; "stages:N" places it by that name, else
  by its stage.
- **Determinism.** Counts are a pure function of the log's stamps, the position and the pack; the `RunIndex` cache keeps its rebuild on
  shrink/replace. Undo and replay rebuild the stamps from the commands.
- **Hidden information.** `PlayerView` clears the new stamp members on a redacted line and `RunKey` on every line of a view. A keyed
  `runs()` counts other counters' runs, so in a player view it is `runs() cannot be counted in this view` (`HiddenData`) always, the B11
  tracking context treats it as a hidden read, a phantom as unknown, and `FormulaMasking` adds `runs()` (`RunsCallInput`) for a formula
  with a keyed `runs()` call (B15 #102), so a guest's guard on it is the host's. Unkeyed periods keep B15 #102's rule.
- **Validator.** Period tail `runs() period must be "stage", "turn", "game", "phase" or "stages:N"`; the stages block check; the run key
  check; `Formula "{f}": run key does not parse: ...` (and the run key's own reference checks, as an output expression's).
- **Workbench.** Formulas grid column `Run key` (text, after the existing formula columns' last expression column), tooltip; Render
  `FormulaEdit.WithRunKey`.

## Non-goals

Relations by name or by label; a relation through holders; keys of three or more parts; a pair with a hex part; distance across boards or
maps, or zones whose grids do not line up (the error says so; a pack-declared join is not built); "month" (no calendar); usage caps
declared on a formula; a guest counting keyed runs.

## Anti-goals

Old packs or saves changing bytes; a guest learning from a relation call, a keyed runs() or a pair key anything its view lacks; a pair
property read or written as a one-part one; a silently wrong distance between grids that do not line up.
