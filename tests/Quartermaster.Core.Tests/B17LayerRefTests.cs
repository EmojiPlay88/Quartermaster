using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B17 #81: SetLayer and layer() address a layer with a blank name by its description or by "#N".</summary>
public class B17LayerRefTests
{
    /// <summary>An unnamed 3-level layer described "Ramparts" (not always active; level names Low, -, High).</summary>
    private const string Ramparts =
        "emb2;Activate;130;A;Up;130;U;Down;130;D;;;1;false;0;0;r1.png,r2.png,r3.png;Low,,High;true;;;;false;;1;1;false;;;;Ramparts";

    /// <summary>An unnamed 2-level layer with no description either.</summary>
    private const string Bare = "emb2;Activate;130;A;Up;130;U;Down;130;D;;;1;false;0;0;b1.png,b2.png;,;true;;;;false;;1;1;false";

    /// <summary>Outermost first: Bare, Ramparts, Flag. VASSAL's editor lists them innermost first: #1 Flag, #2 Ramparts, #3 Bare.</summary>
    private static GameState Fort(string ramparts = "", string bare = "")
    {
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "South Fort", traits: new[] { (Bare, bare), (Ramparts, ramparts), (EffectFx.Flag, "") });
        return s;
    }

    private static FormulaDef Fortify(string text, params FormulaOutput[] outputs) => EffectFx.F("Fortify", text, outputs) with { Bindings = new() };

    [Fact]
    public void SetLayer_by_description()
    {
        var s = Fort();
        var pack = EffectFx.Pack(Fortify("3", EffectFx.SetLayer("ramparts")));
        var t = EffectFx.Run(s, pack, "b1");
        Assert.Null(t.Error);
        Assert.Equal("3 = 3 → Ramparts of South Fort = High", t.Working);
        var cmds = EffectFx.Apply(s, pack, t);
        var set = Assert.Single(cmds.OfType<SetTraitState>());
        Assert.Equal(("b1", 1), (set.PieceId, set.StateIndex));
        Assert.Contains(cmds.OfType<AddLogLine>(), l => l.Text == "Fortify: Ramparts of South Fort = High");
    }

    [Fact]
    public void SetLayer_by_number_names_it_by_number()
    {
        var s = Fort();
        var pack = EffectFx.Pack(Fortify("2", EffectFx.SetLayer("#3")));
        var t = EffectFx.Run(s, pack, "b1");
        Assert.Null(t.Error);
        Assert.Equal("2 = 2 → #3 of South Fort = 2", t.Working);
        Assert.Equal(0, Assert.Single(t.Effects).TraitIndex);
        Assert.Equal("Layer \"#3\" has no level 5", EffectFx.Run(s, EffectFx.Pack(Fortify("5", EffectFx.SetLayer("#3"))), "b1").Error);
        Assert.Equal("South Fort has no layer \"#4\"", EffectFx.Run(s, EffectFx.Pack(Fortify("1", EffectFx.SetLayer("#4"))), "b1").Error);
    }

    [Fact]
    public void Layer_function_reads_by_description_and_number()
    {
        var s = Fort(ramparts: "2", bare: "1");
        var pack = EffectFx.Pack(Fortify("layer(\"Ramparts\") * 10 + layer(\"#3\")"));
        var t = EffectFx.Run(s, pack, "b1");
        Assert.Null(t.Error);
        Assert.Equal(21, t.Result!.Value.Number);
        Assert.True(PieceFilter.Matches("layer(\"#2\") == 2", s.Pieces["b1"], s, EffectFx.Model, pack));
    }

    [Fact]
    public void FindLayer_keeps_name_first()
    {
        var type = PieceInfo.TypeOf(Fort().Pieces["b1"]);
        Assert.Equal(2, PieceInfo.FindLayer(type, "Flag")!.Value.Index);
        Assert.Equal(1, PieceInfo.FindLayer(type, "Ramparts")!.Value.Index);
        Assert.Equal(2, PieceInfo.FindLayer(type, "#1")!.Value.Index);
    }
}
