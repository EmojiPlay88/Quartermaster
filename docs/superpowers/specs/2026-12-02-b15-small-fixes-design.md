# B15: small fixes (wishlist 84, 86, 98, 99, 101, 102)

Six small engine items. Each is described generically; test data is invented.

## 84. A redacted log line carries no formula id
**Problem.** A player view redacts another side's calculation line ("{Side} ledger changed", "{Side} rolled dice") but keeps its
`FormulaId`, so two formulas that differ only in what they hide can be told apart in the view.
**Design (decided).** A redacted line's `FormulaId` becomes the neutral `LogKind.NoWorking` ("-"), whatever it was (a formula id, "-",
or none), as its piece, error flag, run stamp and stage already are cleared. A private roll's dice entry that loses its results gets the
same neutral id; a public roll whose line is not shown ("Dice roll") loses its id (null). A ledger history entry whose line is not shown
unredacted loses its formula id (neutral) and rule reference, so the history cannot name the formula either.
- The viewer's own (kept) lines and the full state keep every id. B7's pairing of dice entries with their lines runs on the full log
  before redaction, so it is unchanged. A neutral id is not a formula of the pack, so a filter run again on a view fails closed
  (a roll with it is private, a working with it is hidden).
- `Ledger.SourceLabel` shows "hidden formula" for the neutral id.

## 86. `hex()` of a piece in no hex
**Problem.** `hex()` throws when a piece stands on a map but in no named hex (outside every zone of a zoned grid, or off the grid), so
an aggregate filter cannot leave such a piece out.
**Design (decided).** `hex()` gives "" (empty text) for a piece on a map of the module with no location name; `hex() != ""` is a filter
guard. A piece on an unknown map still errors. Callers handed "" give a clear error, never a silent value: `distance()` says
`distance(): a hex name is empty (hex() is "" for a unit in no hex)`; a hex key (keyed() read, keyed output) says
`the hex name is empty (hex() is "" for a unit in no hex)` (with the caller's prefix).

## 98. Reset to a value (`ResetTo`)
**Problem.** `ResetAt` deletes stored values so they read the Default; a value that starts every stage at something else needs a formula.
**Design (decided).** Optional `PropertyDef.ResetTo` (text, omitted from the pack JSON when null; packs without it are byte-identical,
`CurrentFormat` unchanged). When a phase in `ResetAt` begins, every piece the property applies to (its applies-to, as seeding) gets the
expression's value instead of losing its value; other stored values are deleted as before. The expression is worked out on the state
before the reset (a number, or the piece's own values, globals and tables) with the starting-value rules (no dice, holder(), runs(),
aggregates, hex(), distance()). An error or a non-number sets nothing there (the value is deleted and starts again from its starting value) with a "rules"
warning once per property. `ResetPlan.Build` (Core) makes the command; `PhaseController` executes it on the host. The values
travel in the `ResetProperties` command (`Values`, omitted when null), so the reducer stays pure and replay/undo are exact.
- The reset line names it as `{Name} (to {expression})`.
- Validator (errors): a ResetTo needs ResetAt, a piece property (not Holders), not keyed, not computed; it must parse, name
  known properties and tables, and use no forbidden function.
- Workbench: a "Resets to" column after "Keyed by" in the Properties tab.

## 99. Private Globals in `PropertyFacts.ReadsHidden`
**Fact checked.** Player views show every Global holder value to every seat (`HiddenValues.HolderValueHidden` returns false for the
Global holder unless the property is a non-Public place, which cannot be read bare), so a Private Global is not hidden.
**Design (decided).** In a computed piece property (scope Pieces), a bare read of a Holders-scope property reads the Global holder, so it
is not hidden; a computed Global read so is followed at the Global holder (its Holders/Both names read the Global there). A property's own
verdict is never decided at the Global holder, even when only the Global holder keeps it (review I1, fail closed): holder(H, P) and holder
computed properties work it out at any holder, since kept-by is not enforced there, so its Private holder reads stay hidden. Both-scope and
holder computed properties are unchanged.

## 101. The reset line only when something was reset
**Problem.** Entering a phase with ResetAt properties logs one public System line naming all of them every time.
**Design (decided, with a leak guard).** The line names, in pack order, each such property that held a value (a property with a
ResetTo is always named, since which pieces get a value follows its applies-to);
none: no line (the command is still executed, as before, so history and undo are unchanged). A property whose values may be hidden from
some seat (not Public, or a piece property when pieces may hide: owned maps, Hideable/Obscurable traits) is named always, as before,
because "held a value" would tell another seat whether a hidden value existed. Older commands (non-empty text) replay unchanged.

## 102. `runs()` in a guest's guard
**Problem.** `runs()` on a piece the viewer cannot count runs for fails in a view (hidden data), but `FormulaMasking.GuardsOnHidden`
did not count it, so a guest's precondition waited for input instead of leaving it to the host.
**Design (decided).** `FormulaMasking.HiddenVariables` adds the entry `runs()` (`RunsCallInput`) when the formula calls `runs()` and the
view would refuse the count: no run piece, a piece the viewer cannot see, a piece of no side or of a side not held (the rule of
`RunIndex.Count` on a view). Then `runs()` counts as a hidden read in guards and derived bindings, so such a guard is the host's.

## Compatibility
No format change. Old packs load and save byte-identical; old saves replay (the reset command's old text is kept as it was).
