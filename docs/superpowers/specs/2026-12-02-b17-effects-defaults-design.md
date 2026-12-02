# B17: effects and defaults (wishlist 81, 82, 94, 95, 97)

Five engine items about effect outputs, menus and property defaults. Each is described generically; test data is invented.

## 81. A layer addressed when the module gives it no name
**Problem.** `SetLayer` and `layer()` find a layer only by its name, but a module may leave a layer's name blank (VASSAL shows such a
layer by its description), so no output or expression can set or read it.
**Design (decided).** The one text a layer reference already is (`FormulaOutput.Layer`, the quoted argument of `layer("...")`) is
resolved in three steps, the first that finds a layer wins:
1. a layer whose **name** equals the text (trimmed, case-insensitive), as today;
2. else a layer whose **description** (VASSAL's trait description, now read from the module) equals the text;
3. else, when the text is `#N` (N a whole number from 1), the **Nth layer** of the counter, counting Layer traits only, in the order
   VASSAL's piece editor lists the traits (top to bottom; a prototype's layers count where the prototype sits).
Why this shape rather than a separate `LayerDescription` field: one field keeps every place that takes a layer (the output, `layer()`,
the draw-filter check) unchanged, and because a name always wins, a reference that found a layer by name keeps its meaning: a layer
literally named `#1` or `Levels` is still found by its name first. `#` plus digits is never produced by the validator's own messages for a
named layer.
- Fallback (review M5): a reference that found **nothing** by name before (a missing value, so a filter or applies-to was false there) now
  finds a layer whose description is that text, so such a filter or applies-to may start matching counters with that description. When
  several layers of one counter share the description, the first in the type string (outermost, i.e. the editor's *last*) is used; `#N`
  counts in the editor's order.
- Messages and the working name the layer by its name, else its description, else `#N` (`Levels of Blue Fort = 2`).
- Validator: with the module, a SetLayer output's layer and every `layer("...")` of a formula that no counter of the module (palette
  entries, prototypes expanded) has is a warning: `output 2: no counter in the module has layer "Levels"` (named layers are checked the
  same way; a warning, so packs made for another module version still load). `#0` or `#x` is an error (`layer "#0" must be #1 or more`).
  The module's layers are gathered once per module.
- Workbench: the Layer column's hint names the three forms.

## 82. An effect output with its own condition (`When`)
**Problem.** Place, Remove, SetLayer and SetMask are unconditional, so a formula whose result decides whether a counter comes or goes
cannot carry them; a precondition would also refuse the value writes.
**Design (decided).** Optional `FormulaOutput.When` (text, omitted when null) on an effect output: Place, Remove, SetLayer, SetMask
and Reveal (a Write is refused by the validator: its value already follows the formula). It reads the formula's variables (as the run
bound them, before the run) and the new function `result()`, the formula's result, which exists only in an output's When. Order
(as built, review M2): a Place's When is worked out first, with the placement (before any write); every other effect's When is worked
out in output order, interleaved with the writes, just before that effect's own value. So when a When fails before a later write that
also fails, the run reports the When's error; a run that succeeds behaves the same either way. True (as an "Only when" reads it) does
the effect as today; false skips it. On a drawn counter an error in the When is the neutral `cannot act on one of the drawn counters`
(review M1).
- A skipped effect does nothing: no command, no value worked out (its value expression is never evaluated, so it cannot fail), and,
  for a skipped Place, the outputs on the placed counter do nothing either. It is logged as skipped: the run's working (the acting
  side's line, the dialog) gets the part `{action} {target}: skipped`, the target named as the acting player sees it (`Unknown piece`
  for a masked pick). On a draw's counters the condition is worked out per drawn counter and a skipped one leaves no part (as the
  draw's other parts).
- Hidden information: no new line goes to anyone. The target side's own lines appear only for an applied effect, as today; a skipped
  effect shows only as a part of the acting side's working, which is masked exactly as the rest of that working (the When is one of
  the formula's expressions, so a hidden variable, holder(), piece sum, keyed() or lookup() it reads masks the formula, B7/B11). The
  value of a skipped effect is never computed, so no level or mask state of a skipped change appears. Fully automatic phase start:
  the When never changes what a run asks (every variable it reads is asked, whatever it says, as a value expression's), so whether a
  unit is applied or queued cannot follow a hidden When (the B16 I1 leak cannot arise); the effect itself (a counter removed or not)
  shows only what the applied effect already shows.
- A run whose effects are all skipped and that writes nothing logs its working on its own line as a run with no outputs does.
- Validator: When only on an effect output; it must parse, name bound variables and known tables, `result()` only here (elsewhere
  `result() can only be used in an output's condition`); on a draw's counters it may not roll dice().
- Workbench: a "When" column after "Holder variable" (open for effect actions); changing the action to Write clears it.

## 94. Held defaults inside computed properties in a player's view
**Problem.** In a player's own view (an online guest, a hot-seat view), an unset Private property read inside a computed property's
expression has no Default, so the computed value is missing and the player's own dialog waits for the host.
**Design (decided).** A computed property evaluated on a piece in a player view reads an unset Private property as its Default when the
piece is not a masked placeholder and belongs to a side the view holds (`GameState.ViewSides`, allies included), as the full state
does: such a piece keeps every value in the view (PlayerView), so unset there is unset on the host. This is the B11 "held defaults"
rule of aggregate filters, applied to computed expressions. Pieces of other sides, of no side the view holds, placeholders and a read
inside a side's unit filter keep today's behaviour (missing, so the host decides).

## 95. A formula offered on counters' menus without binding them (`OnCounterMenu`)
**Problem.** A formula appears on a counter's menu only when it binds or writes that counter (a Unit binding or output, or a same-hex
Piece or Draw binding), so a formula that only writes a global or place value from the counter's hex must bind something on it.
**Design (decided).** Optional `FormulaDef.OnCounterMenu` (bool, omitted when false): the formula is offered under Calculate (and the
batch entries) on every counter its Applies to matches, whatever it binds. Run from a counter, the run has that counter as its piece:
`hex()`, `distance()`, `name()`, `marker()`, `layer()`, `side()`, `map()`, the hex aggregates and `runs()` read it, as for any formula
run on a counter. It does not make the formula need a counter: a run without one (a phase entry, the Formulas window) behaves as before.
- Every check that a formula applies to a counter (menu, batch rows, the host checking a guest's request) reads the one rule
  (`PieceFilter.FormulasFor`), so all follow. Existing formulas keep their menu presence (the flag is false for them).
- Validator: no binding is needed any more, so the workaround's unused or always-true binding is not needed and nothing warns about a
  formula with the flag and no bindings; a formula with the flag and no Applies to is offered on every counter: warning
  `is offered on every counter's menu; give it an applies-to`.
- Workbench: a check box "On counter menus" next to Applies to.

## 97. A starting value worked out when a condition first holds (`DefaultWhen`)
**Problem.** A starting value (`DefaultExpr`, or the Default) is seeded at game start, on load, on piece add and after each reset,
never when a condition later becomes true.
**Design (decided).** Optional `PropertyDef.DefaultWhen` (text, omitted when null) on a stored piece property. While it is false on a
piece (or cannot be worked out), the property is not seeded there (reads give the Default, `has()` is false); the first time it holds
on a piece with no value, the property's starting value (sheet value, else DefaultExpr, else Default) is worked out and stored, exactly as
seeding does (a `SeedLedger`, shown in the Ledger as "seeded"; seeding writes no log line, so none is added). A property with a
DefaultWhen and only a Default is seeded too (it stores its Default then).
- When it is checked: everywhere seeding runs today (game start, load, piece add, after a reset, after a rewind), and once at the end of
  every action (GameSession's action close: the outermost action scope, or a single command outside one). Why there: every state change
  that can make a condition true (a formula, a manual edit, a move, a phase step) is an action, and the end of the action is the one
  point after all of its commands; checking per command would seed in the middle of a run. The seed joins that action, so undo takes it
  back with the change that caused it and redo replays it as recorded.
- Determinism: the seed is an ordinary logged command, so replay of a save or a turn file applies the recorded values and never works
  out a condition again; the hook runs only in a live session (not for a guest, a viewer copy, a turn being replayed, or during redo).
- Cost: a pack without any DefaultWhen pays one scan of its property list per action; with one, only DefaultWhen properties are
  checked at action end, on pieces with no value.
- The condition is evaluated as a starting value is (the piece's own values, globals, tables, `name()`, `marker()`, `layer()`, `map()`;
  not dice(), holder(), runs(), piece sums, `hex()` or `distance()`): seeding is deterministic and never reads another side's values.
- Hidden information: a Public property whose DefaultWhen reads a value another side may not see would tell that side when it became
  true: validator warning `Property "{p}" is Public but its "default when" reads values another side may not see`.
- Validator: only on a stored piece property (not computed, not keyed, not holder-only); it must parse and name known properties. The
  computed properties it reads are followed (transitively): one that uses a function not available at seeding is an error
  `Property "{p}": "default when" reads computed property "{q}", which uses {fn}(); that is not available in a "default when" condition`.
- A condition that fails with a missing value is false, quietly (tried again after the next action); any other error is false with a
  "rules" warning once per property: `Property '{p}': the "default when" condition could not be worked out: {error}` (review I1).
- Workbench: a "Default when" column, last in the property grid (after "Resets to") so the older columns keep their places.

## Compatibility
`CurrentFormat` stays 4; the new fields (`FormulaOutput.When`, `FormulaDef.OnCounterMenu`, `PropertyDef.DefaultWhen`) are omitted when
null or false, so old packs load and save byte-identical (same bytes and SHA-256). Packs not using them run exactly as before; the only
behaviour change for an old pack is 94 (a guest's own computed values no longer wait on unset Private values of held pieces) and 81's
new warnings for layer names no counter of the module has. 81 also adds a fallback: a layer reference that found nothing by name may now
find a layer by its description (see 81, review M5).
