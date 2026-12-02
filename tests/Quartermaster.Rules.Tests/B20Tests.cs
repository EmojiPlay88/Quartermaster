using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B20: alliance functions (77), alliance groups (76), asked side from a global (78), asking each unit's side (79). Invented data.</summary>
public class B20Tests
{
    private static RulesPack Base() => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p-str", Name = "Strength", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "p-lead", Name = "Lead", Scope = PropertyScope.Holders, Default = 1, Visibility = Visibility.Public },
            new PropertyDef { Id = "p-secret", Name = "Secret", Scope = PropertyScope.Holders, Default = 1, Visibility = Visibility.Private },
        },
        Sides = new()
        {
            new SideDef { Id = "north", Name = "Northern League", UnitFilter = "Strength > 0", AllianceId = "Upriver Pact" },
            new SideDef { Id = "hills", Name = "Hill Clans", UnitFilter = "Strength > 1", AllianceId = "upriver pact" },
            new SideDef { Id = "south", Name = "Southern Compact", UnitFilter = "Strength > 2" },
        },
        Phases = new() { new PhaseDef { Id = "ph-dawn", Name = "Dawn" }, new PhaseDef { Id = "ph-march", Name = "March", SideId = "north" } },
        Formulas = new() { new FormulaDef { Id = "f-roll", Name = "River roll", Text = "1" } },
    };

    private static IReadOnlyList<string> Messages(RulesPack p) => RulesValidator.Validate(p).Select(i => i.Message).ToList();

    // ---- 77 ----

    [Fact]
    public void Alliance_functions_parse_and_are_registered()
    {
        Assert.Contains("alliance", Evaluator.FunctionNames);
        Assert.Contains("phasealliance", Evaluator.FunctionNames);
        Parser.Parse("alliance() == phasealliance()");
        Assert.Throws<ParseError>(() => Parser.Parse("alliance(1)"));
    }

    [Fact]
    public void Alliance_text_is_canonical_or_the_side_id()
    {
        var p = Base();
        Assert.Equal("Upriver Pact", SideFacts.AllianceText(p, p.Sides[1]));
        Assert.Equal("south", SideFacts.AllianceText(p, p.Sides[2]));
        Assert.Equal("", SideFacts.AllianceText(p, null));
    }

    [Fact]
    public void Phase_condition_may_read_phasealliance_but_not_alliance()
    {
        var ok = Base() with { Phases = new() { new PhaseDef { Id = "ph-dawn", Name = "Dawn", Condition = "phasealliance() == \"Upriver Pact\"" } } };
        Assert.DoesNotContain(Messages(ok), m => m.Contains("Dawn") && m.Contains("condition"));
        var bad = Base() with { Phases = new() { new PhaseDef { Id = "ph-dawn", Name = "Dawn", Condition = "alliance() == \"Upriver Pact\"" } } };
        Assert.Contains(Messages(bad), m => m.Contains("Dawn") && m.Contains("alliance"));
    }

    [Fact]
    public void Side_unit_filter_may_not_use_alliance()
    {
        var p = Base();
        p.Sides[0] = p.Sides[0] with { UnitFilter = "alliance() == \"Upriver Pact\"" };
        Assert.Contains("Side \"Northern League\": unit filter may not use alliance()", Messages(p));
        p.Sides[0] = p.Sides[0] with { UnitFilter = "side() == \"x\"" };
        Assert.Contains("Side \"Northern League\": unit filter may not use side()", Messages(p));
    }

    // ---- 76 ----

    [Fact]
    public void Alliance_groups_list_shared_alliances_in_side_order()
    {
        var sides = new List<SideDef>
        {
            new() { Id = "a", Name = "A", AllianceId = "West" },
            new() { Id = "b", Name = "B" },
            new() { Id = "c", Name = "C", AllianceId = " east " },
            new() { Id = "d", Name = "D", AllianceId = "west" },
            new() { Id = "e", Name = "E", AllianceId = "East" },
            new() { Id = "f", Name = "F", AllianceId = "Lone" },
        };
        var groups = SideFacts.AllianceGroups(sides);
        Assert.Equal(2, groups.Count);
        Assert.Equal("West", groups[0].Name);
        Assert.Equal(new[] { 0, 3 }, groups[0].Indexes);
        Assert.Equal("east", groups[1].Name);
        Assert.Equal(new[] { 2, 4 }, groups[1].Indexes);
        Assert.Empty(SideFacts.AllianceGroups(new List<SideDef> { new() { Id = "x" } }));
    }
}
