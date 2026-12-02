# B14: keyed() names a holder by quoted name or id (wishlist 93)

## Problem
`keyed(Property, key, Holder)` takes the holder only as a bare identifier, matched against the holder's display name. A holder whose
name has spaces or punctuation ("North Dry Dock: Spares") cannot be named, so its keyed values cannot be read.

## Design
- The third argument may be a bare identifier (as before) **or** a quoted text literal.
- Both forms resolve the same way, through one new lookup `RulesPack.HolderByRef(text)`: the holder whose display name matches
  (case-insensitive, as `HolderByName`), else the holder whose id is exactly the text. Name first keeps every existing pack's meaning;
  the id fallback only turns a former "No holder named" error into a read.
- The argument must still be a literal: any other expression is "keyed() needs a holder name" (runtime and validator).
- One accessor `ExprFacts.KeyedHolder(Expr)` gives the holder text of either form. Every keyed() consumer goes through it and through
  `HolderByRef`: the evaluator, `KeyedValues.Read`, `ExprFacts.KeyedReads` (validator, player-view masking in `PlayerView` and
  `FormulaMasking`), and the working line (a quoted holder is printed quoted).
- Visibility is unchanged: the resolved holder id goes through the same `HiddenInView` / `ValueHidden` / `holderHidden` checks, so a
  Private holder value stays hidden from a seat not holding the holder's side, in reads and in formula masking, and an unknown holder
  still fails closed.
- Unknown holder error stays `No holder named '<text>'` (runtime) / `refers to unknown holder "<text>"` (validator).

## Not done
A `Key` expression on Holder bindings (optional part of 93): it touches the binding model, the Workbench grid, masking and the runner's
input path. The quoted form covers the waiting cases; the binding stays a later item.

## Compatibility
No schema change. Old packs and saves are untouched; the bare form resolves exactly as before when a name matches.
