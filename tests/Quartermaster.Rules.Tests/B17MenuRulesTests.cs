using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B17 #95: <see cref="FormulaDef.OnCounterMenu"/> in the pack and the validator.</summary>
public class B17MenuRulesTests
{
    private static RulesPack Pack(FormulaDef? f = null)
    {
        var p = new RulesPack
        {
            Format = 4,
            Sides = new()
            {
                new SideDef { Id = "red", Name = "Northern League", UnitFilter = "startsWith(name(), \"North\")" },
                new SideDef { Id = "blue", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"South\")" },
            },
            Properties = new()
            {
                new PropertyDef { Id = "inplay", Name = "InPlay", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
                new PropertyDef { Id = "secret", Name = "Secret", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
                new PropertyDef { Id = "ford", Name = "Ford", Scope = PropertyScope.Holders, KeyedBy = "hex", Holders = new() { HolderDef.GlobalId }, Visibility = Visibility.Public },
            },
        };
        if (f != null) p.Formulas.Add(f);
        return p;
    }

    private static List<RulesIssue> Issues(RulesPack p) => RulesValidator.Validate(p, null, null).ToList();
    private static List<string> Of(RulesPack p, RulesIssueSeverity sev) => Issues(p).Where(i => i.Severity == sev).Select(i => i.Message).ToList();

    private static FormulaDef Mark(bool onMenu, string? appliesTo) => new()
    {
        Id = "f", Name = "Mark ford", Text = "1", OnCounterMenu = onMenu, AppliesTo = appliesTo,
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "ford", Op = OutputOp.Set, Key = "hex()" } },
    };

    // ---- 95 ----

    [Fact]
    public void Menu_formula_needs_no_binding()
    {
        Assert.Empty(Issues(Pack(Mark(true, "InPlay == 1"))));
    }

    [Fact]
    public void Menu_formula_without_applies_to_warns()
    {
        Assert.Contains("Formula \"Mark ford\": is offered on every counter's menu; give it an applies-to", Of(Pack(Mark(true, null)), RulesIssueSeverity.Warning));
        Assert.DoesNotContain(Issues(Pack(Mark(false, null))), i => i.Message.Contains("every counter's menu"));
    }

    [Fact]
    public void Menu_flag_round_trips_and_is_omitted_when_false()
    {
        var plain = JsonSerializer.Serialize(Pack(Mark(false, null)), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("onCounterMenu", plain);
        var set = JsonSerializer.Serialize(Pack(Mark(true, null)), RulesPackIo.JsonOptions);
        Assert.Contains("\"onCounterMenu\": true", set);
        Assert.True(JsonSerializer.Deserialize<RulesPack>(set, RulesPackIo.JsonOptions)!.Formulas[0].OnCounterMenu);
    }

    [Fact]
    public void Runs_of_a_menu_formula_are_counted_per_counter()
    {
        // a run from a counter's menu is recorded on that counter, so runs() of it is not a game-level value
        Assert.False(Quartermaster.Rules.Expr.ExprFacts.IsGameLevel(Quartermaster.Rules.Expr.Parser.Parse("runs(\"f\") > 0"), Pack(Mark(true, "InPlay == 1"))));
        Assert.True(Quartermaster.Rules.Expr.ExprFacts.IsGameLevel(Quartermaster.Rules.Expr.Parser.Parse("runs(\"f\") > 0"), Pack(Mark(false, null))));
    }
}
