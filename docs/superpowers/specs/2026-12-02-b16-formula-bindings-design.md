# B16: formula and binding items (wishlist 80, 83, 87, 90, 100)

Five engine items about bindings and the expression language. Each is described generically; test data is invented.

## 90. Text from parts: `concat()`
**Problem.** `distance()` and `keyed()` take hex names, but a formula can only produce one from `hex()` or a literal, so a name built
from an Input or a table cell (a map letter, a column, a row) cannot be measured.
**Design (decided).** A function `concat(a, b, ...)` (one or more arguments) joins its arguments as text. `+` keeps its meaning (numbers
only): making `+` join text would turn today's clear error ("'+' needs numbers, got text") into a silent text value when an Input is
typed as text, so a function is the safer shape. Each argument is text (as it is) or a number written as a whole number
(`4` gives "4", `-2` "-2"); a number that is not whole, or true/false, is an error (`concat() joins text and whole numbers, got ...`):
no rounding ever makes a name silently wrong. The result is text, so it works wherever text works: `distance(hex(), concat("Map ", L, C, R))`,
a keyed() key, a hex-keyed output key, `==` (case-insensitive, as all text). Leading zeros are the author's (`if(C < 10, concat("0", C), concat(C))`).
- Validator: an argument with a constant value (a literal or a calculation on literals) that is true/false or not whole is an error;
  a constant concat() given to distance() or as a hex key is checked against the boards, as a literal is.
- The working shows the call with its arguments worked out, as other functions.
- A hex-valued map-pick Input is out of scope.

## 87. Pairs of dice: `countpairs()`
**Problem.** `count(D, lo, hi)` counts single dice; a rule reading the sum of two dice per item needs one run per item.
**Design (decided).** `countpairs(D, lo, hi)`: D is a Roll binding (as count()); its dice are taken in pairs in roll order (1+2, 3+4, ...)
and the pairs whose sum is from lo to hi are counted. Mirrors count(): the roll name is not worked out in the working
(`countpairs(D, 3, 7)`); typed physical dice are read the same way (each die typed, separated by spaces; a single typed number is a
sum, which countpairs cannot split: `countpairs() needs each die of D: type them separated by spaces`); the roll may have a dice count
expression. An odd number of dice is an error: the validator reports it when the dice count is fixed (`countpairs() needs an even
number of dice, but roll D has 3`), the run when the count is worked out (`countpairs() needs an even number of dice; D has 3`).
`countpairs() needs a roll binding, not X` as count().

## 83. A Draw weight from an expression (`WeightExpr`)
**Problem.** A Draw draws one member per weight unit of a stored property; some pools are a difference of two values (for example
members not currently away: `Planes - Aloft`), which no property stores.
**Design (decided).** Optional `VariableBinding.WeightExpr` (Draw only; text, omitted from the pack JSON when null). It is worked out on
each pool counter as a unit filter reads that counter (its own values, Global values, tables, marker(), name() ...; dice() is not
available). A value of 0 or less leaves the counter out; a value above 0 must be a whole number up to 1000, else the run fails as a
weight property does (`The weight of {counter} must be a whole number from 0 to 1000 to draw from`); a missing value (a computed
property that does not apply, no such marker) is 0. The stored-property weight is unchanged; a binding with both a weight property and
a weight expression is an error (validator, and the run refuses it).
- Masking: the weight expression reads each counter's values, so it is judged by the B7 filter test (`FilterMayHide`): one that may read
  data a viewer cannot see (a property that is not Public, holder(), an aggregate, a hidden lookup or keyed() read) masks the Draw box
  and the formula exactly as a non-Public weight property does (`FormulaVariables.DrawBindingsHidden`), and on a player view the draw
  is missing (hidden) before any counter is read. Static (pack only), so host and guest agree.
- Validator: WeightExpr only on a Draw; it must parse, name known properties and tables, and not call dice(); with two or more sides,
  a weight expression that may read hidden values warns as a hidden draw filter does.
- Workbench: a "Weight" column (Draw only) after "Draw count"; setting it clears the weight property, and choosing a weight property
  clears it.

## 80. One pick read by several bindings (`SamePickAs`)
**Problem.** A Piece binding names one property of the picked counter, so reading several values of one counter needs one pick per
value (the player picks the same counter several times).
**Design (decided).** Optional `VariableBinding.SamePickAs` (Piece only; text, omitted when null): the name of another Piece binding of
the formula. Such a binding does not pick: it reads its own Property of the counter that binding picked. Picked once (one box, one
candidate list, one label sent by a guest), listed once; each extra value is its own variable (`Stores`, `Ammo`), shown as an automatic
box "Stores of Blue Dump". Why this shape rather than `Dump.Ammo`: the expression language has no dotted names, and a binding per
value keeps every existing rule about a Piece-binding read (masking by its property, the working, overrides, labels) without change.
- Runner: the binding resolves its source first: a source skipped by its "Only when" skips it too; a source waiting makes it wait;
  until the source is picked it is missing (`Waiting for {source}`), never asked. On a player view a masked counter, and a non-Public
  value of a side the view was not made for, are hidden exactly as for a direct Piece read. An output may name either variable as its
  target piece: both act on the one pick.
- Masking: a SamePickAs binding is a Piece binding, so `PieceBindingsHidden` judges it by its own property (not Public: hidden; when
  the viewer's view may lack pieces or values: hidden), exactly as a direct Piece read of that property. Its box is never a pick box:
  a guest's typed text or pick for it is ignored by the host (only picks and Inputs are taken).
- Writes: outputs already name their own property of a picked counter, so writing several values of one pick needs no change.
- Validator: SamePickAs only on a Piece binding; it names another Piece binding of the formula that picks (not itself, not a binding
  that itself reads another pick); a SamePickAs binding has no "which pieces" filter and no "same hex" (the source's are used).
- Workbench: a "Same pick as" column (Piece only) listing the formula's other picking Piece variables.
- `FormulaVariables.Used` counts the source as used by its readers.

## 100. Inputs that feed only skipped bindings are not asked
**Problem.** A binding with a false "Only when" is skipped, but an Input read only by its row/column (or dice count, draw count)
expression is still asked.
**Design (decided).** In a run, an Input that the formula text, precondition and outputs do not read, and that is read only by other
bindings' expressions other than their "Only when" (a Table's row/column, a Roll's dice count, a Draw's draw count), is "not used"
(skipped, as a false "Only when") when every one of those readers is skipped. An Input read by anything taken, by a reader whose
condition is not decided yet (waiting), or by an "Only when" condition stays asked. Because the dialog, the batch rows and the
All rows line, the missing-input dialog (Semi-automatic), and the host running a guest's intent all read the runner's variable
states, all of them follow. Applies to Inputs only (a Roll or a pick read only by skipped bindings behaves as before).
- Leak guard: a reader whose "Only when" reads data hidden from the viewer (`FormulaMasking.GuardsOnHidden`) does not make its Input
  "not used" in the run the viewer is shown (`RunRequest.UndecidedWhen`, set by the dialog's shown run and the missing-input dialog),
  so whether a box is asked never tells whether a hidden condition holds. A guest's own view leaves such a condition undecided anyway.

## Compatibility
`CurrentFormat` stays 4; the new fields are omitted when null, so old packs load and save byte-identical (same bytes and SHA-256).
Formulas not using the new fields or functions run exactly as before (the 100 rule only changes runs where an Input was asked although
every reader was skipped).
