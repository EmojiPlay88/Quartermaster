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

    // ---- 78 / 79: asked side from a global, each unit's own side ----

    private static RulesPack WithEntry(StartEntry e, string phaseId = "ph-dawn", bool end = false)
    {
        var p = Base();
        return p with { Phases = p.Phases.Select(ph => ph.Id != phaseId ? ph : end ? ph with { OnEnd = new() { e } } : ph with { OnStart = new() { e } }).ToList() };
    }

    [Fact]
    public void New_entry_fields_are_omitted_when_unset_and_round_trip()
    {
        var plain = System.Text.Json.JsonSerializer.Serialize(new StartEntry { FormulaId = "f-roll" }, RulesPackIo.JsonOptions);
        Assert.DoesNotContain("askSideFrom", plain);
        Assert.DoesNotContain("askOwner", plain);
        var e = new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" };
        var json = System.Text.Json.JsonSerializer.Serialize(e, RulesPackIo.JsonOptions);
        Assert.Contains("\"askSideFrom\": \"p-lead\"", json);
        Assert.Equal(e, System.Text.Json.JsonSerializer.Deserialize<StartEntry>(json, RulesPackIo.JsonOptions));
        var o = new StartEntry { FormulaId = "f-roll", ForEach = ForEachMode.Units, AskOwner = true };
        var ojson = System.Text.Json.JsonSerializer.Serialize(o, RulesPackIo.JsonOptions);
        Assert.Contains("\"askOwner\": true", ojson);
        Assert.Equal(o, System.Text.Json.JsonSerializer.Deserialize<StartEntry>(ojson, RulesPackIo.JsonOptions));
    }

    [Fact]
    public void Blank_ask_side_from_loads_as_null()
    {
        var p = WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "  " });
        var back = RulesPackIo.FromBytes(RulesPackIo.ToBytes(p));
        Assert.Null(back.Phases[0].OnStart[0].AskSideFrom);
    }

    [Fact]
    public void Ask_side_from_global_is_valid_in_a_sideless_once_entry()
    {
        // (an alliance pack: the only note is the Labels warning, tested below)
        static IEnumerable<string> Errors(RulesPack p) => RulesValidator.Validate(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message);
        Assert.DoesNotContain(Errors(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" })), m => m.Contains("Dawn") && m.Contains("entry 1"));
        Assert.DoesNotContain(Errors(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" }, end: true)), m => m.Contains("Dawn") && m.Contains("entry 1"));
        Assert.DoesNotContain(Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" })), m => m.Contains("Dawn") && m.Contains("entry 1") && !m.Contains("Labels table"));
    }

    [Fact]
    public void Ask_side_from_reports_its_problems()
    {
        Assert.Contains("Phase \"Dawn\": start entry 1 asks the side given by \"p-none\", which is not a global property",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-none" })));
        Assert.Contains("Phase \"Dawn\": start entry 1 asks the side given by \"p-str\", which is not a global property",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-str" })));
        Assert.Contains("Phase \"Dawn\": start entry 1 asks a side in more than one way; keep one",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead", AskSideId = "north" })));
        Assert.Contains("Phase \"Dawn\": start entry 1 asks a side, so it must run once, not for each unit",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead", ForEach = ForEachMode.Units })));
        Assert.Contains("Phase \"March\": start entry 1 asks a side, but only a phase without a side may ask one",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" }, "ph-march")));
        Assert.Contains("Phase \"Dawn\": start entry 1 is sealed, so it asks every side; leave Asks side empty",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead", Sealed = true })));
        var hidden = RulesValidator.Validate(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-secret" }));
        Assert.Contains(hidden, i => i.Severity == RulesIssueSeverity.Warning
            && i.Message == "Phase \"Dawn\": start entry 1 asks the side given by \"Secret\", which is not Public: every player learns its value from who is asked");
    }

    [Fact]
    public void Ask_owner_is_valid_in_a_sideless_per_unit_entry_and_reports_its_problems()
    {
        var ok = Messages(WithEntry(new StartEntry { FormulaId = "f-roll", ForEach = ForEachMode.Units, AskOwner = true }, end: true));
        Assert.DoesNotContain(ok, m => m.Contains("Dawn") && m.Contains("entry 1"));
        Assert.Contains("Phase \"Dawn\": end entry 1 asks each unit's side, so it must run for each unit",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", AskOwner = true }, end: true)));
        Assert.Contains("Phase \"March\": end entry 1 asks a side, but only a phase without a side may ask one",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", ForEach = ForEachMode.Units, AskOwner = true }, "ph-march", end: true)));
        Assert.Contains("Phase \"Dawn\": end entry 1 asks a side in more than one way; keep one",
            Messages(WithEntry(new StartEntry { FormulaId = "f-roll", ForEach = ForEachMode.Units, AskOwner = true, AskSideId = "north" }, end: true)));
    }

    [Fact]
    public void Ask_owner_warns_when_its_filter_reads_hidden_values()
    {
        var p = Base() with { Properties = Base().Properties.Append(new PropertyDef { Id = "p-hid", Name = "Hidden", Scope = PropertyScope.Pieces, Visibility = Visibility.Private }).ToList() };
        var entry = new StartEntry { FormulaId = "f-roll", ForEach = ForEachMode.Units, AskOwner = true, UnitFilter = "Hidden > 1" };
        var withEntry = p with { Phases = p.Phases.Select(ph => ph.Id == "ph-dawn" ? ph with { OnEnd = new() { entry } } : ph).ToList() };
        const string text = "Phase \"Dawn\": end entry 1 asks each unit's side, but its filter reads values another side may not see: every player learns which sides have units it picks";
        Assert.Contains(RulesValidator.Validate(withEntry), i => i.Severity == RulesIssueSeverity.Warning && i.Message == text);
        var open = withEntry with { Phases = withEntry.Phases.Select(ph => ph.Id == "ph-dawn" ? ph with { OnEnd = new() { entry with { UnitFilter = "Strength > 1" } } } : ph).ToList() };
        Assert.DoesNotContain(Messages(open), m => m == text);
    }

    [Fact]
    public void Ask_side_from_warns_on_positions_in_an_alliance_pack_and_on_labels_naming_no_side()
    {
        const string pos = "Phase \"Dawn\": start entry 1 asks the side given by \"Lead\" by its place in the Sides list; give it a Labels table naming the sides, so adding or moving sides keeps the same side";
        var plain = RulesValidator.Validate(WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" }));
        Assert.Contains(plain, i => i.Severity == RulesIssueSeverity.Warning && i.Message == pos);
        var noAlliance = WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" });
        noAlliance = noAlliance with { Sides = noAlliance.Sides.Select(s => s with { AllianceId = null }).ToList() };
        Assert.DoesNotContain(Messages(noAlliance), m => m == pos);
        var labelled = WithEntry(new StartEntry { FormulaId = "f-roll", AskSideFrom = "p-lead" });
        labelled = labelled with
        {
            Properties = labelled.Properties.Select(p => p.Id == "p-lead" ? p with { Labels = "t-lead" } : p).ToList(),
            Tables = new() { new TableDef { Id = "t-lead", Name = "Leads", Kind = TableKind.OneD, RowKeys = new() { "1", "2" }, ColumnKeys = new() { "Value" }, Cells = new() { new() { "north" }, new() { "Nobody" } } } },
        };
        var msgs = Messages(labelled);
        Assert.DoesNotContain(msgs, m => m == pos);
        Assert.Contains("Phase \"Dawn\": start entry 1 asks the side given by \"Lead\", whose label \"Nobody\" names no side", msgs);
    }
}
