using System.Diagnostics;
using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Xunit.Abstractions;
using static Quartermaster.Core.Tests.AggregateMaskingFixture;

namespace Quartermaster.Core.Tests;

/// <summary>B11 Task 2: a run records the sides that saw its piece aggregates (<see cref="FormulaTrace.AggregateSeenBy"/>), its log and
/// ledger lines carry it as <c>SeenBy</c>, and <see cref="PlayerView"/> shows the working per entry. Invented Riverland fixture.</summary>
public class AggregateSeenByTests(ITestOutputHelper output)
{
    private static readonly string[] NorthPact = { "north", "north-boats" };
    private static readonly string[] SouthPact = { "south", "south-carts" };

    private static FormulaRunner Runner(RulesPack pack, Variant v) => new(pack, Model(v), (n, sides) => Enumerable.Repeat(1, n).ToList());

    private static RunRequest Req(string formulaId, string? pieceId) =>
        new(formulaId, pieceId, new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>());

    private static FormulaTrace Run(GameState s, RulesPack pack, Variant v, string formulaId, string? pieceId) =>
        Runner(pack, v).Run(s, Req(formulaId, pieceId));

    /// <summary>Runs and applies the formula on a session (one action), as an applied run.</summary>
    private static FormulaTrace Apply(GameSession g, RulesPack pack, Variant v, string formulaId, string? pieceId)
    {
        var runner = Runner(pack, v);
        var t = runner.Run(g.State, Req(formulaId, pieceId));
        Assert.Null(t.Error);
        using (g.BeginAction(formulaId)) foreach (var c in runner.Commands(t, null)) g.Execute(c);
        return t;
    }

    /// <summary>An output-less run's working line, as PhaseController logs it.</summary>
    private static void LogWorking(GameSession g, FormulaTrace t, string unit) =>
        g.Execute(new AddLogLine(LogKind.Calc, $"{unit}: {t.Working}", t.PieceId, FormulaId: t.Formula.Id) { AppliedRun = t.Formula.Id, SeenBy = t.AggregateSeenBy });

    private static RulesPack WithFormulas(RulesPack pack, params FormulaDef[] extra) => pack with { Formulas = pack.Formulas.Concat(extra).ToList() };

    [Fact]
    public void SeenBy_lists_pact_sides_for_own_sum()
    {
        var pack = Pack(Variant.Full);
        var t = Run(State(Variant.Full), pack, Variant.Full, "pact", "nl1");
        Assert.Equal(11, t.Result!.Value.Number);
        Assert.Equal(NorthPact, t.AggregateSeenBy);
        var cmds = Runner(pack, Variant.Full).Commands(t, null);
        var delta = Assert.Single(cmds.OfType<LedgerDelta>());
        Assert.Equal(NorthPact, delta.SeenBy);
        Assert.Equal(NorthPact, Run(State(Variant.Full), pack, Variant.Full, "hex-pact", "nl1").AggregateSeenBy);
    }

    /// <summary>The south pact holds every Southern Compact counter and Trucks is Public: under the rule the sum is theirs to see (the
    /// constraints' SeenBy_null_for_enemy_sum, corrected by the controller); north, which may not see the masked SC 2, is not listed.</summary>
    [Fact]
    public void SeenBy_enemy_sum_lists_only_the_counted_pact()
    {
        var pack = Pack(Variant.Full);
        var t = Run(State(Variant.Full), pack, Variant.Full, "enemy", "nl1");
        Assert.Equal(13, t.Result!.Value.Number);
        Assert.Equal(SouthPact, t.AggregateSeenBy);
        Assert.DoesNotContain("north", t.AggregateSeenBy!);
    }

    /// <summary>Negative: a sum that reads every side's Private Reserve is seen by no single pact (null), and north's working stays hidden.</summary>
    [Fact]
    public void SeenBy_null_when_sum_reads_unseen_private_values()
    {
        var pack = WithFormulas(Pack(Variant.Full), Formula("all-reserve", "All reserve", "sum(Reserve, \"\")"),
            Formula("south-reserve", "South reserve", "sum(Reserve, \"side() == \\\"Southern Compact\\\"\")"));
        var g = new GameSession(State(Variant.Full), "sha");
        var all = Apply(g, pack, Variant.Full, "all-reserve", "crate");
        Assert.Null(all.AggregateSeenBy);
        var south = Apply(g, pack, Variant.Full, "south-reserve", "crate");
        Assert.Equal(SouthPact, south.AggregateSeenBy);   // only the pact whose Private values it reads
        var north = PlayerView.For(g.State, pack, Model(Variant.Full), North);
        Assert.All(north.LedgerHistory.Where(e => e.Source == "formula"), e => Assert.Null(e.Working));
        Assert.DoesNotContain(north.Log, l => l.Text.Contains("sum(Reserve", StringComparison.Ordinal));
        var southView = PlayerView.For(g.State, pack, Model(Variant.Full), South);
        Assert.Null(southView.LedgerHistory.Single(e => e.FormulaId == "all-reserve").Working);
        Assert.NotNull(southView.LedgerHistory.Single(e => e.FormulaId == "south-reserve").Working);
    }

    [Fact]
    public void SeenBy_null_when_visible_today_and_json_has_no_member()
    {
        var pack = WithFormulas(Pack(Variant.NoHide), Formula("all", "All trucks", "sum(Trucks, \"\")"));
        var g = new GameSession(State(Variant.NoHide), "sha");
        AggregateVisibility.Passes = 0;
        var t = Apply(g, pack, Variant.NoHide, "all", "nl1");
        Assert.Equal(33, t.Result!.Value.Number);
        Assert.Null(t.AggregateSeenBy);
        Assert.Equal(0, AggregateVisibility.Passes);
        foreach (var c in g.Log)
            Assert.DoesNotContain("seenBy", JsonSerializer.Serialize(c, typeof(GameCommand), QuartermasterJson.Options), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seenBy", JsonSerializer.Serialize(g.State, QuartermasterJson.Options), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SeenBy_no_hide_own_count()
    {
        var pack = WithFormulas(Pack(Variant.NoHide), Formula("own-count", "Own count", "countof(\"side() == \\\"Northern League\\\"\")"));
        var g = new GameSession(State(Variant.NoHide), "sha");
        var t = Apply(g, pack, Variant.NoHide, "own-count", "nl1");
        Assert.Equal(3, t.Result!.Value.Number);
        // No counter can be out of sight and the filter reads only side(): every pact sees this count (the plan's [north, north-boats]
        // would contradict the rule, as for the enemy sum), so the alliance views of all four sides are listed.
        Assert.Equal(NorthPact.Concat(SouthPact), t.AggregateSeenBy);
        var north = PlayerView.For(g.State, pack, Model(Variant.NoHide), North);
        var entry = north.LedgerHistory.Single(e => e.FormulaId == "own-count");
        Assert.Equal(t.Working, entry.Working);
        Assert.Contains(north.Log, l => l.Text.Contains(t.Working, StringComparison.Ordinal));
    }

    [Fact]
    public void SeenBy_null_in_solo_game()
    {
        var pack = Pack(Variant.Full);
        var solo = State(Variant.Full);
        solo.Players = new();
        var t = Run(solo, pack, Variant.Full, "pact", "nl1");
        Assert.Equal(11, t.Result!.Value.Number);
        Assert.Null(t.AggregateSeenBy);
    }

    [Fact]
    public void SeenBy_null_on_a_player_view()
    {
        var pack = Pack(Variant.Full);
        var view = PlayerView.For(State(Variant.Full), pack, Model(Variant.Full), North);
        var t = Run(view, pack, Variant.Full, "pact", "nl1");
        Assert.Equal(11, t.Result!.Value.Number);
        Assert.Null(t.AggregateSeenBy);
    }

    [Fact]
    public void PlayerView_shows_working_to_seen_by_side_only()
    {
        // the run on the Loose crate (no side) is a public line: both pacts see it, so only SeenBy tells them apart
        var calc = Pack(Variant.Full).Formulas.Single(f => f.Id == "pact") with { Id = "pact-calc", Outputs = new() };
        var pack = WithFormulas(Pack(Variant.Full), calc with { Id = "pact-calc", Name = "Pact trucks" });
        var g = new GameSession(State(Variant.Full), "sha");
        var t = Apply(g, pack, Variant.Full, "pact", "crate");
        Assert.Contains("11", t.Working);
        var c = Runner(pack, Variant.Full).Run(g.State, Req("pact-calc", "crate"));
        Assert.Equal(NorthPact, c.AggregateSeenBy);
        LogWorking(g, c, "Loose crate");
        Assert.Equal(NorthPact, g.State.Log[^1].SeenBy);
        Assert.Equal(NorthPact, g.State.LedgerHistory.Single(e => e.FormulaId == "pact").SeenBy);

        var north = PlayerView.For(g.State, pack, Model(Variant.Full), North);
        Assert.Equal(t.Working, north.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        Assert.Contains(north.Log, l => l.Text.Contains(t.Working, StringComparison.Ordinal));
        Assert.Equal($"Loose crate: {c.Working}", north.Log[^1].Text);
        Assert.Contains("11", north.Log[^1].Text);

        var south = PlayerView.For(g.State, pack, Model(Variant.Full), South);
        Assert.Null(south.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        Assert.DoesNotContain(south.Log, l => l.Text.Contains(t.Working, StringComparison.Ordinal));
        Assert.Equal("Pact trucks: calculated (inputs hidden)", south.Log[^1].Text);
        // the views never carry who saw what
        Assert.All(north.Log.Concat(south.Log), l => Assert.Null(l.SeenBy));
        Assert.All(north.LedgerHistory.Concat(south.LedgerHistory), e => Assert.Null(e.SeenBy));
    }

    [Fact]
    public void PlayerView_old_entry_without_seen_by_stays_hidden()
    {
        var pack = Pack(Variant.Full);
        var runner = Runner(pack, Variant.Full);
        var g = new GameSession(State(Variant.Full), "sha");
        var t = runner.Run(g.State, Req("pact", "nl1"));
        using (g.BeginAction("old")) foreach (var cmd in runner.Commands(t with { AggregateSeenBy = null }, null)) g.Execute(cmd);
        var north = PlayerView.For(g.State, pack, Model(Variant.Full), North);
        Assert.Null(north.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        Assert.DoesNotContain(north.Log, l => l.Text.Contains(t.Working, StringComparison.Ordinal));
        // an old output-less line without SeenBy
        g.Execute(new AddLogLine(LogKind.Calc, $"NL 1: {t.Working}", "nl1", FormulaId: "pact"));
        Assert.Equal("Pact trucks: calculated (inputs hidden)", PlayerView.For(g.State, pack, Model(Variant.Full), North).Log[^1].Text);
    }

    [Fact]
    public void PlayerView_other_hidden_reason_wins()
    {
        // a formula visible by its aggregate to north but also reading a holder of the south (Private Stores): hidden for north
        var basePack = Pack(Variant.Full);
        var withHolder = new FormulaDef
        {
            Id = "pact-cache", Name = "Pact and cache", Text = "sum(Trucks, \"" + Esc(P) + "\") + S",
            Bindings = new() { new VariableBinding { Variable = "S", Kind = BindingKind.Holder, HolderId = "cache", Property = "stores" } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "tally", Op = OutputOp.Set } },
        };
        // and one reading an enemy run piece's Private Reserve through a Unit binding, written to north's own Depot (an entry north keeps,
        // so only the precedence of the other hidden reason keeps its working out)
        var withUnit = new FormulaDef
        {
            Id = "pact-unit", Name = "Pact and reserve", Text = "sum(Trucks, \"" + Esc(P) + "\") + R",
            Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Unit, Property = "reserve" } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Holder, HolderId = "depot", Property = "stores", Op = OutputOp.Set } },
        };
        var pack = WithFormulas(basePack, withHolder, withUnit) with
        {
            Holders = basePack.Holders.Concat(new[] { new HolderDef { Id = "cache", Name = "Cache", SideId = "south" } }).ToList(),
        };
        var state = State(Variant.Full);
        state.Ledgers[LedgerKey.Holder("cache")] = new OrderedDictionary<string, double> { ["stores"] = 4 };
        var g = new GameSession(state, "sha");
        var a = Apply(g, pack, Variant.Full, "pact-cache", "crate");
        Assert.Equal(15, a.Result!.Value.Number);
        Assert.Equal(NorthPact, a.AggregateSeenBy);
        var b = Apply(g, pack, Variant.Full, "pact-unit", "sc1");
        Assert.Equal(20, b.Result!.Value.Number);
        Assert.Contains("north", b.AggregateSeenBy!);
        var north = PlayerView.For(g.State, pack, Model(Variant.Full), North);
        // B15 #84: an entry whose line north does not see names no formula, so the entries are found by their value
        Assert.Null(north.LedgerHistory.Single(e => e.Key == LedgerKey.Piece("crate") && e.PropertyId == "tally").Working);
        Assert.Null(north.LedgerHistory.Single(e => e.Key == LedgerKey.Holder("depot") && e.PropertyId == "stores").Working);
        Assert.DoesNotContain(north.Log, l => l.Text.Contains(a.Working, StringComparison.Ordinal) || l.Text.Contains(b.Working, StringComparison.Ordinal));
    }

    [Fact]
    public void FormerSides_maps_seen_by()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal) { ["old-north"] = "north" };
        var delta = new LedgerDelta("p:nl1", "tally", 0, 11, "formula", "pact", null, null, "w") { SeenBy = new[] { "old-north", "north-boats" } };
        var line = new AddLogLine(LogKind.Calc, "x", "nl1", FormulaId: "pact") { SeenBy = new[] { "old-north", "north", "north-boats" } };
        Assert.True(FormerSides.Uses(delta, map));
        Assert.Equal(NorthPact, ((LedgerDelta)FormerSides.Apply(delta, map)).SeenBy);
        Assert.Equal(NorthPact, ((AddLogLine)FormerSides.Apply(line, map)).SeenBy);   // deduplicated in order
        var unmapped = new AddLogLine(LogKind.Calc, "x") { SeenBy = NorthPact };
        Assert.Same(unmapped, FormerSides.Apply(unmapped, map));

        var s = new GameState();
        s.Apply(delta);
        s.Apply(line);
        Assert.True(FormerSides.Uses(s, map));
        Assert.True(FormerSides.Apply(s, map));
        Assert.Equal(NorthPact, s.LedgerHistory.Single().SeenBy);
        Assert.Equal(NorthPact, s.Log[0].SeenBy);
        Assert.Equal(NorthPact, s.Log[1].SeenBy);
        Assert.False(FormerSides.Uses(s, map));
    }

    [Fact]
    public void Replay_keeps_seen_by()
    {
        var pack = Pack(Variant.Full);
        var g = new GameSession(State(Variant.Full), "sha");
        Apply(g, pack, Variant.Full, "pact", "nl1");
        IReadOnlyList<string>? EntrySeenBy(GameState s) => s.LedgerHistory.Single(e => e.FormulaId == "pact").SeenBy;
        Assert.Equal(NorthPact, EntrySeenBy(g.State));
        g.Undo();
        Assert.DoesNotContain(g.State.LedgerHistory, e => e.FormulaId == "pact");
        g.Redo();
        Assert.Equal(NorthPact, EntrySeenBy(g.State));
        Assert.Equal(NorthPact, g.State.Log.Single(l => l.AppliedRun == "pact").SeenBy);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".qsave");
        try
        {
            NativeSave.Write(path, g);
            var back = NativeSave.Read(path);
            Assert.Equal(NorthPact, EntrySeenBy(back.State));
            Assert.Equal(NorthPact, back.State.Log.Single(l => l.AppliedRun == "pact").SeenBy);
            var north = PlayerView.For(back.State, pack, Model(Variant.Full), North);
            Assert.NotNull(north.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        }
        finally { File.Delete(path); }
    }

    private static readonly string[] Locations = { "A1", "B1", "C1", "A2", "B2", "C2", "A3", "B3", "C3" };

    /// <summary>1200 pieces as in the verdict perf test: 300 per prefix over Riverland A1..C3 and the charts (each side's own chart every
    /// 7th), every 10th SC masked.</summary>
    private static GameState Big()
    {
        var s = new GameState { Players = State(Variant.Full).Players };
        foreach (var prefix in new[] { "NL", "NB", "SC", "SK" })
            for (var i = 0; i < 300; i++)
            {
                var chart = i % 7 == 0 ? (prefix is "NL" or "NB" ? "North Chart" : "South Chart") : null;
                var masked = prefix == "SC" && i % 10 == 0;
                Add(s, $"{prefix}{i}", $"{prefix} {i}", chart ?? "Riverland", chart == null ? Locations[i % Locations.Length] : null, i % 5, i % 3 == 0 ? i % 9 : null,
                    masked ? new[] { ObsTrait } : Array.Empty<string>(), masked ? new[] { "south" } : Array.Empty<string>());
            }
        return s;
    }

    [Fact]
    public void Perf_seen_by_50_runs_1200Pieces()
    {
        var full = Big();
        var pack = Pack(Variant.Full);
        var model = Model(Variant.Full);
        var formulas = new[] { pack.Formulas.Single(f => f.Id == "pact"), pack.Formulas.Single(f => f.Id == "hex-pact") };
        var selves = Enumerable.Range(0, 300).Select(i => full.Pieces[$"NL{i}"]).Where(p => p.MapId == "Riverland").Take(50).ToList();
        Assert.Equal(50, selves.Count);
        void Round()
        {
            foreach (var self in selves)
                foreach (var f in formulas)
                    Assert.Equal(NorthPact, AggregateVisibility.SeenBy(full, pack, model, f, self));   // one cache per run
        }
        Round();   // warm up
        var best = double.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            Round();
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }
        output.WriteLine($"SeenBy 50 runs x 2 formulas: {best:0.0} ms");
        Assert.True(best < 2000, $"{best:0.0} ms");   // ~150 ms Release idle, ~670 ms on macOS CI; gross regressions only
    }
}
