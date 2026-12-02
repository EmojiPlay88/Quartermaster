# B14 plan: keyed() holder by quoted name or id

1. Tests first (`tests/Quartermaster.Core.Tests/B14KeyedHolderTests.cs`, Rules validator test): quoted name with spaces, holder id
   (quoted and bare), old bare-name form, unknown holder error, non-literal argument error, Private holder hidden per seat (solo full
   state, own side, other side, guest view via PlayerView masking), validator accepts quoted/id and reports unknown.
2. `RulesPack.HolderByRef`; `ExprFacts.KeyedHolder`; use in `ExprFacts.KeyedReads`.
3. Evaluator keyed case accepts `TextLit`; `KeyedValues.Read` uses `HolderByRef`.
4. `RulesValidator.KeyedProblems` accepts `TextLit`, resolves with `HolderByRef`.
5. `PlayerView.KeyedReadHidden`, `FormulaMasking.AddKeyedHidden` use `HolderByRef`.
6. `WorkingLine` prints a quoted holder quoted.
7. Full test run, opus review, PR.
