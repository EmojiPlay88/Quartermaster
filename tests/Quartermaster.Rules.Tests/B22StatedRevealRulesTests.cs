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
}
