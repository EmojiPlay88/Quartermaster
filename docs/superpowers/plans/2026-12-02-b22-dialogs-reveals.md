# B22 plan: dialogs, victory and reveals

Spec: `docs/superpowers/specs/2026-12-02-b22-dialogs-reveals-design.md`. TDD per item (RED then GREEN), `-c Release`, headless only,
one commit per item. Invented test data only.

## Task 1 — 107 holder() in victory conditions
- Rules tests (`B22VictoryHolderTests`): a victory condition with `holder(Dump, Stock) >= 3` has no error; an unknown holder / a Pieces
  property is reported; a phase condition with holder() is still refused.
- Core tests: `GameEnd.Check` true/false from a holder value (stored, Default, computed); a failure counts as not met.
- Code: `RulesValidator.CheckConditionExpr` flag `allowHolder`; `GameEnd` victory context (`PhaseContext` + `HolderValue`).
- Docs: wiki victory conditions section.

## Task 2 — 106 chooser view once
- Core tests (`B22ChooserViewTests`): `ChooserViews.Needed` cases; with a public filter no view is built (`PieceChoices.ViewBuilds`);
  `RunRequest.ChooserState` is used; equivalence (lists and verdicts) for public, private and missing-value filters.
- Render tests: dialog Calculate + Evaluate build at most one view (80 choices, hot-seat holder); `BatchModel.ChoicesFor` one view for
  all rows.
- Code: `ChooserViews`, `InputChoices.Filter(keepMissing)`, runner `ChooserView`, `RunRequest.ChooserState`, dialog, BatchModel.

## Task 3 — 105 wording
- Core: three-valued "Only when" (`RunScope.Condition` for bindings); working writes `{Var} (not used)`.
- Render: cheat sheet `not used`; dialog status `{Var}: {reason}`; menu batch All rows column hidden; refusal reason + repeated row.

## Task 4 — 112 stated reveal
- Rules: fields, IO omitted when null (SHA unchanged), validator messages. Core: runner check, line, owner rule, PickSides rule.
- Render: guest intent refused privately; Workbench FormulaEdit helpers; Desktop Formulas outputs grid columns.

## Task 5 — 108 sealed questions
- Rules: fields, IO, validator. Render: `PhaseController.AskSealed`, release on the counter, intent, ports, menu entry, hand-over;
  Desktop menu + Workbench check.

## Task 6 — self-review, docs, report
- Diff vs master: hidden info, old packs/saves bytes, determinism, silent wrong values, perf. Wiki pages. Report.
