using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B15 (wishlist 86): hex() of a piece on a map but in no hex is "", so it can guard a filter; callers handed "" say so.
/// Invented Riverland data (<see cref="PlacesKit"/>).</summary>
public class B15HexNoZoneTests
{
    /// <summary>The Riverland state plus "Lost Raft" (Red) on the North map, outside every board's grid.</summary>
    private static GameState WithLost()
    {
        var s = PlacesKit.State();
        s.Pieces["lost"] = PlacesKit.Unit("lost", "Lost Raft", "Red", "North", new PointD(5000, 5000));
        return s;
    }

    private static FormulaTrace Eval(GameState s, string text, string? piece) => PlacesKit.Eval(s, text, piece);

    [Fact]
    public void Hex_of_a_piece_in_no_hex_is_empty_text()
    {
        var t = Eval(WithLost(), "hex()", "lost");
        Assert.True(t.Error == null, t.Error);
        Assert.Equal("", t.Result!.Value.Text);
        Assert.True(Eval(WithLost(), "hex() == \"\"", "lost").Result!.Value.IsTruthy);
        Assert.Equal("0412", Eval(WithLost(), "hex()", "r1").Result!.Value.Text);   // a piece in a hex is unchanged
    }

    [Fact]
    public void Hex_of_a_piece_on_an_unknown_map_still_errors()
    {
        var s = PlacesKit.State();
        s.Pieces["gone"] = PlacesKit.Unit("gone", "Ghost Raft", "Red", "No such map", new PointD(10, 10));
        Assert.Equal("Ghost Raft is not on a map", Eval(s, "hex()", "gone").Error);
    }

    [Fact]
    public void Hex_guards_an_aggregate_filter()
    {
        // Before: the lost raft's hex() failed the whole count. Now the guard leaves it out.
        var t = Eval(WithLost(), "countof(\"hex() != \\\"\\\" and marker(\\\"Side\\\") == \\\"Red\\\"\")", null);
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(2, t.Result!.Value.Number);   // r1 and s1
        Assert.True(PieceFilter.Matches("hex() == \"\"", WithLost().Pieces["lost"], WithLost(), PlacesKit.Model, PlacesKit.Pack()));
    }

    [Fact]
    public void Distance_with_an_empty_hex_says_so()
    {
        Assert.Equal("distance(): a hex name is empty (hex() is \"\" for a unit in no hex)", Eval(WithLost(), "distance(hex(), \"0303\")", "lost").Error);
        Assert.Equal("distance(): a hex name is empty (hex() is \"\" for a unit in no hex)", Eval(WithLost(), "distance(\"0303\", hex())", "lost").Error);
    }

    [Fact]
    public void Keyed_read_with_an_empty_hex_says_so()
    {
        var error = Eval(WithLost(), "keyed(FordDepth, hex())", "lost").Error;
        Assert.NotNull(error);
        Assert.Contains("the hex name is empty (hex() is \"\" for a unit in no hex)", error);
    }

    [Fact]
    public void Keyed_write_with_an_empty_hex_says_so_and_writes_nothing()
    {
        var pack = PlacesKit.Pack(new FormulaDef
        {
            Id = "f", Name = "Flood", Text = "4",
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "p-ford", Op = OutputOp.Set, Key = "hex()" } },
        });
        var s = WithLost();
        var t = PlacesKit.Run(s, pack, "lost");
        Assert.NotNull(t.Error);
        Assert.Contains("the hex name is empty (hex() is \"\" for a unit in no hex)", t.Error);
        Assert.Empty(t.Outputs);
    }
}

/// <summary>B16 (wishlist 90): a hex name built with concat() is read by keyed() and distance() as a literal one. Invented Riverland data.</summary>
public class B16ConcatHexTests
{
    [Fact]
    public void Built_name_reads_a_hex_keyed_value_and_measures()
    {
        var s = PlacesKit.State();
        var t = PlacesKit.Eval(s, "keyed(FordDepth, concat(\"0\", 4, 12))", "r1");
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(3, t.Result!.Value.Number);
        var d = PlacesKit.Eval(s, "distance(hex(), concat(\"0\", 4, 12))", "r1");
        Assert.True(d.Error == null, d.Error);
        Assert.Equal(0, d.Result!.Value.Number);
        Assert.Equal("keyed(FordDepth, concat(\"0\", 4, 12)) = 3", t.Working);
    }
}
