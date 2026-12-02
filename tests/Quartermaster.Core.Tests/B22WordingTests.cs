using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B22 #105: a binding's "Only when" is decided as soon as its known parts decide it (three-valued and/or/not), and a skipped binding is
/// written "{Var} (not used)" in the working, never "?". Invented test data.
/// </summary>
public class B22WordingTests
{
    private static RulesPack Pack(string when, string text = "D1 + X") => new()
    {
        Format = 4,
        Properties = new() { new PropertyDef { Id = "p", Name = "Grade", Scope = PropertyScope.Holders, Default = 1 } },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f", Name = "Test volley", Text = text,
                Bindings = new()
                {
                    new VariableBinding { Variable = "X", Kind = BindingKind.Input, Min = 0, Max = 9 },
                    new VariableBinding { Variable = "D1", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6 },
                    new VariableBinding { Variable = "D2", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, When = when },
                },
            },
        },
    };

    private static FormulaTrace Run(RulesPack pack, string? x, int d1)
    {
        var typed = x == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["X"] = x };
        var rolls = new Dictionary<string, IReadOnlyList<int>> { ["D1"] = new[] { d1 }, ["D2"] = new[] { 5 } };
        return new FormulaRunner(pack, RunnerFx.Model, (n, _) => Enumerable.Repeat(1, n).ToList())
            .Run(new GameState(), new RunRequest("f", null, typed, new Dictionary<string, string>(), rolls));
    }

    private static VariableState D2(FormulaTrace t) => t.Variables.Single(v => v.Variable == "D2");

    [Theory]
    [InlineData("X > 2 and D1 >= 4", 2, true)]      // the known part is false: not used, whatever X is
    [InlineData("not (X > 2 or D1 < 4)", 2, true)]
    [InlineData("X > 2 or D1 >= 4", 5, false)]       // the known part is true: used
    [InlineData("X > 2 and D1 >= 4", 5, false)]      // still undecided: waits for X
    public void Only_when_decided_by_its_known_part(string when, int d1, bool skipped)
    {
        var t = Run(Pack(when, "D1 + X + D2"), null, d1);
        Assert.Equal(skipped, D2(t).Skipped);
        if (!skipped && when.Contains("and")) Assert.True(D2(t).Waiting);
    }

    [Fact]
    public void Decided_condition_is_the_same_once_everything_is_known()
    {
        foreach (var (x, d1) in new[] { ("1", 2), ("3", 2), ("1", 5), ("3", 5) })
        {
            var t = Run(Pack("X > 2 and D1 >= 4", "D1 + X + if(D1 >= 4 and X > 2, D2, 0)"), x, d1);
            Assert.Equal(!(int.Parse(x) > 2 && d1 >= 4), D2(t).Skipped);
            Assert.Null(t.Error);
        }
    }

    [Fact]
    public void Error_on_the_unknown_side_never_fails_a_decided_condition()
    {
        // The left side waits for X; the right side fails (an unknown table); before B22 the run waited, it still does.
        var t = Run(Pack("X > 2 and lookup(Nowhere, 1) > 0", "D1 + X"), null, 2);
        Assert.Null(t.Error);
    }

    [Fact]
    public void Skipped_binding_is_named_in_the_working()
    {
        var t = Run(Pack("D1 >= 4", "if(D1 >= 4, D1 + D2, D1) + X"), "1", 2);
        Assert.True(D2(t).Skipped);
        Assert.Null(t.Error);
        Assert.Contains("D2 (not used)", t.Working);
        Assert.DoesNotContain("?", t.Working);
    }
}
