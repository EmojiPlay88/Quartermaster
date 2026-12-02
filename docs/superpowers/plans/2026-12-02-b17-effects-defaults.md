# B17 plan: effects and defaults

One commit per item. Tests first, RED then GREEN; invented data only.

1. **81** Vassal: `LayerDef.Description` read from the type; `LayerRefs.Find` (name, description, `#N`) and `LayerRefs.Label`. Tests in
   `tests/Quartermaster.Vassal.Tests` (description parsed; three forms; name wins). Core `B17LayerRefTests`: SetLayer and `layer()` on a
   layer with a blank name by description and `#N`; working names it. Rules validator: module warnings for unknown layers, `#0` error.
   `PieceInfo.FindLayer` delegates. Workbench hint; wiki.
2. **82** `FormulaOutput.When`, `result()` (Parser, Evaluator, IEvalContext); runner: skip before the effect's value, skipped parts in
   the working, Place skip skips Placed outputs; Commands keep the parts in the acting side's working. Core `B17EffectWhenTests` (each
   action applied/skipped, value not evaluated when skipped, result() reads, all-skipped run, draw per counter); Rules validator (Write
   refused, result() elsewhere refused, unbound variable) + round trip; FormulaVariables sources (masking) test; Desktop When column;
   wiki (Outputs, result()).
3. **94** Core `B17HeldDefaultsTests`: view of a held piece reads the Default in a computed property; another side's piece still
   missing; placeholder missing. `PropertyValues.Computed` uses held defaults. Wiki.
4. **95** `FormulaDef.OnCounterMenu`; Core `FormulasFor` test (offered without bindings; applies-to filters; old formulas unchanged);
   run from the menu reads hex(); Render IntentExecutor accepts it; validator (no warning without bindings; warning without
   applies-to); round trip; Desktop check box; wiki.
5. **97** `PropertyDef.DefaultWhen`; Core seeding tests (not seeded while false; seeded when true, DefaultExpr and Default-only; on load
   only where it holds); `GameSession.ActionClosing` hook tests (seed joins the action, undo removes it, no hook during redo);
   `LedgerSeeder.BuildWhenSeeds` cheap null for packs without it; Render ModuleSession wiring (guest, replay guarded) test; validator
   + round trip; Desktop column; wiki.
6. Self-review of the whole diff (leaks, old packs byte-identical, replay, silent values, perf); report.
