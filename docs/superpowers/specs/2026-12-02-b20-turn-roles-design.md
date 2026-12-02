# Turn sequence and roles (batch B20) — design (short)

Date: 2026-12-02. Branch `b20-turn-roles` (from master `3f69826`). Wishlist items 76, 77, 78, 79 and 103. Choices the brief left open
are marked "decided". Every example below is invented (the Riverland test sides); no content from any published game.

## Already delivered? (checked first)

- **76** (a whole alliance in one tick): **not delivered.** B8 added alliances (`SideDef.AllianceId`, `SideFacts.Held`) but the Players
  dialog (`PlayersEditModel` / Desktop `PlayersEditor`) and the host's seat dialog (`SideChoiceDialog`) still offer one tick per side.
- **77** (`alliance()` / `phasealliance()`): **not delivered.** B8 lists "an expression function for alliances" as a non-goal and B10
  added none; the language has `side()` and `phaseside()` only.

So every item is built.

## Principles (decided)

- Old packs keep their bytes and SHA-256 (`CurrentFormat` stays 4); every new pack field is optional and omitted from JSON when null or
  false. Old saves load unchanged; the one new save member (`StartCursor.NextFormulaId`) is omitted when null.
- Ask runs keep their one test (`PhaseController.IsOpenAsk`) and their one hand-over (`HotSeat.ActingPlayer` follows the first open ask
  run): 78 and 79 only decide which side a queued run asks (`PendingRun.AskSideId`), so the existing privacy (`PlayerView` drops another
  side's ask runs), the guest refusals (`IntentExecutor`, `ApplyFormula`) and the stamps (`_askStamp`) apply unchanged.
- The side a run asks is decided once, on the host, when the entry runs, and recorded in the `QueueRuns` command: replay and undo are
  deterministic and a guest never evaluates it.

## 76 — a whole alliance in one tick (decided)

- New `SideFacts.AllianceGroups(IReadOnlyList<SideDef> sides) : IReadOnlyList<AllianceGroup>` (Rules), `AllianceGroup(string Name,
  IReadOnlyList<int> Indexes)`: the alliances that two or more of the given sides share (trimmed, case-insensitive, as `Held` compares),
  in the order of their first side; `Name` is the first side's trimmed alliance text; `Indexes` index the given list.
- `PlayersEditModel.Alliances`, `AllianceHeld(row, group) : bool?` (true: every side of it, false: none, null: some) and
  `SetAlliance(row, group, held)`: ticking gives the player every side of the alliance, taking it from any other player, exactly as a
  side tick does (decided: a fresh list starts with player 1 holding everything, so "only sides nobody holds" would make the common
  "one player per team" seating impossible without unticking first); unticking takes every side of it from that player. A partly held
  alliance (a loaded save whose player holds only the lead side) shows as indeterminate; one click gives the rest.
- Desktop `PlayersEditor` (new game, Settings > Game > Players, hot-seat): after a row's side ticks, one tick per alliance, labelled
  `All of {alliance}`, tooltip `Gives this player every side of {alliance}; untick to take them all back.`
- Host of an online game: `SideChoiceDialog` (Assign sides…) gets the same `All of {alliance}` tick for every alliance with two or more
  offered sides, ticking/unticking its offered sides (`SideChoiceModel.Alliances`).
- Stored as today: the player's side list (`PlayerDef.Sides`). No stored alliance seat (decided): seats, `Players.Validate`, the free
  sides and the hand-over all work on sides, and an alliance that gains a side in a later pack would otherwise need a migration rule.
  The WinForms App is unchanged (it builds only).

## 77 — `alliance()` and `phasealliance()` (decided)

- `alliance()`: the alliance of the unit's side, as text, or the side's **id** when the side has no alliance; `""` when the unit has no
  side. Needs a unit; not available in a side's unit filter (same error style as `side()`).
- `phasealliance()`: the same for the current phase's acting side; `""` outside a phase with a side. Available wherever `phaseside()` is
  (phase conditions and victory conditions included).
- The alliance text is canonical: the trimmed alliance of the first side (pack order) of that alliance, so `alliance() ==
  phasealliance()` holds for any two allies however their `AllianceId` was cased or spaced.
- Not hidden data (alliances are pack data, public), deterministic. A counter a viewer cannot see reads as `side()` does there (its side
  is all that is known of it; the phantom counter gives that side's alliance).
- Validator: `alliance()` is refused where `side()` is (a phase/victory condition, a side's unit filter, the holder-only checks);
  `phasealliance()` is allowed where `phaseside()` is. Formula Reference documents both.

## 78 — a start entry that asks the side a global names (decided)

- `StartEntry.AskSideFrom : string?` (`askSideFrom`, omitted when null): the **id** of a global property (scope Holders or Both). When
  the entry runs, the host reads the global's value (its Default when unset, computed globals included): a whole number `n` from 1 to the
  number of sides asks the `n`-th side in pack order (decided encoding: property values are numbers; positions are what a pack can store
  in a global, and the Workbench shows the sides in that order). The run is then exactly a run with that `AskSideId`: queued in every
  difficulty, answered by the seat holding the side online, handed over in hot-seat.
- Any other value (not whole, out of range, an error reading it): the run is still queued (never applied by itself), asks no side, and a
  log line says `{formula}: {global} names no side, so no side is asked`; the line names no value (the global may be Private).
- Validator: error `{kind} entry {n} asks the side given by "{x}", which is not a global property` (missing, Pieces scope, or keyed);
  error `{kind} entry {n} asks a side in more than one way; keep one` (with `AskSideId` or 79's option); the existing "must run once" and
  "only a phase without a side" errors; sealed: `start entry {n} is sealed, so it asks every side; leave Asks side empty` covers it;
  warning `{kind} entry {n} asks the side given by "{name}", which is not Public: every player learns its value from who is asked`.
- Allowed on start and end entries (as `AskSideId`).

## 79 — an entry that asks each unit's own side (decided)

- `StartEntry.AskOwner : bool` (`askOwner`, omitted when false): in a phase without a side, a per-unit entry groups its units by owning
  side (`Ownership.PieceSides`, first matching side filter) and queues one run per side, in pack order, each with that side as
  `AskSideId`; units of no side form one unasked run (as the entry would without the option). Each asked run behaves as any ask run:
  queued in every difficulty, seen only by holders of that side (and allies), answered only by them online, stamped with that side.
- Hand-over: the hot-seat screen goes to the holder of the first open ask run; when an answer closes the last open row of one side and
  another side's run is open, the controller raises `AskTurnChanged`, so the screen passes to the next side (new: before B20 nothing
  re-checked the hand-over after an ordinary ask answer). Online, a guest's Next Phase is refused while another side's run is open (the
  existing `OpenAskFor` refusal), and the phase view shows `{Side} is playing {phase}` to the others.
- Validator: error `{kind} entry {n} asks each unit's side, so it must run for each unit`; `only a phase without a side may ask one`;
  `asks a side in more than one way`; sealed covers it.

## 103 — start entries resume by formula id (decided)

- `StartCursor.NextFormulaId : string?` (save JSON `nextFormulaId`, omitted when null): written with `Next` whenever the start entries
  stop. New `StartCursors.NextIndex(PhaseDef, StartCursor) : int` (Core): no id (an old save) → `Next`; the entry at `Next` has that
  formula → `Next`; else the index of the entry with that formula id nearest to `Next` (the lower on a tie); no entry has it → `Next` (the
  old behaviour). `ContinueEntries` and the "not run:" line use it, so a save or an open game whose pack inserted or removed entries before
  the cursor resumes at the waiting entry.
- ResetAt (decided: warn, never fire): when a native save is loaded, the game's current phase has properties whose `ResetAt` names it,
  and the log's last `AdvancePhase` into the current position is not followed (before any later phase change) by a `ResetProperties`
  listing each of them, one Warning (`rules`) names them: `{phase}: this game entered the phase before the rules pack reset {names}
  there, so they were not reset; change them by hand if they should start again.` A save whose log does not show the entry (no such
  `AdvancePhase`) says nothing. Firing the resets on load is rejected: values may have been written legitimately since the phase began,
  and a load must not change the game.

## Workbench and wiki

- Phases tab, On start / On end **Asks side** column: besides `(none)` and the side names it offers `Each unit's own side` (79) and
  `Side numbered by {global}` for every global property (78); picking one clears the other two fields (`PhaseEdit.AskChoices`,
  `PhaseEdit.AskText`, `PhaseEdit.WithAsk`, Render, tested). Tooltip extended.
- Wiki: Formula Reference (`alliance()`, `phasealliance()`), Making-a-Rules-Pack (asking a side named by a global; asking each unit's
  side; alliances in formulas; resuming start entries), Window-Phases, Window-Rules-Workbench, Playing-With-Others (the alliance tick).

## Non-goals

A stored alliance seat; firing `ResetAt` resets on load; an expression (rather than a global) choosing the asked side; asking an
alliance (the run asks a side; its allies answer it as B8 allows); the WinForms App's editors.
