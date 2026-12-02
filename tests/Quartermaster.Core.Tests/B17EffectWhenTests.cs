using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B17 #82: an effect output (Place, Remove, SetLayer, SetMask, Reveal) with its own condition, over the variables and result().</summary>
public class B17EffectWhenTests
{
    private static FormulaOutput When(FormulaOutput o, string when) => o with { When = when };

    private static GameState Fort()
    {
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "South Fort", traits: new[] { (EffectFx.Levels, ""), (EffectFx.Mask, "null") });
        EffectFx.Add(s, "r1", "North Bridge", x: 160, str: 3);
        return s;
    }

    /// <summary>Formula "Strike" on b1: result = the text, Piece binding T (Strength) for Piece outputs.</summary>
    private static RulesPack Pack(string text, params FormulaOutput[] outputs) => EffectFx.Pack(EffectFx.F("Strike", text, outputs));

    private static FormulaTrace Run(GameState s, RulesPack pack) => EffectFx.Run(s, pack, "b1", EffectFx.Typed(EffectFx.Label(s, "r1")));

    [Fact]
    public void Remove_follows_result()
    {
        var s = Fort();
        var pack = Pack("T - 3", When(EffectFx.Remove(), "result() == 0"));
        var t = Run(s, pack);
        Assert.Null(t.Error);
        Assert.Equal(PieceEffectKind.Remove, Assert.Single(t.Effects).Kind);
        Assert.EndsWith("= 0 → removed North Bridge", t.Working);

        s.Apply(new LedgerDelta(LedgerKey.Piece("r1"), "str", 3, 4, "seed", null, null, null, null));
        var kept = Run(s, pack);
        Assert.Null(kept.Error);
        Assert.Empty(kept.Effects);
        Assert.EndsWith("= 1 → remove North Bridge: skipped", kept.Working);
        var cmds = EffectFx.Runner(pack).Commands(kept, null, sideId: "blue");
        Assert.DoesNotContain(cmds, c => c is RemovePiece or MovePieces);
        Assert.True(s.Pieces.ContainsKey("r1"));
    }

    [Fact]
    public void Skipped_effect_value_is_never_worked_out()
    {
        var s = Fort();
        var pack = Pack("1", When(EffectFx.SetLayer("Levels", "lookup(Nowhere, 1)"), "result() > 5"));
        var t = Run(s, pack);
        Assert.Null(t.Error);
        Assert.Empty(t.Effects);
        Assert.EndsWith("Levels of South Fort: skipped", t.Working);
        // the condition true: the value is worked out (and fails)
        var bad = Run(s, Pack("9", When(EffectFx.SetLayer("Levels", "lookup(Nowhere, 1)"), "result() > 5")));
        Assert.NotNull(bad.Error);
    }

    [Fact]
    public void SetMask_and_SetLayer_apply_when_true()
    {
        var s = Fort();
        var pack = Pack("2", When(EffectFx.SetLayer("Levels"), "result() == 2"), When(EffectFx.SetMask("1"), "T > 5"));
        var t = Run(s, pack);
        Assert.Null(t.Error);
        Assert.Equal(PieceEffectKind.SetLayer, Assert.Single(t.Effects).Kind);
        Assert.EndsWith("→ Levels of South Fort = 2; mask South Fort: skipped", t.Working);
        var cmds = EffectFx.Apply(s, pack, t);
        Assert.Single(cmds.OfType<SetTraitState>());
    }

    [Fact]
    public void Skipped_place_skips_its_placed_outputs()
    {
        var s = Fort();
        var f = EffectFx.F("Scuttle", "0",
            When(EffectFx.Place(), "result() > 0"),
            new FormulaOutput { Target = OutputTarget.Placed, Property = "salvage", Op = OutputOp.Set, Expr = "3" },
            EffectFx.SetLayer("Levels", "1", OutputTarget.Placed)) with { Bindings = new() };
        var pack = EffectFx.Pack(f);
        var t = EffectFx.Run(s, pack, "b1");
        Assert.Null(t.Error);
        Assert.Empty(t.Effects);
        Assert.Empty(t.Outputs);
        Assert.Equal("0 = 0 → place Wreck: skipped", t.Working);
        var placed = EffectFx.Run(s, EffectFx.Pack(f with { Text = "1" }), "b1");
        Assert.Equal(2, placed.Effects.Count);
        Assert.Single(placed.Outputs);
    }

    [Fact]
    public void Reveal_is_skipped_too()
    {
        var s = Fort();
        var reveal = new FormulaOutput { Action = OutputAction.Reveal, Target = OutputTarget.Piece, PieceVariable = "T", Property = "str" };
        var pack = Pack("0", When(reveal, "result() == 1"));
        var t = Run(s, pack);
        Assert.Null(t.Error);
        Assert.Empty(t.Reveals);
        Assert.EndsWith("→ reveal Strength: skipped", t.Working);
        Assert.Single(Run(s, Pack("1", When(reveal, "result() == 1"))).Reveals);
    }

    [Fact]
    public void Own_write_line_carries_the_skipped_part()
    {
        var s = Fort();
        var pack = Pack("4", new FormulaOutput { Target = OutputTarget.Unit, Property = "hits", Op = OutputOp.Set }, When(EffectFx.Remove(), "result() < 0"));
        var t = Run(s, pack);
        Assert.Null(t.Error);
        var cmds = EffectFx.Runner(pack).Commands(t, null, sideId: "blue");
        var line = Assert.Single(cmds.OfType<LedgerDelta>());
        Assert.EndsWith("Hits = 4; remove North Bridge: skipped", line.Working);
        Assert.DoesNotContain(cmds.OfType<AddLogLine>(), l => l.Text.Contains("skipped"));   // no line of its own, for no side
    }

    [Fact]
    public void Result_only_in_a_condition()
    {
        var s = Fort();
        Assert.Equal("result() can only be used in an output's condition", Run(s, Pack("result() + 1")).Error);
        Assert.Equal("result() can only be used in an output's condition",
            Run(s, Pack("1", EffectFx.SetLayer("Levels", "result()"))).Error);
    }

    [Fact]
    public void Condition_reads_variables_and_errors_stop_the_run()
    {
        var s = Fort();
        Assert.Single(Run(s, Pack("1", When(EffectFx.Remove(), "T == 3"))).Effects);
        Assert.NotNull(Run(s, Pack("1", When(EffectFx.Remove(), "lookup(Nowhere, 1) == 1"))).Error);
    }

    [Fact]
    public void Drawn_counter_condition_error_names_no_share()
    {
        // review M1: a When on a drawn counter reads that counter's share; its error must be the neutral text, as the effect's own is
        var remove = new FormulaOutput { Target = OutputTarget.Piece, PieceVariable = "Hits", Action = OutputAction.Remove, When = "lookup(Nowhere, Hits) > 0" };
        var pack = DrawFx.Pack(DrawFx.Battery(outputs: new[] { remove, DrawFx.Losses() }));
        var t = DrawFx.Run(DrawFx.State(), pack, DrawFx.Request(pins: DrawFx.Pins(1, 4, 4)));
        Assert.Equal("Formula \"Shore battery\": output 1 cannot act on one of the drawn counters", t.Error);
        // a When that holds acts on each drawn counter
        var ok = DrawFx.Run(DrawFx.State(), DrawFx.Pack(DrawFx.Battery(outputs: new[] { remove with { When = "Hits > 1" }, DrawFx.Losses() })),
            DrawFx.Request(pins: DrawFx.Pins(1, 4, 4)));
        Assert.Null(ok.Error);
        Assert.Equal(new[] { "b4" }, ok.Effects.Select(e => e.PieceId));   // b1 drew 1, b4 drew 2
    }
}
