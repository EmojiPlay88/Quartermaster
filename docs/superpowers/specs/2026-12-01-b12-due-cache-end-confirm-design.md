# A cheaper due list and a confirm before a game end (batch B12) — design (short)

Date: 2026-12-01. Branch `b12-due-cache-end-confirm` (from master `d81ad6d`, B11 merged). Wishlist items 113 and 114. Batch autonomy
granted by the user: items the wishlist left open are marked "decided".

## 113: a cheaper due list

### Problem

`ScheduleDue.For` parses every reached, not-done row's filter and visits every piece for each row, each row building its own side map
and aggregate indexes (`PieceFilter.Compile`). It runs on every view refresh (`PhaseController.View` through `Decisions.Compute`, the
phase panel's `DueModel.Rows`, and `ActOnSchedule` after each press). A large pack with a few hundred reached, unplaced rows over a few
thousand pieces pays tens to hundreds of ms per refresh.

### Decided

1. **Parse once per pack.** `PieceFilter.ParseCached(pack, text)`: the parsed filter (null on a parse error) cached per pack object
   (`ConditionalWeakTable<RulesPack, ConcurrentDictionary<string, Expr?>>`). A rules change makes a new pack object, so a new cache.
2. **One side map and one set of aggregate indexes per computation** (`PieceFilter.CompileShared` over one `AggregateFilters`), shared by
   every row, instead of one per row.
3. **Pieces indexed once per computation** (`Pool`): the countable pieces (no null, no masked placeholder on a player view) in the
   state's order, grouped by map (an Arrive or Return row visits only its zone map) and, on first use, by name.
4. **Name filters by lookup.** A filter that is only `name() == "text"` (either way round) joined by `or` is answered from the name index
   (ordinal, ignoring case, exactly as `name()` compares), in the state's order: per-row cost no longer scales with the piece count.
   Any other filter is evaluated as before, on its row's pool only.
5. **Memoised per state change and viewer sides.** The list is memoised on the state object (`ConditionalWeakTable<GameState, Memo>`),
   keyed by the state's `ChangeCount`, its piece collection (reference and count), done rows (reference and count), position,
   player-view flag, the pack and its schedule list (reference and count), the model, and the sides' sorted ids. Repeated calls in one
   state for equal sides return the same list object. A player view is cached by `ModuleSession.View` until the state changes, so the
   memo serves the panel, the decisions and the press checks alike. A direct edit that bypasses `Apply` and keeps every count is not
   seen (as B11's cache; documented).
6. **Behaviour identical.** Same rows, labels, now/overdue, piece ids and order as the per-row reference (`Counters` plus
   `PieceAccess.CanAct`), for solo, each side, both, and each side's own player view (masking unchanged: the list is computed from the
   state given, a view's placeholders never counted). `Counters` itself is unchanged and stays the reference.

### Budgets

`ScheduleDuePerfTests`: 250 reached, unplaced rows (most name filters, every 7th a general filter with `side()`, some `or` and
upper-case names) over 2000 pieces. Locally (Release) a refresh after a state change drops from about 70 ms (the per-row reference,
logged by the test) to about 9 ms (2 ms with name filters only); repeated calls on one state well under 1 ms. Asserted budgets are
generous for slow CI runners: 150 ms per refresh, 20 ms for ten repeated calls.

## 114: a confirm before a game end

### Problem

At game over every view becomes the full state (`HiddenValues.SeesEverything`), and an undo takes the end back but cannot hide what was
seen. A game end set off by mistake (a victory condition met through a mistyped record) shows every hidden value to every player.

### Shape (decided): one confirm, any seated player, Cancel undoes

A pack opts in with **`RulesPack.ConfirmEnd`** (`confirmEnd: true`, omitted when false; default false so packs and saves without it keep
their behaviour and bytes). Then, wherever the engine would end the game (a victory condition met on phase entry, or the last turn or
stage played), the authority (host, solo, hot-seat) records a **`ProposeEnd`** command instead of `EndGame`:

- `GameState.EndPending` (a `GameOverState`: result text, winners, victory id, position; omitted when null; public, a player view keeps
  it) is set and a log line `Game end pending: {condition}: {text}` is added. Nothing is revealed: `GameOver` stays null, so every
  view stays masked.
- `PhaseView.EndAsk` (`EndAsk(Text, Condition)`, the condition named by its id, or `the last turn has been played`) is set for every
  seated viewer, and the phase strip notice reads `Game end pending: ...`.
- Next Phase while pending asks again; `ActOnSchedule` and Next Phase are refused with `EndPendingText`.
- **End the game** (`IActionPort.AnswerEnd(true)`) executes `EndGame` with the pending result (one action, `End the game`): the reveal
  happens only now. `EndGame` clears `EndPending`.
- **Cancel** (`AnswerEnd(false)`) undoes the one action that proposed the end (the Next Phase press, which also holds the start
  entries that did not run). If steps were made after it (the end answered Later), the undo is redone and Cancel is refused with
  `EndCancelLaterStepsText` (review fix: a Cancel never throws away later work or dice); the player undoes those first. The record that
  made the condition true stays (it was an earlier action); Undo takes it back, and the next Next Phase checks again.
- The pending result text (`Game end pending: {text}`, the log line and `EndAsk`) is public: it tells every player the condition was
  met, which is what the confirm must name. Nothing else is revealed.
- The WinForms app asks with a Yes/No/Cancel message box (End / Cancel / Later).
- Hot-seat: the player at the screen answers (any seat; the confirm is a table decision, not a side's phase action).
- Online: a guest's answer is a new `EndAnswerIntent(bool End)`; the host runs it for any guest holding a side (refused for a spectator
  with no side). The host's `IntentExecutor.Undo` hook (wired to its `HistoryController`) performs Cancel; guests are then sent the
  rewound state as after any host undo. A sent PBEM turn below the undo floor cannot be cancelled: the refusal says so (the end stays
  pending; End the game still works).
- `IPhaseUi.AskEnd(EndAsk)` (default: end the game, as before B12) is the dialog: `End the game` / `Cancel (undo)` / `Later`. The
  Desktop app shows it after a press that proposed the end and on every Next Phase while pending.
- Workbench End-of-game tab: a `Confirm before the game ends` check box (`GameEndEdit.WithConfirmEnd`).

### Why not "each alliance accepts before the reveal"

That variant needs per-alliance acceptance state, a waiting view, and a rule for hot-seat (one screen, all alliances at once) and for
solo; it also keeps the game in a half-ended state no undo can enter cleanly. The single confirm reuses the existing undo, keeps one
authority, works the same hot-seat and online, and still guarantees the property that matters: nothing hidden is shown until a player
confirms the end, and a mistaken end is cancelled without a reveal. Any seated player may confirm, which matches how a mistaken end is
noticed at the table.

### Pack use

A pack with hidden information sets `"confirmEnd": true`. Nothing else changes: victory conditions, last turn and stage, results and
winners are as before (B5 #73, B10). A condition meant to end the game at once on a typed record still does, after the confirm.

## Tests (headless)

- Core: `ScheduleDuePerfTests` (budgets, memo identity, equivalence over viewers and views); `ProposeEnd` apply, `EndGame` clears it,
  JSON round trip and omission when null, `FormerSides` maps its winners, a player view keeps `EndPending` and stays masked.
- Render: controller with `ConfirmEnd`: victory on entry and last turn propose, view masked while pending, `EndAsk` text, Next Phase and
  schedule refused, End the game ends and reveals, Cancel undoes the press; without `ConfirmEnd` unchanged. Dispatch asks through
  `IPhaseUi.AskEnd`. Online: a guest's `EndAnswerIntent` ends or cancels on the host; a spectator is refused; the guest's snapshot is
  masked while pending.
- Rules: `confirmEnd` round trip and omission; `GameEndEdit.WithConfirmEnd`.
