using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>B18 #111: a schedule row's ordered list of formulas. Same invented fixture as <see cref="ScheduleActionTests"/>, plus "Double
/// water" (water × 2) and "Ration" (water − an Input with no auto value).</summary>
public class ScheduleChainTests : ScheduleTestBase
{
    private static readonly Dictionary<string, string> None = new();
    private static readonly Dictionary<string, IReadOnlyList<int>> NoRolls = new();

    private static Func<RulesPack, RulesPack> Extra(string? doublePre = null, string? waterPre = null) => p => p with
    {
        Formulas = p.Formulas.Select(f => f.Id == "f-water" && waterPre != null ? f with { Precondition = waterPre, RefusalMessage = "No water" } : f)
            .Append(new FormulaDef
            {
                Id = "f-double", Name = "Double water", Text = "W * 2", Precondition = doublePre, RefusalMessage = doublePre == null ? null : "No double",
                Bindings = new() { new VariableBinding { Variable = "W", Kind = BindingKind.Unit, Property = "water" } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "water", Op = OutputOp.Set } },
            })
            .Append(new FormulaDef
            {
                Id = "f-ration", Name = "Ration", Text = "W - N",
                Bindings = new()
                {
                    new VariableBinding { Variable = "W", Kind = BindingKind.Unit, Property = "water" },
                    new VariableBinding { Variable = "N", Kind = BindingKind.Input },
                },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "water", Op = OutputOp.Set } },
            }).ToList(),
    };

    private static ScheduleRow Chain(params string[] ids) => Row("r-red", RedRelief) with { FormulaIds = ids.ToList() };

    private static bool Answer(Table t, PendingRun run, string pieceId, Dictionary<string, string>? typed = null)
    {
        var trace = t.S.Runner!.Run(t.S.Game!.State, new RunRequest(run.FormulaId, pieceId, typed ?? None, None, NoRolls, null, true));
        return t.C.ApplyFormula(run.Id, pieceId, trace, false);
    }

    [Fact]
    public void Fully_auto_runs_each_in_order_one_action()
    {
        var t = Open(new[] { Chain("f-water", "f-double") }, Extra());
        ToSupply(t);
        var actions = t.S.Game!.Actions.Count;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        Assert.Equal(18, Water(t.S, "rr1"));   // (10 − 1) × 2
        Assert.Equal(18, Water(t.S, "rr2"));
        Assert.Equal(actions + 1, t.S.Game.Actions.Count);
        Assert.Empty(t.S.Game.State.Pending);

        var u = Open(new[] { Chain("f-double", "f-water") }, Extra());
        ToSupply(u);
        Assert.Null(u.C.ActOnSchedule("r-red"));
        Assert.Equal(19, Water(u.S, "rr1"));   // 10 × 2 − 1
    }

    [Fact]
    public void Refusal_stops_the_rest_for_that_counter_only()
    {
        var t = Open(new[] { Chain("f-water", "f-double") }, Extra(waterPre: "name() != \"Red Relief 2\""));
        ToSupply(t);
        var logs = t.S.Game!.State.Log.Count;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        Assert.Equal(18, Water(t.S, "rr1"));
        Assert.Equal(10, Water(t.S, "rr2"));   // refused by the first: never doubled
        Assert.Contains(t.S.Game.State.Log.Skip(logs), l => l.Error && l.PieceId == "rr2" && l.Text.Contains("No water"));
    }

    [Fact]
    public void Missing_formula_stops_the_chain()
    {
        var t = Open(new[] { Chain("f-nope", "f-water") }, Extra());
        ToSupply(t);
        var logs = t.S.Game!.State.Log.Count;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        Assert.Equal(10, Water(t.S, "rr1"));
        Assert.Contains(t.S.Game.State.Log.Skip(logs), l => l.Error && l.Text.Contains("formula \"f-nope\" not found"));
        Assert.Equal(new[] { "r-red" }, t.S.Game.State.ScheduleDone);
    }

    [Fact]
    public void List_wins_over_single_formula()
    {
        var t = Open(new[] { Chain("f-water") with { FormulaId = "f-double" } }, Extra());
        ToSupply(t);
        Assert.Null(t.C.ActOnSchedule("r-red"));
        Assert.Equal(9, Water(t.S, "rr1"));
    }

    [Fact]
    public void Semi_auto_each_counter_moves_on_when_answered()
    {
        // Review I1: a counter answered for formula 1 is queued for formula 2 at once; it does not wait for the others.
        var t = Open(new[] { Chain("f-water", "f-double") }, Extra(doublePre: "name() != \"Red Relief 2\""), difficulty: Difficulty.SemiAuto);
        ToSupply(t);
        var g = t.S.Game!;
        IReadOnlyList<PendingRun>? raised = null;
        t.C.RunsQueued += runs => raised = runs;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        var first = Assert.Single(g.State.Pending);
        Assert.Equal(("f-water", "schedule", "r-red"), (first.FormulaId, first.Trigger, first.RowId));
        Assert.Equal(new[] { "f-double" }, first.Then);

        raised = null;
        var beforeAnswer = Json(g.State);
        Assert.True(Answer(t, first, "rr1"));
        var second = Assert.Single(g.State.Pending, r => r.FormulaId == "f-double");
        Assert.Equal(new[] { "rr1" }, second.Units.Select(u => u.PieceId));
        Assert.Null(second.Then);
        Assert.Equal(second.Id, Assert.Single(raised!).Id);
        Assert.Equal(new[] { "rr2" }, g.State.Pending.Single(r => r.Id == first.Id).Units.Where(u => !u.Applied).Select(u => u.PieceId));

        Assert.True(Answer(t, second, "rr1"));
        Assert.Equal(18, Water(t.S, "rr1"));   // done while rr2 still waits for Daily water

        var logs = g.State.Log.Count;
        Assert.True(Answer(t, first, "rr2"));
        Assert.Contains(g.State.Log.Skip(logs), l => l.Error && l.PieceId == "rr2" && l.Text.Contains("No double"));   // refused by formula 2
        Assert.Empty(g.State.Pending);
        Assert.Equal(9, Water(t.S, "rr2"));

        t.H.Undo();
        t.H.Undo();
        t.H.Undo();
        Assert.Equal(beforeAnswer, Json(g.State));
    }

    [Fact]
    public void Phase_end_names_the_row_and_formulas_not_run()
    {
        var t = Open(new[] { Chain("f-water", "f-double") with { Label = "Barges return" } }, Extra(), difficulty: Difficulty.SemiAuto);
        ToSupply(t);
        var g = t.S.Game!;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        var first = Assert.Single(g.State.Pending);
        Assert.True(Answer(t, first, "rr1"));
        var second = Assert.Single(g.State.Pending, r => r.FormulaId == "f-double");
        Assert.True(Answer(t, second, "rr1"));   // rr1 finished its list; rr2 is left open for Daily water
        var logs = g.State.Log.Count;
        t.C.Advance();
        var line = Assert.Single(g.State.Log.Skip(logs), l => l.Text.Contains("not run"));
        Assert.Equal("Barges return: not run: Double water", line.Text);
        Assert.Null(line.PieceId);
        Assert.Equal(18, Water(t.S, "rr1"));
    }

    [Fact]
    public void Fully_auto_waiting_counter_continues_after_its_answer()
    {
        var t = Open(new[] { Chain("f-ration", "f-double") }, Extra());
        ToSupply(t);
        var g = t.S.Game!;
        Assert.Null(t.C.ActOnSchedule("r-red"));
        var run = Assert.Single(g.State.Pending);   // Ration needs N: queued with the rest of the list
        Assert.Equal(("f-ration", true), (run.FormulaId, run.NeedsInput));
        Assert.Equal(new[] { "f-double" }, run.Then);
        var actions = g.Actions.Count;
        Assert.True(Answer(t, run, "rr1", new() { ["N"] = "3" }));
        Assert.Equal(14, Water(t.S, "rr1"));   // (10 − 3) × 2 at once, in the answer's action
        Assert.Equal(10, Water(t.S, "rr2"));
        Assert.True(Answer(t, run, "rr2", new() { ["N"] = "1" }));
        Assert.Equal(18, Water(t.S, "rr2"));
        Assert.Equal(actions + 2, g.Actions.Count);
        Assert.Empty(g.State.Pending);
    }

    [Fact]
    public void Leave_row_check_then_list_on_moved_counters()
    {
        var t = Open(new[] { Row("w-red", RedAll, ScheduleAction.Leave) with { FormulaIds = new() { "f-water", "f-double" } } }, Extra());
        ToSupply(t);
        Assert.Null(t.C.ActOnSchedule("w-red"));
        Assert.Equal(18, Water(t.S, Quartermaster.TestFixtures.PhaseFixture.RedOne));
        Assert.Equal(10, Water(t.S, "rr1"));
    }
}
