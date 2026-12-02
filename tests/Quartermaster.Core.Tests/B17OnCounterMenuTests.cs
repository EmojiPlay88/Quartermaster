using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B17 #95: a formula offered on matching counters' menus whatever it binds (<see cref="FormulaDef.OnCounterMenu"/>).</summary>
public class B17OnCounterMenuTests
{
    private static RulesPack Pack()
    {
        var pack = EffectFx.Pack();
        pack.Properties.Add(new PropertyDef { Id = "fordp", Name = "Ford", Scope = PropertyScope.Holders, KeyedBy = "hex", Holders = new() { HolderDef.GlobalId }, Visibility = Visibility.Public });
        // Writes only a place value from the counter's hex; binds nothing on the counter.
        pack.Formulas.Add(new FormulaDef
        {
            Id = "f", Name = "Mark ford", Text = "1", OnCounterMenu = true, AppliesTo = "startsWith(name(), \"South\")",
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "fordp", Op = OutputOp.Set, Key = "hex()" } },
        });
        pack.Formulas.Add(new FormulaDef
        {
            Id = "g", Name = "Same without the flag", Text = "1", AppliesTo = "startsWith(name(), \"South\")",
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "fordp", Op = OutputOp.Set, Key = "\"H1\"" } },
        });
        return pack;
    }

    private static GameState State()
    {
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "South Barge");
        EffectFx.Add(s, "r1", "North Barge", x: 160);
        return s;
    }

    [Fact]
    public void Offered_on_matching_counters_without_a_binding()
    {
        var (pack, s) = (Pack(), State());
        Assert.Equal(new[] { "Mark ford" }, PieceFilter.FormulasFor(pack, s.Pieces["b1"], s, EffectFx.Model).Select(f => f.Name));
        Assert.Empty(PieceFilter.FormulasFor(pack, s.Pieces["r1"], s, EffectFx.Model));   // its applies-to still filters
    }

    [Fact]
    public void Run_from_the_menu_reads_the_counters_hex_and_name()
    {
        var (pack, s) = (Pack(), State());
        var runner = EffectFx.Runner(pack);
        var t = runner.Run(s, new RunRequest("f", "b1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Error);
        var o = Assert.Single(t.Outputs);
        Assert.Equal(PieceInfo.Location(s.Pieces["b1"], EffectFx.Model), o.ValueKey);
        Assert.Equal("b1", t.PieceId);
        // without a counter (a phase entry) it runs as before: hex() has no counter to read
        var none = runner.Run(s, new RunRequest("f", null, new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.NotNull(none.Error);
    }
}
