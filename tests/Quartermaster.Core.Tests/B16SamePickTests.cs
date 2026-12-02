using Quartermaster.Core;
using Quartermaster.Rules;
using static Quartermaster.Core.Tests.RunnerFx;

namespace Quartermaster.Core.Tests;

/// <summary>B16 (wishlist 80): a Piece binding with "same pick as" reads its own property of the counter another Piece binding picked:
/// one pick, several values. Invented Riverland data (PieceOutFx).</summary>
public class B16SamePickTests
{
    private static GameState Field()
    {
        var s = new GameState { GameId = "g" };
        PieceOutFx.Add(s, "b1", "South Guns", 5, x: 160, fuel: 1, secret: 9);
        PieceOutFx.Add(s, "r1", "North Rifles", 7, fuel: 3, secret: 4);
        return s;
    }

    private static string Rifles(GameState s) => $"North Rifles ({PieceOutFx.Loc(s, "r1")})";
    private static string Guns(GameState s) => $"South Guns ({PieceOutFx.Loc(s, "b1")})";

    private static VariableBinding Also(string variable, string property, string source = "T", string? when = null) =>
        new() { Variable = variable, Kind = BindingKind.Piece, Property = property, SamePickAs = source, When = when };

    private static FormulaDef F(string text, params VariableBinding[] extra) => new()
    {
        Id = "f", Name = "Supply", Text = text,
        Bindings = new List<VariableBinding> { PieceOutFx.Pick() }.Concat(extra).ToList(),
        Outputs = new(),
    };

    [Fact]
    public void One_pick_is_read_by_several_bindings()
    {
        var s = Field();
        var pack = PieceOutFx.Pack(F("T * 10 + Fu", Also("Fu", "fuel")));
        var t = PieceOutFx.Run(s, pack, null, PieceOutFx.Typed(Rifles(s)));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(73, t.Result!.Value.Number);
        var fu = Assert.Single(t.Variables, v => v.Variable == "Fu");
        Assert.True(fu.Auto);
        Assert.Equal("Fuel of North Rifles", fu.Source);
    }

    [Fact]
    public void The_source_is_asked_even_when_only_the_reader_is_in_the_text()
    {
        var s = Field();
        var pack = PieceOutFx.Pack(F("Fu", Also("Fu", "fuel")));
        var waiting = PieceOutFx.Run(s, pack, null);
        Assert.Equal("Waiting for input", Assert.Single(waiting.Variables, v => v.Variable == "T").MissingReason);
        Assert.Equal("Waiting for T", Assert.Single(waiting.Variables, v => v.Variable == "Fu").MissingReason);
        Assert.Null(waiting.Result);
        var t = PieceOutFx.Run(s, pack, null, PieceOutFx.Typed(Guns(s)));
        Assert.Equal(1, t.Result!.Value.Number);
    }

    [Fact]
    public void Typed_text_for_the_reader_is_ignored()
    {
        var s = Field();
        var pack = PieceOutFx.Pack(F("Fu", Also("Fu", "fuel")));
        var typed = new Dictionary<string, string> { ["T"] = Rifles(s), ["Fu"] = Guns(s) };
        var t = PieceOutFx.Run(s, pack, null, typed);
        Assert.Equal(3, t.Result!.Value.Number);
        var over = PieceOutFx.Runner(pack).Run(s, new RunRequest("f", null, PieceOutFx.Typed(Rifles(s)),
            new Dictionary<string, string> { ["Fu"] = "99" }, new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Equal(3, over.Result!.Value.Number);   // never an override: always the picked counter's value
    }

    [Fact]
    public void Skip_and_wait_follow_the_source()
    {
        var s = Field();
        var skipped = PieceOutFx.Pack(F("1", Also("Fu", "fuel")) is var f
            ? f with { Bindings = new() { PieceOutFx.Pick() with { When = "1 == 2" }, Also("Fu", "fuel") }, Outputs = new() { PieceOutFx.ToPiece("fuel", OutputOp.Add, "Fu", "1") } }
            : throw new InvalidOperationException());
        var t = PieceOutFx.Run(s, skipped, null);
        Assert.True(t.Error == null, t.Error);
        Assert.True(Assert.Single(t.Variables, v => v.Variable == "Fu").Skipped);
        Assert.Empty(t.Outputs);   // the output on the reader does nothing
        var waits = PieceOutFx.Pack(F("Fu") with
        {
            Bindings = new() { PieceOutFx.Pick() with { When = "N > 0" }, Also("Fu", "fuel"), new() { Variable = "N", Kind = BindingKind.Input } },
        });
        var w = PieceOutFx.Run(s, waits, null);
        Assert.True(w.Error == null, w.Error);
        Assert.True(Assert.Single(w.Variables, v => v.Variable == "Fu").Waiting);
    }

    [Fact]
    public void An_output_may_name_either_variable()
    {
        var s = Field();
        var f = F("Fu", Also("Fu", "fuel")) with { Outputs = new() { PieceOutFx.ToPiece("fuel", OutputOp.Add, "Fu", "2"), PieceOutFx.ToPiece("str", OutputOp.Subtract, "T", "1") } };
        var pack = PieceOutFx.Pack(f);
        var t = PieceOutFx.Run(s, pack, null, PieceOutFx.Typed(Rifles(s)));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(new[] { LedgerKey.Piece("r1"), LedgerKey.Piece("r1") }, t.Outputs.Select(o => o.Key));
        Assert.Equal(new[] { 5.0, 6.0 }, t.Outputs.Select(o => o.After));
    }

    [Fact]
    public void On_a_view_each_value_is_hidden_by_its_own_property()
    {
        var s = Field();
        var pack = PieceOutFx.Pack(F("T + Se", Also("Se", "secret")));
        var view = PlayerView.For(s, pack, Model, PieceOutFx.South);
        var t = PieceOutFx.Run(view, pack, "b1", PieceOutFx.Typed(Rifles(s)), PieceOutFx.South);
        Assert.Equal(7, Assert.Single(t.Variables, v => v.Variable == "T").Value!.Value.Number);
        Assert.Equal("Hidden from this player", Assert.Single(t.Variables, v => v.Variable == "Se").MissingReason);
        Assert.Null(t.Result);
        // the host works it out
        var host = PieceOutFx.Run(s, pack, "b1", PieceOutFx.Typed(Rifles(s)), PieceOutFx.South);
        Assert.Equal(11, host.Result!.Value.Number);
    }

    [Fact]
    public void A_source_that_does_not_pick_fails_the_run()
    {
        var s = Field();
        var pack = PieceOutFx.Pack(F("Fu", Also("Fu", "fuel", source: "Nope")));
        var t = PieceOutFx.Run(s, pack, null, PieceOutFx.Typed(Rifles(s)));
        Assert.Equal("Fu reads the pick of Nope, which is not a Piece binding that picks", t.Error);
    }
}
