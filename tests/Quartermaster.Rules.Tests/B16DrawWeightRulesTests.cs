using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B16 (wishlist 83): a Draw binding's weight expression in the pack, the validator and the static masking rule (invented data).</summary>
public class B16DrawWeightRulesTests
{
    private static RulesPack Base(VariableBinding hits) => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p-boats", Name = "Boats", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            new PropertyDef { Id = "p-away", Name = "Away", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "p-crates", Name = "Crates", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
        },
        Sides = new() { new SideDef { Id = "north", Name = "Northern League" }, new SideDef { Id = "south", Name = "Southern Compact" } },
        Formulas = new() { Battery(hits) },
    };

    private static FormulaDef Battery(VariableBinding hits) => new()
    {
        Id = "f1", Name = "Battery", Text = "Shots + Hits",
        Bindings = new() { new VariableBinding { Variable = "Shots", Kind = BindingKind.Input }, hits },
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Piece, PieceVariable = "Hits", Property = "p-crates", Op = OutputOp.Subtract, Expr = "Hits" } },
    };

    private static VariableBinding Hits(string? weightExpr, string? property = null) =>
        new() { Variable = "Hits", Kind = BindingKind.Draw, Property = property, DrawCount = "Shots", WeightExpr = weightExpr };

    private static List<RulesIssue> Issues(RulesPack p) => RulesValidator.Validate(p, null, null).ToList();
    private static List<string> Errors(RulesPack p) => Issues(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();
    private static List<string> Warnings(RulesPack p) => Issues(p).Where(i => i.Severity == RulesIssueSeverity.Warning).Select(i => i.Message).ToList();

    [Fact]
    public void A_good_weight_expression_has_no_error() => Assert.Empty(Errors(Base(Hits("Crates - Away"))));

    [Fact]
    public void Validator_checks_the_weight_expression()
    {
        const string F = "Formula \"Battery\": ";
        Assert.Contains(F + "variable \"Hits\" has a weight property and a weight expression; remove one", Errors(Base(Hits("Crates", "p-boats"))));
        Assert.Contains(F + "variable \"Hits\" weight expression refers to unknown property \"Nope\"", Errors(Base(Hits("Nope - 1"))));
        Assert.Contains(F + "variable \"Hits\" weight expression cannot use dice()", Errors(Base(Hits("dice(1, 6)"))));
        Assert.Contains(Errors(Base(Hits("Crates -"))), e => e.StartsWith(F + "variable \"Hits\" weight expression does not parse", StringComparison.Ordinal));
        var input = Base(Hits(null)) with
        {
            Formulas = new() { Battery(Hits(null)) with { Bindings = new() { new VariableBinding { Variable = "Shots", Kind = BindingKind.Input, WeightExpr = "1" }, Hits(null) } } },
        };
        Assert.Contains(F + "variable \"Shots\" has a weight expression but is not a Draw binding", Errors(input));
    }

    [Fact]
    public void A_weight_expression_over_hidden_values_warns_and_masks()
    {
        Assert.Contains(Warnings(Base(Hits("Boats - Away"))), w => w.Contains("its draw weight reads values another side may not see", StringComparison.Ordinal));
        Assert.DoesNotContain(Warnings(Base(Hits("Crates - Away"))), w => w.Contains("draw weight", StringComparison.Ordinal));
        var hidden = Base(Hits("Boats - Away"));
        Assert.Equal(new[] { "Hits" }, FormulaVariables.DrawBindingsHidden(hidden, hidden.Formulas[0], false));
        var open = Base(Hits("Crates - Away"));
        Assert.Empty(FormulaVariables.DrawBindingsHidden(open, open.Formulas[0], false));
        Assert.Equal(new[] { "Hits" }, FormulaVariables.DrawBindingsHidden(open, open.Formulas[0], true));
        var broken = Base(Hits("Crates -"));
        Assert.Equal(new[] { "Hits" }, FormulaVariables.DrawBindingsHidden(broken, broken.Formulas[0], false));   // fail closed
    }

    [Fact]
    public void Pack_json_omits_a_null_weight_expression_and_keeps_a_set_one()
    {
        var plain = JsonSerializer.Serialize(Hits(null, "p-boats"), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("weightExpr", plain, StringComparison.OrdinalIgnoreCase);
        var set = JsonSerializer.Serialize(Hits("Crates - Away"), RulesPackIo.JsonOptions);
        Assert.Contains("\"weightExpr\": \"Crates - Away\"", set);
        var dir = Path.Combine(Path.GetTempPath(), "qm-b16w-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "w.qrules");
            RulesPackIo.Save(Base(Hits("Crates - Away")), path);
            Assert.Equal("Crates - Away", RulesPackIo.Load(path).Formulas[0].Bindings[1].WeightExpr);
            RulesPackIo.Save(Base(Hits("  ")), path);
            Assert.Null(RulesPackIo.Load(path).Formulas[0].Bindings[1].WeightExpr);   // blank is stored as null
        }
        finally { Directory.Delete(dir, true); }
    }
}
