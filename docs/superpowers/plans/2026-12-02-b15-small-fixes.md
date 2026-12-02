# B15 plan: small fixes

One commit per item (101 with 98: both change the reset line). Tests first, RED then GREEN; invented data only.

1. **84** `tests/Quartermaster.Core.Tests/B15RedactedFormulaIdTests.cs`: two formulas, another side's redacted lines carry the same neutral
   id; own lines keep the id; private dice stay hidden and paired; ledger history entry of a redacted line has no formula id or rule;
   full state unchanged. Then `PlayerView.Filter.Apply` / `FilterDice`, `Ledger.SourceLabel`.
2. **86** `tests/Quartermaster.Core.Tests/B15HexNoZoneTests.cs` (or the places tests' fixture): hex() "" outside every zone, filter guard
   works in an aggregate, distance("") and a hex key "" give clear errors. Then `KeyedValues.Hex`, `Distance`, `NormaliseKey`.
3. **99** `tests/Quartermaster.Rules.Tests/B15ReadsHiddenGlobalTests.cs`: computed piece property over a Private Global is not hidden; over
   a Private piece property is; over a computed Global reading a Private holder's value is; Both-scope stays hidden. Then `PropertyFacts`.
4. **102** `tests/Quartermaster.Render.Tests/B15RunsGuardTests.cs`: precondition with runs() on another side's piece is a guard for that
   viewer; on an own piece it is not; full view nothing. Then `FormulaMasking` (`RunsCallInput`, `ReadsHidden`).
5. **98 + 101** Rules: `ResetTo` field, normalise, validator; Core: `ResetProperties.Values`, reducer, `ResetPlan.Build` (names, values);
   Render: `PhaseController.ResetAtEntry` uses it; Desktop: "Resets to" column. Tests: pack round trip byte-identical without the field,
   validator, reset to number / own value / AppliesTo, warning on error, line names only held, hidden-may properties always named, no
   line when none, replay of an old command, Desktop column edit.
6. Self-review of the whole diff (leaks, old packs, silent values, perf); report.
