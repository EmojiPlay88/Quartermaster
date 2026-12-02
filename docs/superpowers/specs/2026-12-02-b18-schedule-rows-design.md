# Schedule rows: dismiss, a check before a withdrawal, a list of formulas (batch B18) — design (short)

Date: 2026-12-02. Branch `b18-schedule-rows` (from master `daa0ae3`, B16 merged). Wishlist items 109, 110, 111 (related 62). Batch
autonomy granted by the user: open choices are marked "decided".

Common to all three: old packs keep their bytes (`CurrentFormat` stays 4; every new field is omitted when null, and blank or empty values
become null on load), old saves load (new state fields omitted when null), the due list (`ScheduleDue.For`, its memo and the B12/B13 fast
paths) is not touched, and every new action is one undoable action that replays deterministically (no dice, no clock read outside the
existing command preparation).

## 109: dismiss a reached row, and dismiss every overdue row at once

### Problem

A reached, not-done row stays listed until a player places or withdraws it. A row whose filter matches nothing (solo: `no counter matches`
with no button) or whose counters cannot be acted on through the row stays listed for the rest of the game, and an older save loaded at a
later position lists every row before it.

### Decided

1. **Dismiss** (`PhaseController.DismissSchedule(rowId)`): marks one due row done without touching any counter and without running its
   formulas. One action labelled `Dismiss: {label}`; the line is a Turn line `Schedule dismissed: {label}` (as Place's `Schedule: {label}`:
   no counter names, no counts). The command is the existing `MarkScheduled` with that text, so saves and replay are unchanged. Undo takes
   it back as any action.
2. **Dismiss overdue** (`PhaseController.DismissOverdue()`): marks every overdue row of the actor's due list (reached, not due now, not
   done) done in one action labelled `Dismiss overdue rows` with one Turn line `Schedule: {n} overdue row(s) dismissed`. New command
   `MarkScheduledRows(RowIds, Text)` (adds each id not done yet, in order, and logs its text once; ignored when no id is new). Rows due now
   are never included.
3. **Who may press**: exactly the rows Place could act on, plus a row without counters where Place shows one: the row must be in the
   actor's due list (`ScheduleDue.For` with the actor's sides) in a phase the actor may act in (`Sequencer.MayAct`); the same refusals as
   Place (`The game is over.`, the end-pending text, `That can't be done during another side's phase.`, `That schedule row can't be done
   now.`). In solo every reached row is listed (also one with no counter) and may be dismissed; in a game with sides a row is listed (and
   so may be dismissed) only for a player with a counter on it they may act on, as for Place: a side cannot dismiss another side's
   reinforcements, and whether a row is listed for a player already follows the existing masking.
4. **Online**: a guest sends `DismissIntent(RowId)` (`RowId` null = every overdue row); the host runs it for the sender's sides as it runs
   `ScheduleIntent`, refusals passed through.
5. **UI**: every due row gets a **Dismiss** button beside Place/Withdraw (also a row with no counter). The Due section gets a **Dismiss
   overdue (n)** button when any listed row is overdue. `DueEntry.Overdue` tells the Desktop panel which rows count.

Hidden information: the lines name no counter; `ScheduleDone` is public as before; the count in the bulk line is the number of rows of the
actor's own list, which every player can already derive from `ScheduleDone` (public) after the action.

## 110: a Leave row that checks before it moves

### Decided

1. New optional field `ScheduleRow.CheckFormulaId` (`checkFormulaId`, omitted when null; Leave rows only, the validator reports it on
   another action). Before the move each counter is run through the check formula on the full state as a manual start entry's
   precondition check is (`Applicable`): no inputs, auto values used, no dice (a roll fails the check).
2. A counter **stays in place** when the check refuses it (its Precondition is false: the refusal message), or the check cannot be
   decided (an error, a roll, a missing value: fail closed). Each such counter gets the existing refusal line
   `{check}: {counter}: {refusal or error}` (a Calc error line with the piece, the formula id and the actor's stamp), so other sides see it
   exactly as much as any existing refusal line. That is the row's result: the public `Schedule: {label}` line still names nothing.
3. The others move (or are deleted without a zone map) as today; the row is marked done even when every counter stayed (the check decided;
   the stayed counters are the player's to handle). The row's formulas then run on the counters that moved.
4. The check's outputs are never applied: it only decides. A missing check formula is logged as a skipped formula (as today) and every
   counter stays (fail closed). The validator: `check formula "{id}" does not exist`, `only a Leave row can have a check formula`, and a
   warning `check formula "{name}" has no precondition, so it never refuses a counter`.

## 111: a list of formulas run in order

### Decided

1. New optional field `ScheduleRow.FormulaIds` (`formulaIds`, an ordered list; omitted when null, an empty or all-blank list becomes null
   on load). `FormulaId` keeps working. **Both set: the list wins and the validator reports an error** (`has both a formula and a formula
   list; the list is used`), so a pack never silently runs a formula its author meant to replace. `ScheduleRow.RunFormulaIds()` gives the
   effective list (the list, else the single formula, else none).
2. Each formula runs on the row's counters after the previous one applied, as a schedule run (`schedule` trigger) does today:
   - Fully automatic: formula 1 runs on every counter; the counters it applied go on to formula 2 at once, and so on. A counter waiting for
     an input is queued (as today) and its run carries the formulas still to run (`PendingRun.Then`, omitted when null); when that run is
     finished the counters it applied continue with the next formula in the same action as the answer that finished it.
   - Semi-automatic and Hardcore: formula 1 is queued (its refused counters left out, as today) with `Then`; when the run is finished the
     counters it applied are queued for formula 2, and so on (**each queued in turn**).
3. **A refusal stops the rest for that counter**: a counter refused or failed by formula k (precondition false, an error, removed, or left
   open when the phase ends) is not run through formula k+1 and later; the other counters go on. A missing formula in the list stops the
   chain for every counter (logged as today), because a later formula may depend on its writes.
4. A run left open when the phase ends is logged as skipped as today; its `Then` formulas do not run.
5. Hidden information: `Then` holds formula ids only (pack data, public); each run is stamped and masked as a single-formula schedule run.

## Workbench

The Schedule tab gets two columns after **Label**: **Check (Leave)** (a formula combo, `(none)` = no check) and **Then run** (formula
names after the first, separated by `;`: with any, the row stores `formulaIds` = Formula + Then run and no `formulaId`; with none, the
single `formulaId` as before). Column indexes 0-7 are unchanged. `ScheduleEdit` normalises: blank check → null; a list of one → `formulaId`.

## Tests (headless)

- Rules: round trip and omission of `checkFormulaId`, `formulaIds`; old pack bytes and SHA-256 unchanged; load normalisation; validator
  messages; `RunFormulaIds`.
- Core: `MarkScheduledRows` apply, idempotence, JSON round trip; `PendingRun.Then` omitted when null.
- Render: Dismiss (row with and without counters, solo; refusals; one undo; log text; online intent incl. other side's row refused);
  Dismiss overdue (only overdue rows of the actor, one line with the count, one undo, nothing overdue refused); Leave check (refused stays
  and named, others move, formula on moved only, all refused, missing check, delete row); formula list (Fully automatic in order, refusal
  stops the rest, Semi-automatic queued in turn, needs-input continuation, undo of the continuation); DueModel `Overdue`.
- Desktop: the Schedule tab's new columns write `formulaIds` / `checkFormulaId`; the Due section's Dismiss buttons.

## Review fix round (decided)

- **I1 (111)**: continuation is per counter. When a counter of a chained run is applied (its answer, or Fully automatic at once), it alone
  goes on through the next formula in the same action (Fully automatic: applied at once; otherwise queued as a run of its own, carrying the
  rest of `Then` and the row's id, `PendingRun.RowId`, omitted when null). A refused or unanswerable counter stops only its own chain. When
  a phase ends, each chained run with an open counter logs `{row label}: not run: {formula names}` (Calc, no working, no counter names, no
  counts, stamped with the side of its first open counter) before the usual `skipped:` line.
- **I2 (109)**: a host/local catch-up, **Game > Mark Earlier Schedule Rows Done…** (`PhaseController.MarkEarlierScheduleDone`, a Yes/No
  confirm first): marks every schedule row before this position (reached, not due now, not done) on the full state, whatever counters it
  names, in one action with one public line `Schedule: {n} rows before this position marked done`. The result depends only on the position
  and the public done list, so nothing hidden is revealed; it works in sided games and old saves. Guests have no intent for it (a remote port
  refuses it as host only). The side-limited Dismiss and Dismiss overdue are unchanged.
- **M1**: the Workbench refuses `(none)` in Formula while Then run lists formulas (a note in the problems box), so no formula moves up unseen.
- **M2**: `ScheduleEdit` keeps both `formulaId` and `formulaIds` on a row that has both (validator error stays listed); only a Formula or Then
  run edit rewrites them.
- **M3**: `MarkScheduledRows` is a new command type: a save, turn file or command stream that used Dismiss overdue or Mark earlier rows cannot
  be read by an engine before B18 (unknown type). Accepted, as other batches added command types without a format bump.
- **M4**: a Leave check decides on the full state and whether a counter leaves is public: a check reading a value some side cannot see is a
  one-bit exposure of that value. The validator warns (`check formula "{name}" reads a value some side cannot see; ...`).
- **M5**: `DismissIntent` needs `Overdue: true` (and no row id) for the bulk action; a missing row id without the flag is not understood.

