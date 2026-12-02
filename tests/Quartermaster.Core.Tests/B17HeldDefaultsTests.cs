using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B17 #94: in a player's view, a computed property reads an unset Private value of a held piece as its Default, as the full state does.</summary>
public class B17HeldDefaultsTests
{
    private static ModuleModel Model => RunnerFx.Model;

    /// <summary>Sides red (North...) and blue (South...); Refitted is Private (Default 0), Strength Public (Default 2); Rating = Strength + Refitted * 10 (Public).</summary>
    private static RulesPack Pack() => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "red", Name = "Northern League", UnitFilter = "startsWith(name(), \"North\")" },
            new SideDef { Id = "blue", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"South\")" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "str", Name = "Strength", Scope = PropertyScope.Pieces, Default = 2, Visibility = Visibility.Public },
            new PropertyDef { Id = "refit", Name = "Refitted", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Private },
            new PropertyDef { Id = "rating", Name = "Rating", Scope = PropertyScope.Pieces, Expr = "Strength + Refitted * 10", Visibility = Visibility.Public },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f", Name = "Muster", Text = "R + 1",
                Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Unit, Property = "rating" } },
            },
        },
    };

    /// <summary>n1 "North Rifles" and s1 "South Rifles", neither with any stored value.</summary>
    private static GameState Full()
    {
        var s = new GameState { GameId = "g" };
        s.Pieces["n1"] = new PieceInstance { Id = "n1", TypeString = "piece;;;unit.svg;North Rifles", MapId = "Main Map", Pos = new PointD(60, 40), TraitStates = new() { "" } };
        s.Pieces["s1"] = new PieceInstance { Id = "s1", TypeString = "piece;;;unit.svg;South Rifles", MapId = "Main Map", Pos = new PointD(110, 40), TraitStates = new() { "" } };
        s.Players = new() { new PlayerDef("p1", "Ann", new[] { "red" }), new PlayerDef("p2", "Bo", new[] { "blue" }) };
        return s;
    }

    private static PropertyDef Rating(RulesPack p) => p.Properties.Single(x => x.Id == "rating");

    [Fact]
    public void Held_piece_reads_the_default_inside_a_computed_value()
    {
        var pack = Pack();
        var full = Full();
        Assert.Equal(2, PropertyValues.Get(full, pack, Model, LedgerKey.Piece("n1"), Rating(pack)));
        var view = PlayerView.For(full, pack, Model, new HashSet<string> { "red" });
        Assert.Equal(2, PropertyValues.Get(view, pack, Model, LedgerKey.Piece("n1"), Rating(pack)));
        // the player's own formula on the held piece no longer waits
        var runner = new FormulaRunner(pack, Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(view, new RunRequest("f", "n1", new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Error);
        Assert.Equal(3, t.Result!.Value.Number);
    }

    [Fact]
    public void Another_sides_piece_stays_hidden()
    {
        var pack = Pack();
        var view = PlayerView.For(Full(), pack, Model, new HashSet<string> { "red" });
        var ex = Assert.Throws<EvalError>(() => PropertyValues.Get(view, pack, Model, LedgerKey.Piece("s1"), Rating(pack)));
        Assert.True(ex.MissingValue);
    }

    [Fact]
    public void A_stored_value_still_wins()
    {
        var pack = Pack();
        var full = Full();
        full.Ledgers[LedgerKey.Piece("n1")] = new() { ["refit"] = 1 };
        var view = PlayerView.For(full, pack, Model, new HashSet<string> { "red" });
        Assert.Equal(12, PropertyValues.Get(view, pack, Model, LedgerKey.Piece("n1"), Rating(pack)));
    }
}
