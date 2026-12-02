using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B17 #97: <see cref="PropertyDef.DefaultWhen"/> in the pack and the validator.</summary>
public class B17DefaultWhenRulesTests
{
    private static RulesPack Pack(FormulaDef? f = null, params PropertyDef[] extra)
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
        p.Properties.AddRange(extra);
        if (f != null) p.Formulas.Add(f);
        return p;
    }

    private static List<RulesIssue> Issues(RulesPack p) => RulesValidator.Validate(p, null, null).ToList();
    private static List<string> Of(RulesPack p, RulesIssueSeverity sev) => Issues(p).Where(i => i.Severity == sev).Select(i => i.Message).ToList();

    private static PropertyDef Charted(string? when, Func<PropertyDef, PropertyDef>? edit = null)
    {
        var p = new PropertyDef { Id = "chart", Name = "Charted", Scope = PropertyScope.Pieces, Default = 2, DefaultWhen = when };
        return edit == null ? p : edit(p);
    }

    [Fact]
    public void Default_when_good()
    {
        Assert.Empty(Issues(Pack(null, Charted("InPlay == 1"))));
    }

    [Fact]
    public void Default_when_is_checked()
    {
        const string P = "Property \"Charted\": ";
        Assert.Contains(Of(Pack(null, Charted("InPlay ==")), RulesIssueSeverity.Error), m => m.StartsWith(P + "the \"default when\" condition does not parse", StringComparison.Ordinal));
        Assert.Contains(P + "\"default when\" refers to unknown property \"Nope\"", Of(Pack(null, Charted("Nope == 1")), RulesIssueSeverity.Error));
        Assert.Contains(P + "dice() is not available in a \"default when\" condition", Of(Pack(null, Charted("dice(1, 6) > 3")), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Charted\" has a \"default when\" condition but is computed",
            Of(Pack(null, Charted("InPlay == 1", p => p with { Expr = "InPlay" })), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Charted\" has a \"default when\" condition but is not a piece property",
            Of(Pack(null, Charted("InPlay == 1", p => p with { Scope = PropertyScope.Holders })), RulesIssueSeverity.Error));
        Assert.Contains("Property \"Charted\" has a \"default when\" condition but is keyed",
            Of(Pack(null, Charted("InPlay == 1", p => p with { KeyedBy = "turn" })), RulesIssueSeverity.Error));
    }

    [Fact]
    public void Public_default_when_over_hidden_values_warns()
    {
        var pub = Charted("Secret == 1", p => p with { Visibility = Visibility.Public });
        Assert.Contains("Property \"Charted\" is Public but its \"default when\" reads values another side may not see; other players learn when it holds",
            Of(Pack(null, pub), RulesIssueSeverity.Warning));
        Assert.DoesNotContain(Issues(Pack(null, Charted("Secret == 1"))), i => i.Message.Contains("default when\" reads values"));   // Private: no leak
    }

    [Fact]
    public void Default_when_round_trips_and_is_omitted_when_null()
    {
        var plain = JsonSerializer.Serialize(Pack(null, Charted(null)), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("defaultWhen", plain);
        var set = JsonSerializer.Serialize(Pack(null, Charted("InPlay == 1")), RulesPackIo.JsonOptions);
        Assert.Contains("\"defaultWhen\": \"InPlay == 1\"", set);
        var dir = Path.Combine(Path.GetTempPath(), "qm-b17d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "p.qmrules");
            RulesPackIo.Save(Pack(null, Charted("  ")), path);
            Assert.Null(RulesPackIo.Load(path).Properties.Single(p => p.Id == "chart").DefaultWhen);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Computed_properties_it_reads_are_followed()
    {
        // review I1: a computed property the condition reads is worked out at seeding too, where hex() and the piece sums are not available
        var inRange = new PropertyDef { Id = "range", Name = "InRange", Scope = PropertyScope.Pieces, Expr = "hex() == \"0612\"", Visibility = Visibility.Public };
        var near = new PropertyDef { Id = "near", Name = "Near", Scope = PropertyScope.Pieces, Expr = "InRange + countof(\"InPlay == 1\")", Visibility = Visibility.Public };
        var errors = Of(Pack(null, inRange, near, Charted("Near == 1")), RulesIssueSeverity.Error);
        Assert.Contains("Property \"Charted\": \"default when\" reads computed property \"Near\", which uses countof(); that is not available in a \"default when\" condition", errors);
        Assert.Contains("Property \"Charted\": \"default when\" reads computed property \"InRange\", which uses hex(); that is not available in a \"default when\" condition", errors);
        var fine = new PropertyDef { Id = "twice", Name = "Twice", Scope = PropertyScope.Pieces, Expr = "InPlay * 2", Visibility = Visibility.Public };
        Assert.Empty(Issues(Pack(null, fine, Charted("Twice == 2"))));
    }
}
