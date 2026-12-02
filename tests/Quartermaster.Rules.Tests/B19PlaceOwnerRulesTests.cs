using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B19 #91: <see cref="PropertyDef.PlaceSideId"/> in the pack, the former-id map and the validator. Invented data.</summary>
public class B19PlaceOwnerRulesTests
{
    private static RulesPack Pack(params PropertyDef[] extra)
    {
        var p = new RulesPack
        {
            Format = 4,
            Sides = new()
            {
                new SideDef { Id = "red", Name = "Northern League", UnitFilter = "startsWith(name(), \"North\")", FormerIds = new() { "old-red" } },
                new SideDef { Id = "blue", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"South\")" },
            },
        };
        p.Properties.AddRange(extra);
        return p;
    }

    private static PropertyDef Snags(string? side, Visibility vis = Visibility.Private, string? keyedBy = "hex") => new()
    {
        Id = "snags", Name = "Snags", Scope = PropertyScope.Holders, KeyedBy = keyedBy, Holders = new() { HolderDef.GlobalId },
        Visibility = vis, PlaceSideId = side,
    };

    private static List<RulesIssue> Issues(RulesPack p) => RulesValidator.Validate(p, null, null).ToList();
    private static List<string> Of(RulesPack p, RulesIssueSeverity sev) => Issues(p).Where(i => i.Severity == sev).Select(i => i.Message).ToList();

    [Fact]
    public void Owned_private_place_is_clean()
    {
        Assert.Empty(Issues(Pack(Snags("red"))));
        Assert.Empty(Issues(Pack(Snags(null))));
    }

    [Fact]
    public void Owner_is_checked()
    {
        Assert.Contains("Property \"Snags\" is owned by side \"green\", which does not exist", Of(Pack(Snags("green")), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Snags\" has an owning side but is not a place (keyed by hex)",
            Of(Pack(Snags("red", keyedBy: "turn")), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Snags\" has an owning side but is not a place (keyed by hex)",
            Of(Pack(Snags("red", keyedBy: null)), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Snags\" is Public, so every player sees it; its owning side hides nothing",
            Of(Pack(Snags("red", Visibility.Public)), RulesIssueSeverity.Warning));
    }

    [Fact]
    public void Owner_round_trips_and_is_omitted_when_null()
    {
        var plain = JsonSerializer.Serialize(Pack(Snags(null)), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("placeSide", plain);
        var set = JsonSerializer.Serialize(Pack(Snags("red")), RulesPackIo.JsonOptions);
        Assert.Contains("\"placeSideId\": \"red\"", set);
        Assert.Equal("red", RulesPackIo.FromBytes(RulesPackIo.ToBytes(Pack(Snags("red")))).Properties.Single().PlaceSideId);
        // blank becomes null on load, and an old pack's bytes and hash do not change
        Assert.Null(RulesPackIo.FromBytes(RulesPackIo.ToBytes(Pack(Snags("  ")))).Properties.Single().PlaceSideId);
        var old = Pack(Snags(null));
        Assert.Equal(RulesPackIo.ToBytes(old), RulesPackIo.ToBytes(RulesPackIo.FromBytes(RulesPackIo.ToBytes(old))));
        Assert.Equal(RulesPackIo.ComputeSha256(old), RulesPackIo.ComputeSha256(RulesPackIo.FromBytes(RulesPackIo.ToBytes(old))));
    }

    [Fact]
    public void Former_side_id_is_mapped()
    {
        var mapped = SideFacts.MapReferences(Pack(Snags("old-red")));
        Assert.Equal("red", mapped.Properties.Single().PlaceSideId);
        var same = Pack(Snags("red"));
        Assert.Same(same, SideFacts.MapReferences(same));
    }

    [Fact]
    public void Group_secret_roll_with_only_when_and_count_expression_warns()
    {
        FormulaDef F(bool group, bool secret, string? countExpr, string? when) => new()
        {
            Id = "f-fog", Name = "Fog crossing", Text = "Second", GroupRoll = group, PrivateRolls = secret,
            Bindings = new() { new VariableBinding { Variable = "Second", Kind = BindingKind.Roll, DiceCount = 2, DiceSides = 6, DiceCountExpr = countExpr, When = when } },
        };
        const string text = "Formula \"Fog crossing\": roll \"Second\" has an \"Only when\" and a count expression; rolled once per group and secret, a unit that skips it cannot keep the group's die, so the number of dice lines other sides see can show which way it went";
        Assert.Contains(text, Of(Pack() with { Formulas = new() { F(true, true, "1 + 1", "1 > 0") } }, RulesIssueSeverity.Warning));
        foreach (var ok in new[] { F(true, true, null, "1 > 0"), F(false, true, "1 + 1", "1 > 0"), F(true, false, "1 + 1", "1 > 0"), F(true, true, "1 + 1", null) })
            Assert.DoesNotContain(text, Issues(Pack() with { Formulas = new() { ok } }).Select(i => i.Message));
    }
}
