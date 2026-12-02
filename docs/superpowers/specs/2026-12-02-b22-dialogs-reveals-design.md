# B22: dialogs, victory and reveals (wishlist 105, 106, 107, 108, 112) — design (short)

Date: 2026-12-02. Branch `b22-dialogs-reveals` (from master `4f14942`). Every example is invented (generic test sides and counters);
no content from any published game. Choices the brief left open are marked "decided".

## Principles (decided)

- Old packs keep their bytes and SHA-256 (`CurrentFormat` stays 4): every new pack field is optional and omitted from JSON when null or
  false. Old saves load unchanged; no new save member.
- Nothing new may tell a viewer a hidden value or whether a hidden condition holds: the B7 one-rule masking, the B16 `UndecidedWhen`
  rule and the host-decides rules apply unchanged. Replay re-applies recorded commands only; nothing new is evaluated while replaying.
- Online, every new guest request is an intent the host validates and executes (as any other).

## 107 — holder values in a victory condition (decided)

- `holder(Holder, Prop)` is allowed in a victory condition (not in a phase condition, which keeps its rule). The validator checks the call
  as everywhere else (`HolderCallProblems`: an unknown holder, a property that is not a holder property, a keyed property).
- `GameEnd.Check` evaluates victory conditions in a context that is the phase-condition context plus `holder()`, read on the host's full
  state exactly as a formula reads it (`PieceFilter.HolderRead`: stored, else Default; a computed holder property evaluated). Fail-closed as
  before. Host only (as before); the Workbench's "true now" line reads the state it is given (on a player view a hidden holder value fails:
  `failed: ...`, never the value).

## 106 — a choices filter without a player view per run (decided)

- (a) `ChooserViews.Needed(pack, model, filter, sides)` (Core): a chooser view is needed unless every one holds: the filter parses; it may
  not read hidden data (`FormulaVariables.FilterMayHide`: no non-Public property, holder(), aggregate, hidden lookup or keyed read); it
  calls no `runs()` (a view's log is redacted); it reads no property computed from hidden data; `side()`/`alliance()` only when no side's
  unit filter may hide; and the viewer's pieces cannot be hidden or masked (`PieceAccess.PiecesMayHide` false). Then the runner judges the
  filter on the full state with the view's rule for a missing value (kept), so the list is exactly the view's. `name()` and `row()` read
  nothing the chooser lacks. (This is stronger than the keyed-only `FormulaMasking` local test; decided: the stronger one is the safe one.)
- (b) `RunRequest.ChooserState : GameState?` (body init, never saved): a player view of the run's state for `PickSides` the caller already
  has. The runner uses it instead of building one when it is given and the run is on a full state. `FormulaDialogModel` passes its cached
  `ChoicesState()` view (one build per state, sides and fingerprint) to every run (Run, the shown run, Calculate).
- (c) `BatchModel.ChoicesFor` builds the seat's view once per (state, fingerprint, sides), shared by every row and column (as
  `MenuBatchModel` already does), and the batch rows' dialog models share their view the same way.
- Equivalence tests: the same lists, the same verdicts (`Not one of the choices for this piece`, `No choice for this piece`) with and
  without the shortcut. A perf test: ~80 invented choices, a hot-seat holder, Calculate + Evaluate build at most one view.

## 105 — wording around skipped and refused values (decided)

1. **All rows column.** A menu batch's All rows line offers an Input or pick column only while some open row's box for it is not
   `not used` (the rows' own boxes are what the viewer already sees; a guard over hidden data is never shown as `not used`, B7/B16).
   With no evaluated row the column is offered.
2. **Skipped die in the working.** A variable skipped by its "Only when" is written `{Var} (not used)` in the working line, not `?`.
   (A masked run's working is replaced or redacted as before.)
3. **Batch refusal names its reason.** `Nothing applied: row {n} cannot be applied yet: {reason}.` where the reason is the row's own
   status as the viewer sees it (a masked run: the generic hidden text); when that row repeats an earlier open row (same counter, same
   typed values) `(it repeats row {k})` is added. `StoppedText` likewise.
4. **Choices refusal in the dialog.** A typed, visible Input box refused with `Not one of the choices for this piece` (or another value
   refusal of its own box) makes the status `{Var}: {reason}` instead of `Waiting for: {Var}`. A guard box or hidden box is unchanged.
5. **"not used" as soon as decided.** A binding's "Only when" is decided three-valued: `a and b` is false as soon as one side is known
   false, `a or b` true as soon as one is known true, `not` follows; an unknown side (a missing input, a value hidden from the view) no
   longer hides a decided answer. When both sides are known the result is exactly as before (left to right; a side's real error still
   fails the run unless the other side already decided). The precondition keeps its rule. The Semi-automatic cheat sheet shows `not used`
   for a skipped binding (a die no longer says "roll it").

## 112 — a reveal the owner states (decided)

- `FormulaOutput.Stated : string?` (`stated`, omitted when null; Reveal only): an expression (typically an Input) giving the value the
  owner states, or the low end of a window with `FormulaOutput.StatedTo : string?` (`statedTo`, Reveal with Stated only).
- At the run the true value v is read as today; the margin m as today. A stated value s passes when `|s − v| <= m`; a window [lo, hi]
  passes when `lo <= v <= hi` and `hi − lo <= m` (and lo <= hi). Pass: the public line is `{subject}: {Prop} {s}` (labels as the Ledger) or
  `{subject}: {Prop} between {lo} and {hi}`; no die is drawn. Fail: the run fails with `The stated {Prop} is not allowed` (no value,
  margin or direction), which only the person running it sees (the dialog status, or the host's verdict to that guest); nothing is
  logged or applied.
- Only the owner may state: the run fails with `Only a player who sees {Prop} of {subject} can state it` when the requester may not see the
  value (on a player view: hidden; on the full state with `PickSides`: hidden for those sides). Solo and hook runs may state.
- A value that cannot be read (missing on the full state) fails the run with the same "not allowed" text (the owner's own dialog).
- The line shows only what was stated: a counter whose stored value is special (a dummy) is revealed exactly like any other.
- The random-window Reveal is unchanged when Stated is null.
- Validator: `output {n} states a value but does not reveal`; `output {n} has a window end but no stated value`; both parse
  (`output {n} stated {problem}`). Workbench outputs grid: columns `Stated` and `Stated to` appended after `When` (so existing column indices stay put).

## 108 — sealed questions once per alliance, on demand (decided)

- `FormulaDef.SealedAsk : bool` (`sealedAsk`, omitted when false): run from a counter's Calculate menu (or with no counter, from the
  formula list) it does not open a dialog for the starter: it starts a **sealed question**, a new sealed group asked once per alliance.
- `FormulaDef.SealedSides : List<string>?` (`sealedSides`, omitted when null): the side asked for each alliance (one per alliance, a "role"
  side). Without it the alliance's first side (pack order) is asked; a side with no alliance is its own group. Any holder of a side of
  the alliance answers it (B8 allies).
- `PhaseController.AskSealed(formulaId, pieceId) : string?` (null = started): refused outside the formula's phases, for a counter the
  starter may not act on, or at game over. Queues in one `QueueRuns` one ask run per alliance (trigger `sealed`, unit = the counter or
  none, `Seal` = the first run's id) and logs a public line `{formula}: sealed question for {alliances}`. Several may be open at once (each
  start is its own group). It never blocks the start entries (only `start` runs do).
- Answering, storing, release, `Your sealed answer is already in.`, leaving the phase early and hidden-info rules are B7's unchanged:
  `SealAnswer` stores Input values only, `PlayerView` drops another side's ask runs, release runs each answer in pack order of its side,
  on the counter when there is one (gone: the run logs the error). B20: the hot-seat screen hands over to the first open ask; a guest's
  Next Phase waits while another side's run is open.
- Usable in sided phases (it is not a phase entry). Phase-entry sealed entries keep every B7 rule (side-less phase, every side).
- Online: `SealedAskIntent(FormulaId, PieceId)`; the host runs `AskSealed` acting for the sender.
- Validator: `formula "{f}" is a sealed question, but rolls dice` / `picks a piece` / `draws at random` (as B7: the answer stores Inputs
  only, and a die at release could not be pinned by the answering preview); warning `asks for nothing`; `sealed side "{id}" does not
  exist`; `lists two sides of alliance "{a}"`. **Dice in sealed answers stay deferred** (documented).
- Workbench: Formulas tab check `Sealed question` beside `On counter menu`.
- As built: messages read `Formula "{f}": is a sealed question, but rolls dice` (the formula prefix), `sealed sides list two sides of
  alliance "{a}"`, plus `lists sealed sides but is not a sealed question`. A no-counter question is reachable only through
  `AskSealed(id, null)` / the intent (no formula-list entry yet). Refusals: `That question cannot be asked now.`, `That question is
  already waiting for answers.` (same formula, same counter), `Every side asked must see that counter.`. The asked side answers on
  another side's counter and in another side's phase (the counter and guest-write checks are skipped for a sealed run's held ask side,
  since only Inputs are stored). Group order is pack order of the alliance groups. `sealedSides` is not edited in the Workbench yet.

## Non-goals / deferred

Dice in sealed answers; a sealed question started from a selection as one group for several counters (one group per started counter);
stated reveals whose margin depends on data hidden from the owner (the owner's own view must be able to read the margin).
