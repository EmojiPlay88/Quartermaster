using System.Text.Json;
using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B17 #82: an effect output's "When" and result() in the pack, the language and the validator (invented data).</summary>
public class B17EffectWhenRulesTests
{
    private const string F = "Formula \"Strike\": ";

    private static RulesPack Pack(params FormulaOutput[] outputs) => new()
    {
        Properties = new() { new PropertyDef { Id = "str", Name = "Strength", Scope = PropertyScope.Pieces, Visibility = Visibility.Public } },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f1", Name = "Strike", Text = "S - 1",
                Bindings = new() { new VariableBinding { Variable = "S", Kind = BindingKind.Unit, Property = "str" }, new VariableBinding { Variable = "Go", Kind = BindingKind.Input } },
                Outputs = outputs.ToList(),
            },
        },
    };

    private static FormulaOutput Remove(string? when) => new() { Action = OutputAction.Remove, Target = OutputTarget.Unit, When = when };

    private static List<RulesIssue> Issues(RulesPack p) => RulesValidator.Validate(p, null, null).ToList();
    private static List<string> Errors(RulesPack p) => Issues(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void A_good_condition_has_no_error()
    {
        var p = Pack(Remove("result() == 0 and Go == 1"));
        Assert.Empty(Errors(p));
        Assert.DoesNotContain(Issues(p), i => i.Message.Contains("\"Go\" is bound but not used"));   // the condition uses it
    }

    [Fact]
    public void Only_effects_take_a_condition()
    {
        var write = new FormulaOutput { Target = OutputTarget.Unit, Property = "str", Op = OutputOp.Set, When = "result() > 0" };
        Assert.Contains(F + "output 1 has a condition (When) but writes a value; only Place, Remove, SetLayer, SetMask and Reveal outputs take one",
            Errors(Pack(write)));
        foreach (var a in new[] { OutputAction.Place, OutputAction.SetLayer, OutputAction.SetMask, OutputAction.Reveal })
            Assert.DoesNotContain(Errors(Pack(new FormulaOutput { Action = a, Target = OutputTarget.Unit, When = "result() > 0" })),
                m => m.Contains("condition (When)"));
    }

    [Fact]
    public void Condition_is_checked_like_any_expression()
    {
        Assert.Contains(F + "variable \"Nope\" has no binding", Errors(Pack(Remove("Nope > 1"))));
        Assert.Contains(Errors(Pack(Remove("result( ==="))), m => m.StartsWith(F + "output 1 condition", StringComparison.Ordinal));
        Assert.Contains(Errors(Pack(Remove("lookup(Nowhere, 1) > 0"))), m => m.Contains("Nowhere"));
    }

    [Fact]
    public void Result_only_in_a_condition()
    {
        const string tail = "result() can only be used in an output's condition";
        var text = Pack() with { Formulas = new() { Pack().Formulas[0] with { Text = "result() + 1" } } };
        Assert.Contains(F + tail, Errors(text));
        var value = Pack(new FormulaOutput { Action = OutputAction.SetLayer, Target = OutputTarget.Unit, Layer = "Levels", Expr = "result()" });
        Assert.Contains(F + tail, Errors(value));
        var filter = Pack() with { Properties = new() { Pack().Properties[0] with { AppliesTo = "result() > 1" } } };
        Assert.Contains(Errors(filter), m => m.EndsWith(tail, StringComparison.Ordinal));
        Assert.Empty(Errors(Pack(Remove("result() > 1"))));
    }

    [Fact]
    public void Result_is_a_language_function()
    {
        Assert.Contains("result", Evaluator.FunctionNames);
        Assert.Throws<ParseError>(() => Parser.Parse("result(1)"));
    }

    [Fact]
    public void Condition_variables_are_used()
    {
        var f = Pack(Remove("Go == 1")).Formulas[0];
        Assert.Contains("Go", FormulaVariables.Used(f));
        Assert.Contains("Go == 1", FormulaVariables.OutputSources(f));
    }

    [Fact]
    public void Pack_json_omits_a_null_condition_and_blank_loads_null()
    {
        var plain = JsonSerializer.Serialize(Pack(Remove(null)), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("\"when\"", plain);
        var set = JsonSerializer.Serialize(Pack(Remove("result() == 0")), RulesPackIo.JsonOptions);
        Assert.Contains("\"when\": \"result() == 0\"", set);
        var dir = Path.Combine(Path.GetTempPath(), "qm-b17w-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "p.qmrules");
            RulesPackIo.Save(Pack(Remove("  ")), path);
            Assert.Null(RulesPackIo.Load(path).Formulas[0].Outputs[0].When);
        }
        finally { Directory.Delete(dir, true); }
    }
}
