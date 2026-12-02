# B16 plan: formula and binding items

One commit per item. Tests first, RED then GREEN; invented data only.

1. **90** `tests/Quartermaster.Rules.Tests/B16ConcatTests.cs`: parse/eval (text, whole numbers, error on fraction/bool), working,
   distance() with a built name, validator constant checks; Core test that a built name reads a hex-keyed value. Then Parser arity,
   Evaluator, validator `ConcatProblems`, wiki Formula Reference.
2. **87** `tests/Quartermaster.Rules.Tests/B16CountPairsTests.cs` + Core runner tests: pairs counted, typed dice, single typed sum
   error, odd count runtime and validator errors, working text. Then Parser, Evaluator, `IEvalContext.DiceOf(name, fn)`, WorkingLine,
   validator, wiki.
3. **83** `VariableBinding.WeightExpr`; Core `B16DrawWeightTests` (expression weight, <= 0 excluded, non-whole error, both set error,
   player view hidden); Rules validator + pack round trip; Render masking (`DrawBindingsHidden`); Desktop Weight column. Wiki.
4. **80** `VariableBinding.SamePickAs`; Core runner tests (one pick read twice, skip/wait follow source, output on either variable,
   view hiding per property); Rules validator + Used + round trip; Render: dialog (no pick box), masking per property, host ignores a
   guest's typed text for it, batch typed columns; Desktop "Same pick as" column. Wiki.
5. **100** Core runner tests (Input fed only by a skipped Table is skipped; taken reader asks; When reader asks; waiting reader asks;
   `UndecidedWhen` keeps it asked); Render: dialog shows "not used", masked viewer's shown run keeps it asked, MissingInputs lists it
   only when needed. Wiki.
6. Self-review of the whole diff (leaks, old packs byte-identical, silent values, perf); report.
