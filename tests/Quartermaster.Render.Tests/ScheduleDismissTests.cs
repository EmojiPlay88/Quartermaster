using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B18 #109: Dismiss on a due row and Dismiss overdue, locally and online. Same invented fixture as <see cref="ScheduleActionTests"/>.</summary>
public class ScheduleDismissTests : ScheduleTestBase
{
    private static readonly PlayerDef[] Both = { Alice, Bob };
    private const string Nobody = "name() == \"Nobody\"";

    [Fact]
    public void Dismiss_row_without_counter_marks_done_one_undo()
    {
        var t = Open(new[] { Row("d", Nobody, label: "Ghost convoy") });
        ToSupply(t);
        var g = t.S.Game!;
        var before = Json(g.State);
        var actions = g.Actions.Count;
        Assert.Null(Assert.Single(DueModel.Rows(t.S)).ButtonText);   // no Place: only Dismiss

        Assert.Null(t.C.DismissSchedule("d"));
        Assert.Equal(new[] { "d" }, g.State.ScheduleDone);
        Assert.Equal(actions + 1, g.Actions.Count);
        Assert.Equal("Dismiss: Ghost convoy", g.UndoLabel);
        Assert.Single(g.State.Log, l => l.Kind == LogKind.Turn && l.Text == "Schedule dismissed: Ghost convoy");
        Assert.Empty(DueModel.Rows(t.S));

        t.H.Undo();
        Assert.Equal(before, Json(g.State));
    }

    [Fact]
    public void Dismiss_row_with_counters_touches_nothing()
    {
        var t = Open(new[] { Row("w-red", RedAll, ScheduleAction.Leave, formula: "f-water") });
        ToSupply(t);
        var g = t.S.Game!;
        var maps = g.State.Pieces.Values.ToDictionary(p => p.Id, p => p.MapId);
        Assert.Null(t.C.DismissSchedule("w-red"));
        Assert.Equal(maps, g.State.Pieces.Values.ToDictionary(p => p.Id, p => p.MapId));
        Assert.Equal(10, Water(t.S, PhaseFixture.RedOne));   // no formula run
        Assert.Empty(g.State.Pending);
        Assert.Equal(new[] { "w-red" }, g.State.ScheduleDone);
    }

    [Fact]
    public void Dismiss_refusals_change_nothing()
    {
        var t = Open(new[] { Row("r-red", RedRelief), Row("r-later", RedRelief, turn: 2) });
        ToSupply(t);
        Assert.Null(t.C.DismissSchedule("r-red"));
        var before = Json(t.S.Game!.State);
        foreach (var id in new[] { "r-red", "r-later", "nope", "", null! })   // done, unreached, unknown, blank
            Assert.Equal(Refused, t.C.DismissSchedule(id));
        Assert.Equal(before, Json(t.S.Game.State));
    }

    [Fact]
    public void Dismiss_hot_seat_other_phase_and_other_sides_row_refused()
    {
        var t = Open(new[] { Row("r-blue", BlueRelief), Row("r-red", RedRelief) }, players: Both);
        ToSupply(t);   // Red's Supply
        var before = Json(t.S.Game!.State);
        t.S.SetViewSides(Red);
        Assert.Equal(Refused, t.C.DismissSchedule("r-blue"));   // Blue's reinforcements: not Red's to dismiss
        t.S.SetViewSides(Blue);
        Assert.Equal("That can't be done during another side's phase.", t.C.DismissSchedule("r-blue"));
        Assert.Equal(before, Json(t.S.Game.State));
        t.S.SetViewSides(Red);
        Assert.Null(t.C.DismissSchedule("r-red"));
    }

    [Fact]
    public void Dismiss_game_over_refused()
    {
        var t = Open(new[] { Row("r-red", RedRelief) }, p => p with { LastTurn = 1 });
        t.C.Start();
        for (var i = 0; i < 20 && t.S.Game!.State.GameOver == null; i++) t.C.Advance();
        Assert.Equal("The game is over.", t.C.DismissSchedule("r-red"));
        Assert.Equal("The game is over.", t.C.DismissOverdue());
    }

    [Fact]
    public void Dismiss_overdue_marks_only_overdue_rows_one_line()
    {
        var t = Open(new[]
        {
            Row("now", RedRelief),
            Row("old-a", RedAll, ScheduleAction.Leave, phase: "ph-weather"),
            Row("old-b", Nobody, phase: "ph-weather"),
            Row("later", RedRelief, turn: 2),
        });
        ToSupply(t);
        var g = t.S.Game!;
        var before = Json(g.State);
        var actions = g.Actions.Count;
        var logs = g.State.Log.Count;
        var due = DueModel.Rows(t.S);
        Assert.Equal(new[] { true, true, false }, due.Select(r => r.Overdue));
        Assert.Equal(2, DueModel.OverdueCount(due));

        Assert.Null(t.C.DismissOverdue());
        Assert.Equal(new[] { "old-a", "old-b" }, g.State.ScheduleDone);
        Assert.Equal(actions + 1, g.Actions.Count);
        Assert.Equal("Dismiss overdue rows", g.UndoLabel);
        var line = Assert.Single(g.State.Log.Skip(logs));
        Assert.Equal((LogKind.Turn, "Schedule: 2 overdue rows dismissed"), (line.Kind, line.Text));
        Assert.NotEqual(HoldId(t.S), g.State.Pieces[PhaseFixture.RedOne].MapId);   // the Leave row was dismissed, not withdrawn
        Assert.Equal("now", Assert.Single(DueModel.Rows(t.S)).RowId);

        Assert.Equal(PhaseController.NothingOverdueText, t.C.DismissOverdue());
        t.H.Undo();
        Assert.Equal(before, Json(g.State));
    }

    [Fact]
    public void Dismiss_overdue_one_row_text_and_actor_rows_only()
    {
        var t = Open(new[]
        {
            Row("old-red", RedRelief, phase: "ph-weather"),
            Row("old-blue", BlueRelief, phase: "ph-weather"),
        }, players: Both);
        ToSupply(t);   // Red's Supply
        t.S.SetViewSides(Red);
        var logs = t.S.Game!.State.Log.Count;
        Assert.Null(t.C.DismissOverdue());
        Assert.Equal(new[] { "old-red" }, t.S.Game.State.ScheduleDone);   // Blue's row is not Red's
        Assert.Equal("Schedule: 1 overdue row dismissed", Assert.Single(t.S.Game.State.Log.Skip(logs)).Text);
    }

    [Fact]
    public void Guest_dismiss_intents()
    {
        var t = Open(new[]
        {
            Row("r-red", RedRelief, phase: "ph-weather"),
            Row("r-blue", BlueRelief, phase: "ph-weather"),
            Row("r-red2", "name() == \"Red Relief 2\"", phase: "ph-weather"),
            Row("r-now", RedRelief),
        }, players: Both);
        ToSupply(t);   // Red's Supply: the Weather rows are overdue
        var g = t.S.Game!;
        var before = Json(g.State);
        var blue = t.X.Execute("p1", Red, new DismissIntent("r-blue"));
        Assert.Equal((false, Refused), (blue.Ok, blue.Message));
        foreach (var id in new[] { "", null!, new string('x', IntentExecutor.MaxId + 1) })   // review M5: no id without the overdue flag
            Assert.Equal(IntentExecutor.NotUnderstoodText, t.X.Execute("p1", Red, new DismissIntent(id)).Message);
        Assert.Equal("That can't be done during another side's phase.", t.X.Execute("p2", Blue, new DismissIntent("r-blue")).Message);
        Assert.Equal(before, Json(g.State));

        var r = t.X.Execute("p1", Red, new DismissIntent("r-red"));
        Assert.True(r.Ok, r.Message);
        Assert.Contains(g.State.Log, l => l.Text == "Schedule dismissed: Arrivals, turn 1" && l.Who == "p1");
        Assert.True(t.X.Execute("p1", Red, new DismissIntent(null) { Overdue = true }).Ok);   // every overdue row of Red's
        Assert.Equal(new[] { "r-red", "r-red2" }, g.State.ScheduleDone);

        var json = JsonSerializer.Serialize<GameIntent>(new DismissIntent("r-red"), QuartermasterJson.Options);
        Assert.Equal("{\"$t\":\"dismiss\",\"rowId\":\"r-red\"}", json);
        Assert.Equal("{\"$t\":\"dismiss\",\"overdue\":true}", JsonSerializer.Serialize<GameIntent>(new DismissIntent(null) { Overdue = true }, QuartermasterJson.Options));
        Assert.True(Assert.IsType<DismissIntent>(JsonSerializer.Deserialize<GameIntent>("{\"$t\":\"dismiss\",\"overdue\":true}", QuartermasterJson.Options)).Overdue);
    }

    [Fact]
    public void Ports_forward_dismiss()
    {
        var t = Open(new[] { Row("r-red", RedRelief, phase: "ph-weather"), Row("r-now", RedRelief) });
        ToSupply(t);
        var sw = new ActionPortSwitch(t.L);
        Assert.Null(sw.DismissSchedule("r-now"));
        Assert.Null(sw.DismissOverdue());
        Assert.Equal(new[] { "r-now", "r-red" }, t.S.Game!.State.ScheduleDone);
    }

    // ---- review I2: the host's "mark every row before this position done" ----

    [Fact]
    public void Mark_earlier_rows_done_on_full_state_in_a_sided_game()
    {
        var t = Open(new[]
        {
            Row("old-red", RedRelief, phase: "ph-weather"),
            Row("old-none", Nobody, phase: "ph-weather"),
            Row("old-blue", BlueRelief, phase: "ph-weather"),
            Row("old-spy", "name() == \"Blue Spy\"", phase: "ph-weather"),
            Row("now", RedRelief),
            Row("later", RedRelief, turn: 2),
        }, players: Both);
        ToSupply(t);   // Red's Supply
        t.S.SetViewSides(Red);
        var g = t.S.Game!;
        var before = Json(g.State);
        var actions = g.Actions.Count;
        var logs = g.State.Log.Count;
        Assert.Equal(4, t.C.EarlierScheduleRows());

        Assert.Null(t.L.MarkEarlierScheduleDone());
        Assert.Equal(new[] { "old-red", "old-none", "old-blue", "old-spy" }, g.State.ScheduleDone);
        Assert.Equal(actions + 1, g.Actions.Count);
        Assert.Equal("Mark earlier schedule rows done", g.UndoLabel);
        var line = Assert.Single(g.State.Log.Skip(logs));
        Assert.Equal((LogKind.Turn, "Schedule: 4 rows before this position marked done", (string?)null), (line.Kind, line.Text, line.SideId));
        Assert.Equal(0, t.C.EarlierScheduleRows());
        Assert.Equal(PhaseController.NothingEarlierText, t.C.MarkEarlierScheduleDone());

        t.H.Undo();
        Assert.Equal(before, Json(g.State));
    }

    [Fact]
    public void Mark_earlier_rows_refused_when_game_over_and_forwarded_by_switch()
    {
        var t = Open(new[] { Row("old", Nobody, phase: "ph-weather") }, p => p with { LastTurn = 1 });
        ToSupply(t);
        Assert.Null(new ActionPortSwitch(t.L).MarkEarlierScheduleDone());
        Assert.Equal(new[] { "old" }, t.S.Game!.State.ScheduleDone);
        for (var i = 0; i < 20 && t.S.Game.State.GameOver == null; i++) t.C.Advance();
        Assert.Equal("The game is over.", t.C.MarkEarlierScheduleDone());
    }
}
