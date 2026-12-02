using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Rules.Tests;

/// <summary>B17 #81: a layer reference (SetLayer's layer, layer("...")) is checked against the module's counters: name, description or #N.</summary>
public class B17LayerValidatorTests
{
    /// <summary>An unnamed layer described "Ramparts" (kept in the prototype "Walls").</summary>
    private const string Ramparts =
        "emb2;Activate;130;A;Up;130;U;Down;130;D;;;1;false;0;0;r1.png,r2.png;Low,High;true;;;;false;;1;1;false;;;;Ramparts";
    private const string Flag = "emb2;;130;;Up;130;U;Down;130;D;;;1;false;0;0;f1.png,f2.png;,;true;Flag;;;false;;1;1;true";

    private static readonly Lazy<ModuleModel> Fx = new(() =>
    {
        var fort = PieceTypeParser.EncodeState(new[] { Flag, "prototype;Walls", "piece;;;unit.svg;Test Fort" });
        var xml = FixtureModule.MinimalBuildFile()
            .Replace("<VASSAL.build.module.PrototypeDefinition name=\"Proto\">",
                $"<VASSAL.build.module.PrototypeDefinition name=\"Walls\">+/null/{Ramparts}/null</VASSAL.build.module.PrototypeDefinition>" +
                "<VASSAL.build.module.PrototypeDefinition name=\"Proto\">")
            .Replace("</VASSAL.build.widget.ListWidget>",
                $"<VASSAL.build.widget.PieceSlot entryName=\"Test Fort\" gpid=\"7\" height=\"32\" width=\"32\">+/null/{fort}/null</VASSAL.build.widget.PieceSlot></VASSAL.build.widget.ListWidget>");
        using var fx = new FixtureModule().WithBuildFile(xml).AddImage("board.png", 200, 100).AddSvg("unit.svg");
        using var arch = VmodArchive.Open(fx.Build());
        return ModuleModelBuilder.Build(arch, new DiagnosticLog());
    });

    private static RulesPack Pack(string text, params FormulaOutput[] outputs) => new()
    {
        Format = 4,
        Formulas = new() { new FormulaDef { Id = "f1", Name = "Fortify", Text = text, Outputs = outputs.ToList() } },
    };

    private static FormulaOutput SetLayer(string layer) => new() { Action = OutputAction.SetLayer, Target = OutputTarget.Unit, Layer = layer, Expr = "1" };

    private static List<RulesIssue> Run(RulesPack p, ModuleModel? m) => RulesValidator.Validate(p, null, null, m).ToList();

    private static List<string> Messages(RulesPack p, RulesIssueSeverity sev, ModuleModel? m = null) =>
        Run(p, m ?? Fx.Value).Where(i => i.Severity == sev).Select(i => i.Message).ToList();

    [Fact]
    public void Known_layers_pass()
    {
        foreach (var name in new[] { "Flag", " ramparts ", "#1", "#2" })
        {
            var issues = Run(Pack("1", SetLayer(name)), Fx.Value);
            Assert.DoesNotContain(issues, i => i.Message.Contains("layer", StringComparison.OrdinalIgnoreCase));
        }
        Assert.DoesNotContain(Run(Pack("layer(\"Ramparts\") + layer(\"#2\")"), Fx.Value), i => i.Message.Contains("layer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Unknown_layers_warn()
    {
        Assert.Contains("Formula \"Fortify\": output 1: no counter in the module has layer \"Moat\"", Messages(Pack("1", SetLayer("Moat")), RulesIssueSeverity.Warning));
        Assert.Contains("Formula \"Fortify\": output 1: no counter in the module has layer \"#3\"", Messages(Pack("1", SetLayer("#3")), RulesIssueSeverity.Warning));
        Assert.Contains("Formula \"Fortify\": layer(\"Moat\"): no counter in the module has layer \"Moat\"",
            Messages(Pack("layer(\"Moat\")"), RulesIssueSeverity.Warning));
    }

    [Fact]
    public void Number_zero_is_an_error()
    {
        Assert.Contains("Formula \"Fortify\": output 1: layer \"#0\" must be #1 or more", Messages(Pack("1", SetLayer("#0")), RulesIssueSeverity.Error));
        Assert.Contains("Formula \"Fortify\": layer \"#0\" must be #1 or more", Run(Pack("layer(\"#0\")"), null).Select(i => i.Message));
    }

    [Fact]
    public void Without_module_nothing_is_checked()
    {
        Assert.DoesNotContain(Run(Pack("layer(\"Moat\")", SetLayer("Moat")), null), i => i.Message.Contains("no counter in the module"));
    }
}
