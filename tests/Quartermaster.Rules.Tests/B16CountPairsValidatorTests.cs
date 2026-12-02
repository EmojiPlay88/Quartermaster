using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B16 (wishlist 87): countpairs() parses as count() does, and the validator checks its roll.</summary>
public class B16CountPairsValidatorTests
{
    private static RulesPack Pack(string text, params VariableBinding[] bindings) => new()
    {
        Formulas = new() { new FormulaDef { Id = "f1", Name = "Refit", Text = text, Bindings = bindings.ToList() } },
    };

    private static VariableBinding Roll(string v, int count, string? countExpr = null) =>
        new() { Variable = v, Kind = BindingKind.Roll, DiceCount = count, DiceSides = 6, DiceCountExpr = countExpr };

    private static List<string> Errors(RulesPack p) =>
        RulesValidator.Validate(p, null, null).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void Parses_like_count()
    {
        Assert.Contains("countpairs", Evaluator.FunctionNames);
        Assert.Equal("countpairs needs a roll name", Assert.Throws<ParseError>(() => Parser.Parse("countpairs(1, 2, 3)")).Detail);
        Assert.Equal("'countpairs' takes 3 arguments, not 2", Assert.Throws<ParseError>(() => Parser.Parse("countpairs(R, 2)")).Detail);
        var e = Parser.Parse("countpairs(R, Lo, 7)");
        Assert.Equal(new[] { "R", "Lo" }, Parser.Variables(e));
        Assert.Equal("countpairs(R, 2, 7)", WorkingLine.Render(e, "countpairs(R, Lo, 7)", n => Value.Of(n == "Lo" ? 2 : 99)));
    }

    [Fact]
    public void Needs_a_roll_binding()
    {
        var p = Pack("countpairs(MP, 1, 6)", new VariableBinding { Variable = "MP", Kind = BindingKind.Input });
        Assert.Contains("Formula \"Refit\": countpairs() needs a roll binding, not MP", Errors(p));
    }

    [Fact]
    public void Fixed_odd_dice_count_is_an_error()
    {
        Assert.Contains("Formula \"Refit\": countpairs() needs an even number of dice, but roll R has 3", Errors(Pack("countpairs(R, 2, 12)", Roll("R", 3))));
        Assert.Empty(Errors(Pack("countpairs(R, 2, 12)", Roll("R", 4))));
        // a dice count expression is known only when the formula runs
        Assert.Empty(Errors(Pack("countpairs(R, 2, 12)", Roll("R", 3, "2 * 2"))));
        // no dice count set: one die, as the run reads it
        Assert.Contains("Formula \"Refit\": countpairs() needs an even number of dice, but roll R has 1",
            Errors(Pack("countpairs(R, 2, 12)", new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceSides = 6 })));
    }
}
