using Quartermaster.Core;
using Quartermaster.Rules;
using static Quartermaster.Core.Tests.RunnerFx;

namespace Quartermaster.Core.Tests;

/// <summary>B16 (wishlist 100): an Input read only by other bindings' expressions (not their "Only when"), every one of them skipped, is
/// "not used" and not asked. Invented data.</summary>
public class B16UnusedInputTests
{
    /// <summary>Text "if(Use == 1, Salvo, 0)" + extra; Salvo rolls N dice only when Use is 1; Use and N are Inputs.</summary>
    private static RulesPack Pack(string extra = "", params VariableBinding[] more) => new()
    {
        Format = 4,
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f", Name = "Salvo", Text = "if(Use == 1, Salvo, 0)" + extra,
                Bindings = new List<VariableBinding>
                {
                    new() { Variable = "Use", Kind = BindingKind.Input, Min = 0, Max = 1 },
                    new() { Variable = "N", Kind = BindingKind.Input, Min = 1, Max = 6 },
                    new() { Variable = "Salvo", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "N", When = "Use == 1" },
                }.Concat(more).ToList(),
            },
        },
    };

    private static FormulaTrace Run(RulesPack pack, Dictionary<string, string> typed, IReadOnlySet<string>? undecided = null) =>
        new FormulaRunner(pack, Model, (n, _) => Enumerable.Repeat(2, n).ToList())
            .Run(new GameState(), new RunRequest("f", null, typed, new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()) { UndecidedWhen = undecided });

    private static VariableState N(FormulaTrace t) => Assert.Single(t.Variables, v => v.Variable == "N");

    [Fact]
    public void An_input_read_only_by_a_skipped_binding_is_not_used()
    {
        var t = Run(Pack(), new() { ["Use"] = "0" });
        Assert.True(t.Error == null, t.Error);
        Assert.True(N(t).Skipped);
        Assert.Null(N(t).MissingReason);
        Assert.Equal(0, t.Result!.Value.Number);
    }

    [Fact]
    public void A_taken_reader_asks_it()
    {
        var t = Run(Pack(), new() { ["Use"] = "1" });
        Assert.False(N(t).Skipped);
        Assert.Equal("Waiting for input", N(t).MissingReason);
        var done = Run(Pack(), new() { ["Use"] = "1", ["N"] = "3" });
        Assert.Equal(6, done.Result!.Value.Number);
    }

    [Fact]
    public void An_undecided_reader_asks_it()
    {
        var t = Run(Pack(), new());
        Assert.False(N(t).Skipped);
        Assert.Equal("Waiting for input", N(t).MissingReason);
    }

    [Fact]
    public void Read_by_the_text_or_by_a_taken_binding_it_is_asked()
    {
        Assert.Equal("Waiting for input", N(Run(Pack(" + N * 0"), new() { ["Use"] = "0" })).MissingReason);
        var other = Run(Pack(" + Volley * 0", new VariableBinding { Variable = "Volley", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "N" }),
            new() { ["Use"] = "0" });
        Assert.Equal("Waiting for input", N(other).MissingReason);
    }

    [Fact]
    public void Read_by_an_only_when_it_is_asked()
    {
        var pack = Pack(" + if(Use == 1, 0, Spare)", new VariableBinding { Variable = "Spare", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, When = "N > 9" });
        var t = Run(pack, new() { ["Use"] = "0" });
        Assert.False(N(t).Skipped);
    }

    [Fact]
    public void A_reader_whose_condition_is_undecided_for_the_viewer_keeps_it_asked()
    {
        var t = Run(Pack(), new() { ["Use"] = "0" }, new HashSet<string> { "Salvo" });
        Assert.False(N(t).Skipped);
        Assert.Equal("Waiting for input", N(t).MissingReason);
    }

    [Fact]
    public void A_typed_value_for_an_unused_input_changes_nothing()
    {
        var t = Run(Pack(), new() { ["Use"] = "0", ["N"] = "4" });
        Assert.True(N(t).Skipped);
        Assert.Equal(0, t.Result!.Value.Number);
    }

    [Fact]
    public void An_unused_input_read_by_another_inputs_auto_value_is_resolved_not_an_error()
    {
        // X feeds only Salvo (skipped); Y feeds only Volley (waiting: Q not typed) and its auto value reads X.
        var pack = new RulesPack
        {
            Format = 4,
            Formulas = new()
            {
                new FormulaDef
                {
                    Id = "f", Name = "Two salvos", Text = "if(Use == 1, Salvo, 0) + if(Q > 0, Volley, 0)",
                    Bindings = new()
                    {
                        new() { Variable = "Use", Kind = BindingKind.Input, Min = 0, Max = 1 },
                        new() { Variable = "Q", Kind = BindingKind.Input, Min = 0, Max = 6 },
                        new() { Variable = "X", Kind = BindingKind.Input, Min = 1, Max = 6, AutoValue = "2" },
                        new() { Variable = "Y", Kind = BindingKind.Input, Min = 1, Max = 9, AutoValue = "X + 1" },
                        new() { Variable = "Salvo", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "X", When = "Use == 1" },
                        new() { Variable = "Volley", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "Y", When = "Q > 0" },
                    },
                },
            },
        };
        var t = new FormulaRunner(pack, Model, (n, _) => Enumerable.Repeat(2, n).ToList())
            .Run(new GameState(), new RunRequest("f", null, new Dictionary<string, string> { ["Use"] = "0" },
                new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>(), UseAutoValues: true));
        Assert.True(t.Error == null, t.Error);
        var y = Assert.Single(t.Variables, v => v.Variable == "Y");
        Assert.True(y.Value != null, y.MissingReason);
        Assert.Equal(3, y.Value!.Value.Number);
        Assert.Null(t.Result);   // Volley waits for Q
    }
}
