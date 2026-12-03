using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B22 #112: a Reveal output the owner states (Stated, StatedTo): pack JSON and validator. Invented test data.</summary>
public class B22StatedRevealRulesTests
{
    private static RulesPack Pack(params FormulaOutput[] outputs) => new()
    {
        Id = "pk", Name = "Test Pack",
        Properties = new() { new PropertyDef { Id = "grade", Name = "Grade", Scope = PropertyScope.Pieces, Visibility = Visibility.Private } },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f", Name = "Declare", Text = "1",
                Bindings = new() { new VariableBinding { Variable = "Told", Kind = BindingKind.Input, Min = 0, Max = 9 } },
                Outputs = outputs.ToList(),
            },
        },
    };

    private static FormulaOutput Reveal(string? stated = "Told", string? to = null, string? margin = "2") =>
        new() { Action = OutputAction.Reveal, Target = OutputTarget.Unit, Property = "grade", Margin = margin, Stated = stated, StatedTo = to };

    private static List<string> Errs(RulesPack p) =>
        RulesValidator.Validate(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void Stated_fields_omitted_when_null_and_round_trip()
    {
        var plain = JsonSerializer.Serialize(Reveal(stated: null), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("stated", plain, StringComparison.OrdinalIgnoreCase);
        var json = JsonSerializer.Serialize(Reveal(stated: "Told", to: "Told + 1"), RulesPackIo.JsonOptions);
        Assert.Contains("\"stated\"", json);
        Assert.Contains("\"statedTo\"", json);
        var back = JsonSerializer.Deserialize<FormulaOutput>(json, RulesPackIo.JsonOptions)!;
        Assert.Equal("Told", back.Stated);
        Assert.Equal("Told + 1", back.StatedTo);
    }

    [Fact]
    public void Stated_reveal_is_valid() => Assert.Empty(Errs(Pack(Reveal())));

    [Fact]
    public void Stated_on_a_write_is_an_error() =>
        Assert.Contains("Formula \"Declare\": output 1 states a value but does not reveal",
            Errs(Pack(new FormulaOutput { Target = OutputTarget.Unit, Property = "grade", Op = OutputOp.Set, Expr = "1", Stated = "Told" })));

    [Fact]
    public void Window_end_without_stated_value_is_an_error() =>
        Assert.Contains("Formula \"Declare\": output 1 has a window end but no stated value", Errs(Pack(Reveal(stated: null, to: "Told"))));

    [Fact]
    public void Stated_must_parse() =>
        Assert.Contains(Errs(Pack(Reveal(stated: "Told +"))), m => m.StartsWith("Formula \"Declare\": output 1 stated value ", StringComparison.Ordinal));

    // B22 review I2: a stated reveal's margin reads only what the owner surely sees (numbers, typed Inputs, plain Global values).
    private static RulesPack MarginPack(string margin, params VariableBinding[] extra)
    {
        var p = Pack(Reveal(margin: margin));
        var f = p.Formulas[0];
        return p with
        {
            Properties = p.Properties.Append(new PropertyDef { Id = "slack", Name = "Slack", Scope = PropertyScope.Holders, Holders = new() { "global" } }).ToList(),
            Formulas = new() { f with { Bindings = f.Bindings.Concat(extra).ToList() } },
        };
    }

    [Theory]
    [InlineData("2")]
    [InlineData("max(1, Told - 3)")]
    [InlineData("S + 1")]
    [InlineData("if(G == 1, 20, 2)")]   // the counter's own value: the runner checks in play that the stater sees it
    public void Stated_margin_over_numbers_inputs_global_and_own_values_is_valid(string margin) =>
        Assert.Empty(Errs(MarginPack(margin, new VariableBinding { Variable = "S", Kind = BindingKind.Global, Property = "slack" },
            new VariableBinding { Variable = "G", Kind = BindingKind.Unit, Property = "grade" })));

    [Theory]
    [InlineData("P")]           // a picked piece's value
    [InlineData("A")]           // an Input filled from it
    [InlineData("W")]           // a Unit value with an "Only when"
    [InlineData("countof(\"true\")")]   // an aggregate
    [InlineData("if(name() == \"x\", 1, 2)")]
    public void Stated_margin_reading_more_is_an_error(string margin) =>
        Assert.Contains("Formula \"Declare\": output 1 states a value, so its margin may read only numbers, typed Inputs, Global values and the counter's own values",
            Errs(MarginPack(margin,
                new VariableBinding { Variable = "P", Kind = BindingKind.Piece, Property = "grade", PieceFilter = "true" },
                new VariableBinding { Variable = "W", Kind = BindingKind.Unit, Property = "grade", When = "Told > 1" },
                new VariableBinding { Variable = "A", Kind = BindingKind.Input, AutoValue = "P" })));

    [Fact]
    public void Margin_of_an_unstated_reveal_is_not_limited() =>
        Assert.Empty(Errs(Pack(Reveal(stated: null, margin: "max(1, 2)"))));
}
