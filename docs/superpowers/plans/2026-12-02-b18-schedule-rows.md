# Schedule rows (B18) Implementation Plan

**Goal:** wishlist 109, 110, 111. **Spec:** `docs/superpowers/specs/2026-12-02-b18-schedule-rows-design.md`

Constraints: public repo (generic fixtures only), `-c Release`, headless, focused tests while iterating, each touched test project in full
before a commit, Core/Render/Desktop/App build with 0 errors, commits end with the Co-Authored-By line. Disk is tight: build only what is
needed.

### Task 1 (109): Dismiss and Dismiss overdue

- [ ] Tests first: Core `MarkScheduledRows` (apply, idempotent, JSON); Render `ScheduleDismissTests` (solo row without counter, row with
      counters, refusals, undo, log text, overdue bulk, online `DismissIntent`), `DueModel` `Overdue`.
- [ ] Core command; `PhaseController.DismissSchedule` / `DismissOverdue`; `IActionPort` defaults, Local/Remote/Switch; intent + executor;
      `DueEntry.Overdue`; Desktop panel buttons and `MainWindow` wiring; wiki.
- [ ] Run Core, Render, Desktop tests; build; commit.

### Task 2 (110): Leave check

- [ ] Tests first: Rules round trip/omission/normalise/validator; Render check behaviour.
- [ ] `ScheduleRow.CheckFormulaId`, `RulesPackIo` normalisation, validator, `ActOnSchedule` check; Workbench column; wiki.
- [ ] Run Rules, Render, Desktop tests; build; commit.

### Task 3 (111): formula list

- [ ] Tests first: Rules (round trip, omission, normalise, validator, `RunFormulaIds`); Core `PendingRun.Then` omission; Render chain
      behaviour in each difficulty, continuation, undo.
- [ ] `ScheduleRow.FormulaIds`, `PendingRun.Then`, `Apply` returning applied units and stamping `Then`, continuation after
      `ApplyFormula`; Workbench column; wiki.
- [ ] Run Rules, Core, Render, Desktop tests; build; commit.

### Task 4: self-review

- [ ] Whole diff vs master: hidden information, old packs/saves, undo/replay determinism, silent wrong values, perf; fix; report.
