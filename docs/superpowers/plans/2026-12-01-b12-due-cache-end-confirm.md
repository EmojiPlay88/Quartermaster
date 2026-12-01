# A Cheaper Due List and a Confirm Before a Game End (B12) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `ScheduleDue.For` costs a few ms with hundreds of reached, unplaced rows and is computed once per state change and viewer sides (wishlist 113); a pack may ask for a confirm before the game ends, so a mistaken end can be cancelled before anything hidden is revealed (wishlist 114).

**Architecture:** Core: a parse cache per pack, a shared filter compile, a piece pool indexed by map and name, and a memo on the state object, all inside `ScheduleDue.For`. `ProposeEnd` command and `GameState.EndPending`; `RulesPack.ConfirmEnd`. Render: `PhaseController` proposes instead of ending, `ConfirmEnd`, `PhaseView.EndAsk`; `IActionPort.AnswerEnd` (local: confirm or undo; remote: `EndAnswerIntent`); `IntentExecutor.Undo` hook; `IPhaseUi.AskEnd` in `PhaseRunDispatch`. Desktop: the dialog and the Workbench check box.

**Tech Stack:** C# .NET 10, xUnit, Avalonia (headless tests only).

**Spec:** `docs/superpowers/specs/2026-12-01-b12-due-cache-end-confirm-design.md`

## Global Constraints

- Public repo: generic engine terms and invented fixtures only.
- `-c Release`, one test project at a time, headless only, never stash, commits end with the Co-Authored-By line.
- Pack and save bytes unchanged when the new members are unset (`confirmEnd` false, `EndPending` null).
- Due list behaviour identical to the per-row reference, also on player views.

## Review Focus

1. Due list: equivalence (order, ids, now/overdue, solo rows without counters), memo invalidation on every command, no placeholder counted.
2. End confirm: nothing revealed while pending (views stay masked, guests' snapshots masked); Cancel restores the pre-press state; the guest path; a spectator cannot answer.

---

### Task 1: Core — cheaper due list (113) — model: sonnet

**Files:** Modify `src/Quartermaster.Core/ScheduleDue.cs`, `src/Quartermaster.Core/PieceFilter.cs`; create `tests/Quartermaster.Core.Tests/ScheduleDuePerfTests.cs`.

- [ ] Write `ScheduleDuePerfTests` (refresh budget 150 ms, ten repeated calls 20 ms and `Assert.Same`, equivalence with the per-row reference for null, north, south, both, and each player view). Run: fails (no memo).
- [ ] `PieceFilter.ParseCached`, `PieceFilter.CompileShared`.
- [ ] `ScheduleDue.For`: memo (`MemoKey`), `Compute` with a `Pool` (by map, by name) and the name-filter lookup (`NamesOf`).
- [ ] Run Core tests: all pass. Commit.

### Task 2: Core and Rules — `ProposeEnd`, `EndPending`, `ConfirmEnd` (114) — model: sonnet

**Files:** `src/Quartermaster.Core/Commands.cs`, `GameState.cs`, `FormerSides.cs`; `src/Quartermaster.Rules/Model/RulesPack.cs`; tests in Core and Rules.

- [ ] Tests: `ProposeEnd` sets `EndPending` and logs `Game end pending: {text}`; ignored once over; `EndGame` clears it; JSON omits it when null and round-trips it; `FormerSides` maps `ProposeEnd.Winners` and `EndPending.Winners`; a player view keeps `EndPending` and is still a view. `confirmEnd` round-trips and is omitted when false.
- [ ] Implement; run Rules and Core tests; commit.

### Task 3: Render — the controller, the port, the dispatch, online (114) — model: opus

**Files:** `PhaseController.cs`, `Actions/ActionPort.cs`, `LocalActions.cs`, `RemoteActions.cs`, `ActionPortSwitch.cs`, `Online/Intents.cs`, `Online/IntentExecutor.cs`, `PhaseRunDispatch.cs`, `GameEndEdit.cs`; tests `EndConfirmTests`.

- [ ] Tests per the spec's Render list (hot-seat sides, solo, online guest through `IntentExecutor`).
- [ ] `EndGameBy` proposes when `pack.ConfirmEnd`; `Advance` and `ActOnSchedule` refuse while pending; `ConfirmEnd()`; `PhaseView.EndAsk`.
- [ ] `IActionPort.AnswerEnd`; local confirm or undo loop; remote intent; `IntentExecutor` handles `EndAnswerIntent` with its `Undo` hook.
- [ ] `IPhaseUi.AskEnd` in `PhaseRunDispatch.NextPhase` (before and after the press).
- [ ] Run Render tests; commit.

### Task 4: Desktop — dialog, wiring, Workbench, wiki — model: sonnet

- [ ] `DesktopPhaseUi.AskEnd`; wire `IntentExecutor.Undo` in `MainWindow.Online`; WinForms `MainForm.Online` the same.
- [ ] Workbench End-of-game tab check box; wiki `Window-Phases.md`, `Making-a-Rules-Pack.md`, `Playing-With-Others.md`.
- [ ] Run Desktop tests (headless); commit.

### Task 5: Reviews, PR, private rules-pack suite

- [ ] Per-task review; opus final review (correctness, masking leaks, undo, online/guest); one fix wave; re-review.
- [ ] Push, PR, CI green on 3 OSes; private pack suite against the worktree.
