using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B18 #110: a Leave row's check formula, run on each counter before the move. Same invented fixture as <see cref="ScheduleActionTests"/>.</summary>
public class ScheduleCheckTests : ScheduleTestBase
{
    private static Func<RulesPack, RulesPack> Check(string pre, string? refusal = "Not ready") => p => p with
    {
        Formulas = p.Formulas.Append(new FormulaDef { Id = "f-check", Name = "Ready check", Text = "1", Precondition = pre, RefusalMessage = refusal }).ToList(),
    };

    private static ScheduleRow Leave(string id, string piece, string? check = "f-check", string? zone = Holding, string? formula = null, string phase = "ph-supply") =>
        Row(id, piece, ScheduleAction.Leave, phase: phase, zone: zone, formula: formula) with { CheckFormulaId = check };

    [Fact]
    public void Refused_counter_stays_and_is_named_others_move_then_formula()
    {
        var t = Open(new[] { Leave("w-red", RedAll, formula: "f-water") }, Check("name() != \"Red 2\""));
        ToSupply(t);
        var g = t.S.Game!;
        var two = g.State.Pieces[PhaseFixture.RedTwo];
        var (map2, pos2) = (two.MapId, two.Pos);
        var actions = g.Actions.Count;
        var logs = g.State.Log.Count;

        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.Equal(HoldId(t.S), g.State.Pieces[PhaseFixture.RedOne].MapId);
        Assert.Equal((map2, pos2), (g.State.Pieces[PhaseFixture.RedTwo].MapId, g.State.Pieces[PhaseFixture.RedTwo].Pos));
        var refused = Assert.Single(g.State.Log.Skip(logs), l => l.Error);
        Assert.Equal(("Ready check: Red 2: Not ready", PhaseFixture.RedTwo, "f-check"), (refused.Text, refused.PieceId, refused.FormulaId));
        Assert.Equal(9, Water(t.S, PhaseFixture.RedOne));   // the row's formula ran on the moved counter only
        Assert.Equal(10, Water(t.S, PhaseFixture.RedTwo));
        Assert.Equal(new[] { "w-red" }, g.State.ScheduleDone);
        Assert.Equal(actions + 1, g.Actions.Count);
        Assert.Contains(g.State.Log.Skip(logs), l => l.Text == "Schedule: Withdrawals, turn 1");
    }

    [Fact]
    public void Every_counter_refused_row_done_nothing_moved()
    {
        var t = Open(new[] { Leave("w-red", RedAll, formula: "f-water") }, Check("false"));
        ToSupply(t);
        var g = t.S.Game!;
        var maps = g.State.Pieces.Values.ToDictionary(p => p.Id, p => p.MapId);
        var logs = g.State.Log.Count;
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.Equal(maps, g.State.Pieces.Values.ToDictionary(p => p.Id, p => p.MapId));
        Assert.Equal(2, g.State.Log.Skip(logs).Count(l => l.Error && l.Text.EndsWith(": Not ready")));
        Assert.DoesNotContain(g.State.Log.Skip(logs), l => l.Kind == LogKind.Move);
        Assert.Equal(10, Water(t.S, PhaseFixture.RedOne));
        Assert.Equal(new[] { "w-red" }, g.State.ScheduleDone);
    }

    [Fact]
    public void Check_that_cannot_be_decided_keeps_the_counter()
    {
        // A precondition that rolls (or fails) does not decide: the counter stays (fail closed), named with the error.
        var t = Open(new[] { Leave("w-red", RedAll) }, Check("dice(1, 6) > 0"));
        ToSupply(t);
        var g = t.S.Game!;
        var logs = g.State.Log.Count;
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.NotEqual(HoldId(t.S), g.State.Pieces[PhaseFixture.RedOne].MapId);
        Assert.NotEqual(HoldId(t.S), g.State.Pieces[PhaseFixture.RedTwo].MapId);
        Assert.Equal(2, g.State.Log.Skip(logs).Count(l => l.Error && l.Text.StartsWith("Ready check: Red ")));
    }

    [Fact]
    public void Missing_check_formula_keeps_every_counter()
    {
        var t = Open(new[] { Leave("w-red", RedAll, check: "f-nope") });
        ToSupply(t);
        var g = t.S.Game!;
        var logs = g.State.Log.Count;
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.NotEqual(HoldId(t.S), g.State.Pieces[PhaseFixture.RedOne].MapId);
        Assert.Contains(g.State.Log.Skip(logs), l => l.Error && l.Text.Contains("formula \"f-nope\" not found"));
        Assert.Equal(new[] { "w-red" }, g.State.ScheduleDone);
    }

    [Fact]
    public void Deleting_row_deletes_only_passed_counters()
    {
        var t = Open(new[] { Leave("w-red", RedAll, zone: null) }, Check("name() != \"Red 2\""));
        ToSupply(t);
        var g = t.S.Game!;
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.False(g.State.Pieces.ContainsKey(PhaseFixture.RedOne));
        Assert.True(g.State.Pieces.ContainsKey(PhaseFixture.RedTwo));
    }

    [Fact]
    public void Check_outputs_never_applied()
    {
        // A check formula that would write water only decides; its outputs are not applied.
        var t = Open(new[] { Leave("w-red", RedAll, check: "f-water") });
        ToSupply(t);
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.Equal(HoldId(t.S), t.S.Game!.State.Pieces[PhaseFixture.RedOne].MapId);
        Assert.Equal(10, Water(t.S, PhaseFixture.RedOne));
    }

    [Fact]
    public void Check_ignored_on_an_arrive_row()
    {
        var t = Open(new[] { Row("r-red", RedRelief, formula: "f-water") with { CheckFormulaId = "f-check" } }, Check("false"));
        ToSupply(t);
        Assert.Null(t.C.ActOnSchedule("r-red"));
        Assert.Equal(9, Water(t.S, "rr1"));
        Assert.Equal(9, Water(t.S, "rr2"));
    }

    [Fact]
    public void Undo_takes_back_check_and_move()
    {
        var t = Open(new[] { Leave("w-red", RedAll, formula: "f-water") }, Check("name() != \"Red 2\""));
        ToSupply(t);
        var before = Json(t.S.Game!.State);
        Assert.Null(t.C.ActOnSchedule("w-red"));
        t.H.Undo();
        Assert.Equal(before, Json(t.S.Game.State));
    }

    [Fact]
    public void Other_side_never_reads_a_hidden_counter_refused()
    {
        var t = Open(new[] { Leave("w-spy", "name() == \"Blue Spy\" or name() == \"Blue Relief 1\"", zone: "Main Map", phase: "ph-weather") },
            Check("name() != \"Blue Spy\""), new[] { Alice, Bob });
        t.C.Start();   // Weather: no side
        var g = t.S.Game!;
        Assert.True(t.X.Execute("p2", Blue, new ScheduleIntent("w-spy")).Ok);
        Assert.Equal(HoldId(t.S), g.State.Pieces["bs1"].MapId);   // refused: stays in the holding box
        Assert.Contains(g.State.Log, l => l.Error && l.PieceId == "bs1" && l.Text == "Ready check: Blue Spy: Not ready");
        var red = PlayerView.For(g.State, t.S.Rules, t.S.Model, Red);
        Assert.DoesNotContain(red.Log, l => l.Text.Contains("Spy"));
        Assert.DoesNotContain(red.Log, l => l.PieceId == "bs1");
    }
}
