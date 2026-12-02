using Quartermaster.Core;
using Quartermaster.Rules;
using static Quartermaster.Core.Tests.RunnerFx;

namespace Quartermaster.Core.Tests;

/// <summary>B16 (wishlist 83): a Draw binding's weight from an expression worked out on each pool counter (WeightExpr). Invented Riverland
/// barges (<see cref="DrawFx"/>) with Private Boats 3, 1, 0, 2 and Away (Private) and Crates (Public) values.</summary>
public class B16DrawWeightTests
{
    private static RulesPack Pack(VariableBinding hits) =>
        DrawFx.Pack(DrawFx.Battery(hits)) is var p
            ? p with
            {
                Properties = p.Properties.Concat(new[]
                {
                    new PropertyDef { Id = "p-away", Name = "Away", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Private },
                    new PropertyDef { Id = "p-crates", Name = "Crates", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Public },
                }).ToList(),
            }
            : throw new InvalidOperationException();

    private static VariableBinding Hits(string expr) => DrawFx.Hits(weight: null) with { WeightExpr = expr };

    /// <summary>Away: b1 1, b2 2 (more than its boats), b4 0. Crates: b1 2, b4 1.</summary>
    private static GameState State()
    {
        var s = DrawFx.State();
        s.Ledgers[LedgerKey.Piece("b1")]["p-away"] = 1;
        s.Ledgers[LedgerKey.Piece("b2")]["p-away"] = 2;
        s.Ledgers[LedgerKey.Piece("b1")]["p-crates"] = 2;
        s.Ledgers[LedgerKey.Piece("b4")]["p-crates"] = 1;
        return s;
    }

    [Fact]
    public void Weight_expression_per_counter_and_zero_or_less_left_out()
    {
        // weights: b1 3-1 = 2, b2 1-2 = -1 (left out), b3 0 (left out), b4 2: members b1 b1 b4 b4
        var faces = new List<int>();
        var t = DrawFx.Run(State(), Pack(Hits("Boats - Away")), DrawFx.Request("10", dice: (k, n, sides) => { faces.Add(sides); return new[] { 1 }; }));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(4, t.Result!.Value.Number);
        Assert.Equal(new[] { 4, 3, 2, 1 }, faces);
        Assert.Equal(new[] { ("b1", 2), ("b4", 2) }, DrawFx.Split(t));
    }

    [Fact]
    public void Weight_not_whole_or_over_1000_fails()
    {
        Assert.Equal("The weight of SC 1 Barge must be a whole number from 0 to 1000 to draw from",
            DrawFx.Run(State(), Pack(Hits("Boats / 2")), DrawFx.Request()).Error);
        Assert.Equal("The weight of SC 1 Barge must be a whole number from 0 to 1000 to draw from",
            DrawFx.Run(State(), Pack(Hits("Boats * 1000")), DrawFx.Request()).Error);
        Assert.Equal("The weight of SC 1 Barge must be a whole number from 0 to 1000 to draw from",
            DrawFx.Run(State(), Pack(Hits("name()")), DrawFx.Request()).Error);
    }

    [Fact]
    public void Missing_value_is_no_member()
    {
        // no counter has the marker: every weight is a missing value, so the pool is empty
        var t = DrawFx.Run(State(), Pack(Hits("marker(\"Crew\")")), DrawFx.Request("3"));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(0, t.Result!.Value.Number);
    }

    [Fact]
    public void Weight_property_and_expression_together_fail()
    {
        var t = DrawFx.Run(State(), Pack(DrawFx.Hits() with { WeightExpr = "Boats" }), DrawFx.Request());
        Assert.Equal("Hits has both a weight property and a weight expression", t.Error);
    }

    [Fact]
    public void On_a_view_a_hidden_weight_expression_is_hidden_and_a_public_one_draws()
    {
        var s = State();
        DrawFx.Players(s);
        var hidden = Pack(Hits("Boats - Away"));
        var north = DrawFx.Run(PlayerView.For(s, hidden, Model, DrawFx.North), hidden, DrawFx.Request(pins: DrawFx.Pins(1, 1, 1)));
        Assert.True(north.Error == null, north.Error);
        Assert.Equal("Hidden from this player", Assert.Single(north.Variables, v => v.Variable == "Hits").MissingReason);
        Assert.Empty(north.Draws);
        // a Public weight expression (and an output on a Public value) draws on the other side's view
        var open = Pack(Hits("Crates")) is var o
            ? o with { Formulas = new() { o.Formulas[0] with { Outputs = new() { DrawFx.Losses() with { Property = "p-crates" } } } } }
            : throw new InvalidOperationException();
        var shown = DrawFx.Run(PlayerView.For(s, open, Model, DrawFx.North), open, DrawFx.Request(pins: DrawFx.Pins(1, 1, 1)));
        Assert.True(shown.Error == null, shown.Error);
        Assert.Equal(new[] { ("b1", 2), ("b4", 1) }, DrawFx.Split(shown));
    }
}
