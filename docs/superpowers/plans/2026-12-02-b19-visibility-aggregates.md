# B19 plan: visibility and aggregates

One commit per item. Tests first, RED then GREEN; invented data only. Spec: `docs/superpowers/specs/2026-12-02-b19-visibility-aggregates-design.md`.

1. **91** Rules: `PropertyDef.PlaceSideId`, `Normalise`, `SideFacts.MapReferences`, validator (3 messages), round trip (old pack bytes
   unchanged). Core: `HiddenValues.PlaceHidden` used by the place step; `PlayerView` private-place set per viewer; runner preview
   check. Core `B19PlaceOwnerTests`: owner, ally and other side views of Keyed values, history, log working; keyed() on a view;
   `HiddenFor`/`HiddenForEdit`; Public owned place public; unknown owner hidden; old pack unchanged. Render: `FormulaMasking` keyed
   reads and place outputs per viewer; `IntentExecutor` guest edit refused for another side's place, allowed for own;
   `MapStatusText`/`KeyedTable.Places` on the owner's view vs another view; `PropertyEdit.WithPlaceSide`. Desktop: `Place side` column.
   Wiki.
2. **104** Core: `RollDice.Skipped`, `SkippedRoll`, `FormulaTrace.SkippedRolls`, runner records, `Commands` interleaves, reducer and
   `LogBuilder.Dice`; `PlayerView` redacted entries lose Count. Core `B19SkippedDiceTests`: the other side's views of a run with the die
   rolled and skipped are equal (log lines and dice entries, ignoring time stamps); the owner sees `not rolled`; formula without
   PrivateRolls logs nothing; save round trip; old command JSON unchanged. App FormulaDialog dice count check. Wiki.
3. **88** Core: shared pass per (held, filter, scope); `Shared` cache; runner `SeenBy` and `FormulaMasking.HiddenFor` use it. Core
   `B19AggregatePassTests`: equivalence (all viewers x filters x properties, hex/whole scopes, `SeenBy`), pass counts, perf (1300
   counters, six sums), shared cache invalidated by a command. Wiki note (performance).
4. Self-review of the whole diff (leaks for guest and hot-seat, old packs and saves, silent wrong values, perf); report
   `.superpowers/b19-report.md`.
