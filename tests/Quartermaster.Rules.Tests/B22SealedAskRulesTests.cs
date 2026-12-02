using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B22 #108: a formula asked as a sealed question on demand (SealedAsk, SealedSides): pack JSON and validator. Invented data.</summary>
public class B22SealedAskRulesTests
{
    private static FormulaDef Ask(bool sealedAsk = true, List<string>? sides = null, params VariableBinding[] extra) => new()
    {
        Id = "f", Name = "Ask", Text = "bid", SealedAsk = sealedAsk, SealedSides = sides,
        Bindings = new[] { new VariableBinding { Variable = "bid", Kind = BindingKind.Input, Min = 0, Max = 9 } }.Concat(extra).ToList(),
    };

    private static RulesPack Pack(FormulaDef f) => new()
    {
        Id = "pk", Name = "Test Pack",
        Sides = new()
        {
            new SideDef { Id = "red", Name = "Red", AllianceId = "a1" },
            new SideDef { Id = "blue", Name = "Blue" },
            new SideDef { Id = "green", Name = "Green", AllianceId = "a1" },
        },
        Properties = new() { new PropertyDef { Id = "grade", Name = "Grade", Scope = PropertyScope.Pieces } },
        Formulas = new() { f },
    };

    private static List<string> Issues(RulesPack p, RulesIssueSeverity sev) =>
        RulesValidator.Validate(p).Where(i => i.Severity == sev).Select(i => i.Message).ToList();

    [Fact]
    public void Fields_omitted_when_default_and_round_trip()
    {
        var plain = JsonSerializer.Serialize(Ask(sealedAsk: false), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("sealed", plain, StringComparison.OrdinalIgnoreCase);
        var json = JsonSerializer.Serialize(Ask(sides: new() { "green" }), RulesPackIo.JsonOptions);
        Assert.Contains("\"sealedAsk\"", json);
        Assert.Contains("\"sealedSides\"", json);
        var back = JsonSerializer.Deserialize<FormulaDef>(json, RulesPackIo.JsonOptions)!;
        Assert.True(back.SealedAsk);
        Assert.Equal(new[] { "green" }, back.SealedSides);
    }

    [Fact]
    public void Sealed_question_is_valid() =>
        Assert.Empty(Issues(Pack(Ask(sides: new() { "green" })), RulesIssueSeverity.Error));

    [Fact]
    public void Dice_pick_and_draw_are_errors()
    {
        Assert.Contains("Formula \"Ask\": is a sealed question, but rolls dice",
            Issues(Pack(Ask(extra: new VariableBinding { Variable = "d", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6 })), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Ask\": is a sealed question, but rolls dice",
            Issues(Pack(Ask() with { Text = "bid + dice(1, 6)" }), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Ask\": is a sealed question, but picks a piece",
            Issues(Pack(Ask(extra: new VariableBinding { Variable = "p", Kind = BindingKind.Piece, Property = "grade" })), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Ask\": is a sealed question, but draws at random",
            Issues(Pack(Ask(extra: new VariableBinding { Variable = "p", Kind = BindingKind.Draw })), RulesIssueSeverity.Error));
    }

    [Fact]
    public void Asks_for_nothing_warns() =>
        Assert.Contains("Formula \"Ask\": is a sealed question, but asks for nothing",
            Issues(Pack(Ask() with { Text = "1", Bindings = new() }), RulesIssueSeverity.Warning));

    [Fact]
    public void Sealed_sides_are_checked()
    {
        Assert.Contains("Formula \"Ask\": sealed side \"grey\" does not exist", Issues(Pack(Ask(sides: new() { "grey" })), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Ask\": sealed sides list two sides of alliance \"a1\"",
            Issues(Pack(Ask(sides: new() { "red", "green" })), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Ask\": lists sealed sides but is not a sealed question",
            Issues(Pack(Ask(sealedAsk: false, sides: new() { "red" })), RulesIssueSeverity.Error));
    }
}
