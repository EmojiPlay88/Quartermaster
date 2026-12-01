using System.Diagnostics;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;
using Xunit.Abstractions;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B12 #113: the due list's cost with a large backlog (many reached, not-done rows over a large piece set) and its equivalence with the
/// per-row reference (<see cref="ScheduleDue.Counters"/> and <see cref="PieceAccess.CanAct"/>). Invented data, no module (zone maps by id).
/// Budgets are generous (about 10x or more of a local Release run) so a loaded CI runner does not flake; they catch gross regressions only.
/// </summary>
public class ScheduleDuePerfTests(ITestOutputHelper output)
{
    private const int Rows = 250;
    private const int OnMap = 1750;

    /// <summary>A refresh after a state change: measured locally at a few ms (Release) after B12; before it, about 300 ms.</summary>
    private const double RefreshBudgetMs = 150;

    /// <summary>A repeated call on an unchanged state (the memo): well under 1 ms locally.</summary>
    private const double RepeatBudgetMs = 20;

    private static RulesPack Pack(int rows) => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "north", Name = "North", UnitFilter = "startsWith(name(), \"North\")" },
            new SideDef { Id = "south", Name = "South", UnitFilter = "startsWith(name(), \"South\")" },
        },
        Phases = new()
        {
            new PhaseDef { Id = "A", Name = "Arrivals" },
            new PhaseDef { Id = "M", Name = "Movement", SideId = "north" },
        },
        Schedule = Enumerable.Range(0, rows).Select(i => new ScheduleRow
        {
            Id = "r" + i, Turn = 1 + i % 40, PhaseId = "A",
            // Most rows name their counter (the indexed path, case-insensitive as name() compares); every 7th uses a general filter.
            Piece = i % 7 == 6 ? $"contains(name(), \"reserve {i}\") and side() == \"{(i % 2 == 0 ? "North" : "South")}\""
                : i % 11 == 10 ? $"\"{(i % 2 == 0 ? "NORTH" : "SOUTH")} RESERVE {i}\" == name() or name() == \"nobody\""
                : $"name() == \"{(i % 2 == 0 ? "North" : "South")} reserve {i}\"",
            Action = i % 25 == 24 ? ScheduleAction.Leave : ScheduleAction.Arrive,
            ZoneMapId = i % 50 == 49 ? null : "Box",
        }).ToList(),
    };

    private static void Add(GameState s, string id, string name, string map) =>
        s.Apply(new AddPiece(id, PieceTypeParser.EncodeState(new[] { "piece;;;unit.svg;" + name }), "", map, new PointD(50, 50), null));

    /// <summary>At turn 50 (every row reached, none done): one waiting counter per row in the box, <see cref="OnMap"/> others on the map.</summary>
    private static GameState Board(RulesPack pk)
    {
        var s = new GameState { GameId = "g" };
        s.Apply(new AdvancePhase(null, new PhasePosition(50, 1, "A", 0), "", "Arrivals"));
        for (var i = 0; i < Rows; i++) Add(s, "w" + i, $"{(i % 2 == 0 ? "North" : "South")} reserve {i}", "Box");
        for (var i = 0; i < OnMap; i++) Add(s, "m" + i, $"{(i % 2 == 0 ? "North" : "South")} line {i}", "Main");
        return s;
    }

    private static double Time(Action a)
    {
        var sw = Stopwatch.StartNew();
        a();
        return sw.Elapsed.TotalMilliseconds;
    }

    [Fact]
    public void Refresh_after_a_state_change_is_cheap()
    {
        var pk = Pack(Rows);
        var s = Board(pk);
        var north = new HashSet<string> { "north" };
        ScheduleDue.For(pk, s, null, north);   // warm up (JIT)
        var best = double.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            s.Apply(new AddLogLine(LogKind.Calc, "tick " + i));   // a state change: the memo must recompute
            var ms = Time(() => ScheduleDue.For(pk, s, null, north));
            best = Math.Min(best, ms);
        }
        var before = Time(() => Reference(pk, s, north));   // the B5 per-row algorithm, for the record (not asserted)
        output.WriteLine($"refresh best of 5: {best:F2} ms ({Rows} rows, {Rows + OnMap} pieces); per-row reference: {before:F1} ms");
        Assert.True(best < RefreshBudgetMs, $"due list refresh took {best:F1} ms (budget {RefreshBudgetMs} ms)");
    }

    [Fact]
    public void Repeated_calls_on_one_state_are_memoised()
    {
        var pk = Pack(Rows);
        var s = Board(pk);
        var north = new HashSet<string> { "north" };
        var first = ScheduleDue.For(pk, s, null, north);
        var ms = Time(() =>
        {
            for (var i = 0; i < 10; i++)
                Assert.Same(first, ScheduleDue.For(pk, s, null, new HashSet<string> { "north" }));   // equal sides, another set object
        });
        output.WriteLine($"10 repeated calls: {ms:F2} ms");
        Assert.True(ms < RepeatBudgetMs, $"10 repeated calls took {ms:F1} ms (budget {RepeatBudgetMs} ms)");
        Assert.NotSame(first, ScheduleDue.For(pk, s, null, new HashSet<string> { "south" }));   // other viewer sides: another list
        s.Apply(new MarkScheduled("r0", "done"));
        var after = ScheduleDue.For(pk, s, null, north);
        Assert.NotSame(first, after);
        Assert.DoesNotContain(after, d => d.Row.Id == "r0");
    }

    /// <summary>The cached list equals the per-row reference for every viewer: solo, each side, both, and each side's player view.</summary>
    [Fact]
    public void Same_rows_as_the_per_row_reference()
    {
        var pk = Pack(60);
        var s = Board(pk);
        s.Apply(new MarkScheduled("r3", "done"));
        s.Apply(new MovePieces(new List<string> { "w5", "w8" }, "Main", new PointD(10, 10), null));   // two waiting counters already placed
        foreach (var sides in new IReadOnlySet<string>?[] { null, new HashSet<string> { "north" }, new HashSet<string> { "south" },
                     new HashSet<string> { "north", "south" } })
        {
            Assert.Equal(Reference(pk, s, sides), Flat(ScheduleDue.For(pk, s, null, sides)));
            if (sides == null) continue;
            var view = PlayerView.For(s, pk, null!, sides);
            var vs = new HashSet<string>(view.ViewSides ?? (IEnumerable<string>)sides, StringComparer.Ordinal);
            Assert.Equal(Reference(pk, view, vs), Flat(ScheduleDue.For(pk, view, null, vs)));
        }
    }

    private static List<string> Flat(IEnumerable<DueRow> rows) =>
        rows.Select(d => $"{d.Row.Id}|{d.Label}|{d.Now}|{string.Join(",", d.PieceIds)}").ToList();

    /// <summary>The B5 algorithm, row by row.</summary>
    private static List<string> Reference(RulesPack pk, GameState s, IReadOnlySet<string>? sides)
    {
        var pos = s.Position!;
        var access = sides == null ? null : new PieceAccess(s, pk, null, sides);
        var res = new List<(DueRow Due, int Stage, int Phase)>();
        foreach (var row in pk.Schedule!)
        {
            if (s.ScheduleDone?.Contains(row.Id) == true || !ScheduleDue.Reached(pk, row, pos)) continue;
            var ids = ScheduleDue.Counters(pk, s, null, row).Select(p => p.Id).Where(id => access == null || access.CanAct(id)).ToList();
            if (ids.Count == 0 && sides != null) continue;
            res.Add((new DueRow(row, ScheduleDue.Label(row), ScheduleDue.IsNow(pk, row, pos), ids), row.Stage ?? 1,
                pk.Phases.FindIndex(p => p.Id == row.PhaseId)));
        }
        return Flat(res.OrderBy(r => r.Due.Row.Turn).ThenBy(r => r.Stage).ThenBy(r => r.Phase).Select(r => r.Due));
    }

    /// <summary>Review cases: two counters of one name, an <c>or</c> of two real names (state order kept), a Leave row without a zone map
    /// over a counter with no map, and a filter that does not parse (matches nothing).</summary>
    [Fact]
    public void Same_rows_as_the_reference_on_edge_cases()
    {
        var pk = Pack(0) with
        {
            Schedule = new()
            {
                new ScheduleRow { Id = "dup", Turn = 1, PhaseId = "A", Piece = "name() == \"North twin\"", ZoneMapId = "Box" },
                new ScheduleRow { Id = "or", Turn = 1, PhaseId = "A", Piece = "name() == \"North b\" or name() == \"north A\"", ZoneMapId = "Box" },
                new ScheduleRow { Id = "away", Turn = 1, PhaseId = "A", Piece = "name() == \"North stray\"", Action = ScheduleAction.Leave },
                new ScheduleRow { Id = "bad", Turn = 1, PhaseId = "A", Piece = "name( ==", ZoneMapId = "Box" },
            },
        };
        var s = new GameState { GameId = "g" };
        s.Apply(new AdvancePhase(null, new PhasePosition(2, 1, "A", 0), "", "Arrivals"));
        Add(s, "t1", "North twin", "Box");
        Add(s, "a", "North A", "Box");
        Add(s, "t2", "North twin", "Box");
        Add(s, "b", "North b", "Box");
        Add(s, "x", "North stray", "Main");
        s.Pieces["x"].MapId = null!;   // a counter with no map (hand-edited data)
        foreach (var sides in new IReadOnlySet<string>?[] { null, new HashSet<string> { "north" } })
            Assert.Equal(Reference(pk, s, sides), Flat(ScheduleDue.For(pk, s, null, sides)));
        var due = ScheduleDue.For(pk, s, null, null);
        Assert.Equal(new[] { "t1", "t2" }, due.Single(d => d.Row.Id == "dup").PieceIds);
        Assert.Equal(new[] { "a", "b" }, due.Single(d => d.Row.Id == "or").PieceIds);
        Assert.Equal(new[] { "x" }, due.Single(d => d.Row.Id == "away").PieceIds);
        Assert.Empty(due.Single(d => d.Row.Id == "bad").PieceIds);
    }
}
