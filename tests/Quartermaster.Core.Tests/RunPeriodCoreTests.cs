using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B21 #96: runs() periods "phase" and "stages:N", and runs counted per run key (invented Riverland data: ferry crossings at fords).</summary>
public class RunPeriodCoreTests
{
    /// <summary>A pack whose formulas use the "phase" period (so run lines record their phase), or (<paramref name="phaseStamps"/> false) none.</summary>
    internal static RulesPack Pack(bool block = true, bool phaseStamps = true) => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "red", Name = "Red", UnitFilter = "marker(\"Side\") == \"Red\"" },
            new SideDef { Id = "blue", Name = "Blue", UnitFilter = "marker(\"Side\") == \"Blue\"" },
        },
        Properties = new() { new PropertyDef { Id = "morale", Name = "Morale", Scope = PropertyScope.Pieces } },
        Phases = new()
        {
            new PhaseDef { Id = "ph-dawn", Name = "Dawn" },
            new PhaseDef { Id = "ph-a", Name = "Ferry A" },
            new PhaseDef { Id = "ph-b", Name = "Ferry B" },
            new PhaseDef { Id = "ph-dusk", Name = "Dusk" },
        },
        Blocks = block ? new() { new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 3, Label = "Crossings" } } : new(),
        Formulas = new()
        {
            new FormulaDef { Id = "f-raid", Name = "Raid", Text = "1", Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Add } } },
            new FormulaDef
            {
                Id = "f-ford", Name = "Cross", Text = "1", RunKey = "marker(\"Ford\")",
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Add } },
            },
            new FormulaDef { Id = "f-look", Name = "Look", Text = "1", RunKey = "marker(\"Ford\")" },
            new FormulaDef { Id = "f-count", Name = "Count", Text = phaseStamps ? "runs(\"f-raid\", \"Phase\")" : "runs(\"f-raid\", \"turn\")" },
        },
    };

    private static readonly string[] PhaseIds = { "ph-dawn", "ph-a", "ph-b", "ph-dusk" };
    private static readonly string[] PhaseNames = { "Dawn", "Ferry A", "Ferry B", "Dusk" };

    internal static GameState S()
    {
        var s = new GameState { GameId = "g" };
        s.Apply(new SetPlayers(new[] { new PlayerDef("p1", "Ann", new[] { "red" }), new PlayerDef("p2", "Bob", new[] { "blue" }) }));
        foreach (var (id, side, ford) in new[] { ("u1", "Red", "0412"), ("u2", "Red", "0412"), ("b1", "Blue", "0303") })
            s.Apply(new AddPiece(id, PieceTypeParser.EncodeState(new[] { "mark;Side", "mark;Ford", "piece;;;unit.svg;Boat " + id }),
                PieceTypeParser.EncodeState(new[] { side, ford, "" }), "Main Map", new PointD(50, 50), null, id + " placed"));
        At(s, 1, 1, 0);
        return s;
    }

    internal static void At(GameState s, int turn, int repeat, int phase, int inner = 0) =>
        s.Apply(new AdvancePhase(s.Position, new PhasePosition(turn, repeat, PhaseIds[phase], phase) { Inner = inner }, PhaseNames[phase], PhaseNames[phase]));

    private static void Run(GameState s, RulesPack pack, string formula, string? piece)
    {
        var runner = new FormulaRunner(pack, RunnerFx.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(s, new RunRequest(formula, piece, new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()));
        Assert.True(t.Error == null, t.Error);
        foreach (var c in runner.Commands(t, null)) s.Apply(c);
    }

    private static double N(GameState s, RulesPack pack, string f, string? piece, string period) => RunIndex.Count(s, pack, f, piece, period);

    [Fact]
    public void Stamps_record_phase_segment_and_run_key()
    {
        var pack = Pack();
        var s = S();
        At(s, 1, 2, 1, inner: 2);
        Run(s, pack, "f-ford", "u1");
        Run(s, pack, "f-raid", "u1");
        var stamped = s.Log.Where(e => e.AppliedRun != null).ToList();
        Assert.Equal(new[] { "f-ford", "f-raid" }, stamped.Select(e => e.AppliedRun));   // an output-less run is stamped by its caller
        Assert.All(stamped, e => Assert.Equal("ph-a", e.RunPhase));
        Assert.All(stamped, e => Assert.Equal(2, e.Segment));
        Assert.Equal(new[] { "0412", null }, stamped.Select(e => e.RunKey));
    }

    [Fact]
    public void Phase_period_counts_this_phase_only()
    {
        var pack = Pack();
        var s = S();
        Run(s, pack, "f-raid", "u1");   // Dawn
        At(s, 1, 1, 1);
        Run(s, pack, "f-raid", "u1");
        Run(s, pack, "f-raid", "u1");
        Assert.Equal(2, N(s, pack, "f-raid", "u1", "phase"));
        Assert.Equal(3, N(s, pack, "f-raid", "u1", "stage"));   // unchanged: Dawn shares stage 1
        At(s, 1, 1, 2);
        Assert.Equal(0, N(s, pack, "f-raid", "u1", "phase"));
        At(s, 1, 2, 1);
        Assert.Equal(0, N(s, pack, "f-raid", "u1", "phase"));   // another repeat of the block
        At(s, 2, 1, 1);
        Assert.Equal(0, N(s, pack, "f-raid", "u1", "phase"));
    }

    [Fact]
    public void Phase_period_tells_segments_apart()
    {
        var pack = Pack();
        var s = S();
        At(s, 1, 1, 1, inner: 1);
        Run(s, pack, "f-raid", "u1");
        At(s, 1, 1, 1, inner: 2);
        Assert.Equal(0, N(s, pack, "f-raid", "u1", "phase"));
        Run(s, pack, "f-raid", "u1");
        Assert.Equal(1, N(s, pack, "f-raid", "u1", "phase"));
    }

    [Fact]
    public void Run_lines_record_no_phase_when_the_pack_reads_none()
    {
        // B21 fix I1/M1: a pack without "phase" or "stages:N" keeps the old line shape (old saves replay, turn hashes match older builds)
        var pack = Pack(phaseStamps: false);
        var s = S();
        At(s, 1, 2, 1, inner: 2);
        Run(s, pack, "f-raid", "u1");
        var line = s.Log.Single(e => e.AppliedRun != null);
        Assert.Null(line.RunPhase);
        Assert.Null(line.Segment);
        Assert.DoesNotContain("runPhase", System.Text.Json.JsonSerializer.Serialize(s, QuartermasterJson.Options));
        Assert.False(RunPeriods.UsesPhaseStamps(pack));
        Assert.True(RunPeriods.UsesPhaseStamps(Pack()));
        Assert.True(RunPeriods.UsesPhaseStamps(Pack(phaseStamps: false) with { Phases = Pack().Phases.Select((p, i) => i == 1 ? p with { Condition = "runs(\"f-raid\", \"stages:2\") < 1" } : p).ToList() }));
    }

    [Fact]
    public void Old_stamp_of_a_phase_name_two_phases_share_counts_by_stage()
    {
        // B21 fix M4: a stamp without a phase id is matched by name only when one phase has that name; else by turn and stage
        var pack = Pack();
        pack = pack with { Phases = pack.Phases.Select(p => p.Id == "ph-b" ? p with { Name = "Ferry A" } : p).ToList() };
        var s = S();
        At(s, 1, 1, 0);
        s.Log.Add(new LogEntry(s.Log.Count + 1, LogKind.Formula, "Raid", null, "u1", null, DateTimeOffset.UnixEpoch, 1, "Ferry A") { AppliedRun = "f-raid", Stage = 1 });
        Assert.Equal(1, N(s, pack, "f-raid", "u1", "phase"));   // Dawn: same turn and stage, the name is not unique
        At(s, 1, 2, 1);
        Assert.Equal(0, N(s, pack, "f-raid", "u1", "phase"));
        Assert.Equal(1, N(s, pack, "f-raid", "u1", "stages:2"));   // placed by its stage (1): one run in stages 1-2
    }

    [Fact]
    public void Old_stamp_is_matched_by_phase_name()
    {
        var pack = Pack();
        var s = S();
        At(s, 1, 1, 1);
        s.Log.Add(new LogEntry(s.Log.Count + 1, LogKind.Formula, "Raid", null, "u1", null, DateTimeOffset.UnixEpoch, 1, "Ferry A") { AppliedRun = "f-raid", Stage = 1 });
        s.Log.Add(new LogEntry(s.Log.Count + 1, LogKind.Formula, "Raid", null, "u1", null, DateTimeOffset.UnixEpoch, 1, "Dawn") { AppliedRun = "f-raid", Stage = 1 });
        Assert.Equal(1, N(s, pack, "f-raid", "u1", "phase"));
        Assert.Equal(2, N(s, pack, "f-raid", "u1", "stages:1"));   // both in stage 1 of turn 1: Dawn comes before the block
    }

    [Fact]
    public void Stages_window_counts_across_turns()
    {
        var pack = Pack();
        var s = S();
        At(s, 1, 1, 1); Run(s, pack, "f-raid", "u1");   // ordinal 1
        At(s, 1, 2, 1); Run(s, pack, "f-raid", "u1");   // 2
        At(s, 1, 3, 2); Run(s, pack, "f-raid", "u1");   // 3
        At(s, 1, 3, 3); Run(s, pack, "f-raid", "u1");   // Dusk, after the block: 3
        At(s, 2, 1, 0); Run(s, pack, "f-raid", "u1");   // Dawn of turn 2, before the block: 4
        At(s, 2, 1, 1); Run(s, pack, "f-raid", "u1");   // 4
        At(s, 2, 2, 1); Run(s, pack, "f-raid", "u1");   // 5
        Assert.Equal(1, N(s, pack, "f-raid", "u1", "stages:1"));
        Assert.Equal(3, N(s, pack, "f-raid", "u1", "stages:2"));
        Assert.Equal(5, N(s, pack, "f-raid", "u1", "stages:3"));
        Assert.Equal(7, N(s, pack, "f-raid", "u1", "stages:1000"));
        Assert.Equal(0, N(s, pack, "f-raid", "u2", "stages:3"));
    }

    [Fact]
    public void Stages_window_needs_one_fixed_block() =>
        Assert.Equal(RunPeriods.StagesBlockError, Assert.Throws<EvalError>(() => N(S(), Pack(block: false), "f-raid", "u1", "stages:2")).Message);

    [Fact]
    public void Keyed_runs_count_every_counter_with_that_key()
    {
        var pack = Pack();
        var s = S();
        Run(s, pack, "f-ford", "u1");
        Run(s, pack, "f-ford", "u2");
        Run(s, pack, "f-ford", "b1");
        Assert.Equal(2, RunIndex.CountBy(s, pack, "f-ford", "game", "0412"));
        Assert.Equal(1, RunIndex.CountBy(s, pack, "f-ford", "turn", "0303"));
        Assert.Equal(0, RunIndex.CountBy(s, pack, "f-ford", "turn", "0505"));
        At(s, 2, 1, 0);
        Assert.Equal(0, RunIndex.CountBy(s, pack, "f-ford", "turn", "0412"));
        Assert.Equal(2, RunIndex.CountBy(s, pack, "f-ford", "game", " 0412 "));
        Assert.Equal("runs() counts formula \"f-raid\" per key, but it has no run key",
            Assert.Throws<EvalError>(() => RunIndex.CountBy(s, pack, "f-raid", "game", "x")).Message);
    }

    [Fact]
    public void Keyed_runs_in_a_formula_and_in_a_player_view()
    {
        var pack = Pack();
        pack = pack with { Formulas = pack.Formulas.Append(new FormulaDef { Id = "f-q", Name = "Query", Text = "runs(\"f-ford\", \"turn\", marker(\"Ford\"))" }).ToList() };
        var s = S();
        Run(s, pack, "f-ford", "u1");
        Run(s, pack, "f-ford", "u2");
        var runner = new FormulaRunner(pack, RunnerFx.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(s, new RunRequest("f-q", "u1", new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Equal(2, t.Result!.Value.Number);
        var view = PlayerView.For(s, pack, RunnerFx.Model, new HashSet<string> { "red" });
        Assert.All(view.Log, e => Assert.Null(e.RunKey));   // the run key is the host's: cleared on every line of a view
        var e2 = Assert.Throws<EvalError>(() => RunIndex.CountBy(view, pack, "f-ford", "turn", "0412"));
        Assert.True(e2.HiddenData);
    }
}
