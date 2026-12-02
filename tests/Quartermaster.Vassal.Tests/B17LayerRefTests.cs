using Quartermaster.Vassal;

namespace Quartermaster.Vassal.Tests;

/// <summary>B17 #81: a layer is found by its name, else its description, else "#N" (the Nth layer as VASSAL's piece editor lists them).</summary>
public class B17LayerRefTests
{
    /// <summary>A layer type with the given name and description (VASSAL 3.6 field order: after "always active" come the activate,
    /// increase and decrease keystrokes, then the description).</summary>
    private static string Layer(string name, string description) =>
        "emb2;" + SequenceEncoder.Encode(new[] { "", "130", "", "Up", "130", "U", "Down", "130", "D", "", "", "1", "false", "0", "0",
            "a.png,b.png", "Low,High", "true", name, "", "", "false", "", "1", "1", "true", "", "", "", description }, ';');

    /// <summary>Outermost first: Flag (named), then an unnamed layer described "Ramparts", then an unnamed one with no description.</summary>
    private static PieceType Type() => PieceTypeParser.Parse(PieceTypeParser.EncodeState(new[]
    {
        Layer("Flag", "Banner"), Layer("", "Ramparts"), Layer("", ""), "piece;;;unit.svg;Test Fort",
    }), new DiagnosticLog(), null);

    [Fact]
    public void Description_is_read_from_the_type()
    {
        var layers = Type().Traits.OfType<LayerDef>().ToList();
        Assert.Equal(new[] { "Banner", "Ramparts", "" }, layers.Select(l => l.Description));
        Assert.Equal("", layers[1].Name);
    }

    [Fact]
    public void Old_type_without_description_reads_blank()
    {
        var t = PieceTypeParser.Parse(PieceTypeParser.EncodeState(new[]
        {
            "emb2;Activate;130;A;Up;130;U;Down;130;D;;;1;false;0;0;l1.png,l2.png;Camp,Fort;true;Levels;;;false;;1;1;false",
            "piece;;;unit.svg;Test Fort",
        }), new DiagnosticLog(), null);
        Assert.Equal("", t.Traits.OfType<LayerDef>().Single().Description);
    }

    [Fact]
    public void Found_by_name_then_description_then_number()
    {
        var t = Type();
        Assert.Equal(0, LayerRefs.Find(t, " flag ")!.Value.Index);
        Assert.Equal(1, LayerRefs.Find(t, "ramparts")!.Value.Index);
        // "#N" counts layers in the order VASSAL's editor lists them: innermost first (the type string is outermost first)
        Assert.Equal(2, LayerRefs.Find(t, "#1")!.Value.Index);
        Assert.Equal(1, LayerRefs.Find(t, "#2")!.Value.Index);
        Assert.Equal(0, LayerRefs.Find(t, "#3")!.Value.Index);
        Assert.Null(LayerRefs.Find(t, "#4"));
        Assert.Null(LayerRefs.Find(t, "#0"));
        Assert.Null(LayerRefs.Find(t, "Banner2"));
        Assert.Null(LayerRefs.Find(t, ""));
    }

    [Fact]
    public void A_name_wins_over_a_description_and_a_number()
    {
        var t = PieceTypeParser.Parse(PieceTypeParser.EncodeState(new[]
        {
            Layer("Other", "Flag"), Layer("#2", ""), Layer("Flag", ""), "piece;;;unit.svg;Test Fort",
        }), new DiagnosticLog(), null);
        Assert.Equal(2, LayerRefs.Find(t, "Flag")!.Value.Index);
        Assert.Equal(1, LayerRefs.Find(t, "#2")!.Value.Index);   // the layer named "#2", not the second layer
    }

    [Fact]
    public void Label_is_name_else_description_else_number()
    {
        var t = Type();
        Assert.Equal("Flag", LayerRefs.Label(t, 0));
        Assert.Equal("Ramparts", LayerRefs.Label(t, 1));
        Assert.Equal("#1", LayerRefs.Label(t, 2));
    }

    [Fact]
    public void Number_syntax()
    {
        Assert.True(LayerRefs.IsNumber("#3", out var n));
        Assert.Equal(3, n);
        Assert.True(LayerRefs.IsNumber(" #12 ", out n));
        Assert.False(LayerRefs.IsNumber("#", out _));
        Assert.False(LayerRefs.IsNumber("#x", out _));
        Assert.False(LayerRefs.IsNumber("3", out _));
        Assert.True(LayerRefs.IsNumber("#0", out n));
        Assert.Equal(0, n);
    }
}
