namespace Quartermaster.Rules.Tests;

/// <summary>B22 #107: holder(Holder, Prop) is allowed in a victory condition (not in a phase condition). Invented test data.</summary>
public class B22VictoryHolderRulesTests
{
    private static RulesPack Pack(string victory, string? phaseCondition = null) => new()
    {
        Id = "pk", Name = "Test Pack",
        Properties = new()
        {
            new PropertyDef { Id = "p-flag", Name = "WonAt", Scope = PropertyScope.Holders },
            new PropertyDef { Id = "p-str", Name = "Strength", Scope = PropertyScope.Pieces },
        },
        Holders = new() { new HolderDef { Id = "h-blue", Name = "BlueRecord" } },
        Sides = new() { new SideDef { Id = "blue", Name = "Blue" }, new SideDef { Id = "red", Name = "Red" } },
        Phases = new() { new PhaseDef { Id = "a", Name = "A", Condition = phaseCondition } },
        Victory = new() { new VictoryCondition { Id = "v1", Condition = victory, SideId = "blue" } },
    };

    private static List<string> Errs(RulesPack p) =>
        RulesValidator.Validate(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void Victory_condition_may_read_a_holder_value() =>
        Assert.Empty(Errs(Pack("holder(BlueRecord, WonAt) > 0")));

    [Fact]
    public void Victory_condition_holder_unknown_holder_is_reported() =>
        Assert.Contains("Victory condition 1: condition refers to unknown holder \"GreenRecord\"", Errs(Pack("holder(GreenRecord, WonAt) > 0")));

    [Fact]
    public void Victory_condition_holder_piece_property_is_reported() =>
        Assert.Contains("Victory condition 1: condition refers to \"Strength\", which is not a holder property", Errs(Pack("holder(BlueRecord, Strength) > 0")));

    [Fact]
    public void Phase_condition_still_refuses_holder() =>
        Assert.Contains("Phase \"A\": condition may not use holder()", Errs(Pack("WonAt > 0", "holder(BlueRecord, WonAt) > 0")));
}
