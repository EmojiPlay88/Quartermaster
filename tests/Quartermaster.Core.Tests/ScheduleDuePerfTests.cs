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

    // ---- B13 #115: a name list joined by "and" with a property guard ----

    private const string Guard = "not (has(Placed) and Placed == 1) and not (has(Gone) and Gone >= 1) and lookup(DueAt, name(), \"Turn\") <= turn()";

    /// <summary>Rows whose filter names one or two counters and guards on properties and a table looked up by name; every counter on one
    /// big zone map (the arrival track is a region of it), each row's named counters mostly already placed or gone.</summary>
    private static RulesPack GuardPack(int rows)
    {
        var pk = Pack(rows);
        var names = Enumerable.Range(0, rows).Select(i => $"{(i % 2 == 0 ? "North" : "South")} reserve {i}").ToList();
        return pk with
        {
            Properties = new()
            {
                new PropertyDef { Id = "placed", Name = "Placed", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
                new PropertyDef { Id = "gone", Name = "Gone", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            },
            Tables = new()
            {
                new TableDef
                {
                    Id = "t-due", Name = "DueAt", Kind = TableKind.TwoD, RowKeys = names, ColumnKeys = new() { "Turn" },
                    Cells = names.Select((_, i) => new List<string> { (1 + i % 60).ToString() }).ToList(),
                },
            },
            Schedule = Enumerable.Range(0, rows).Select(i => new ScheduleRow
            {
                Id = "r" + i, Turn = 1 + i % 40, PhaseId = "A",
                Piece = i % 9 == 8 ? $"{Guard} and (name() == \"{names[i].ToUpperInvariant()}\" or \"{names[(i + 1) % rows]}\" == name())"
                    : $"(name() == \"{names[i]}\") and {Guard}",
                Action = i % 25 == 24 ? ScheduleAction.Leave : ScheduleAction.Arrive,
                ZoneMapId = i % 25 == 24 ? "Elsewhere" : "Main",
            }).ToList(),
        };
    }

    private static void Set(GameState s, string id, string prop, double v)
    {
        if (!s.Ledgers.TryGetValue(LedgerKey.Piece(id), out var l)) s.Ledgers[LedgerKey.Piece(id)] = l = new OrderedDictionary<string, double>();
        l[prop] = v;
    }

    /// <summary>Four counters per row name on the main map: one waiting, one placed, one gone, one placed and gone; plus others.</summary>
    private static GameState GuardBoard(int rows)
    {
        var s = new GameState { GameId = "g" };
        s.Apply(new AdvancePhase(null, new PhasePosition(50, 1, "A", 0), "", "Arrivals"));
        for (var i = 0; i < rows; i++)
        {
            var n = $"{(i % 2 == 0 ? "North" : "South")} reserve {i}";
            for (var k = 0; k < 4; k++)
            {
                var id = $"w{i}-{k}";
                Add(s, id, n, "Main");
                if (k is 1 or 3) Set(s, id, "placed", 1);
                if (k is 2 or 3) Set(s, id, "gone", 1);
            }
        }
        for (var i = 0; i < OnMap - 3 * rows; i++) Add(s, "m" + i, $"{(i % 2 == 0 ? "North" : "South")} line {i}", "Main");
        return s;
    }

    [Fact]
    public void Guarded_name_rows_refresh_cheaply()
    {
        var pk = GuardPack(Rows);
        var s = GuardBoard(Rows);
        var north = new HashSet<string> { "north" };
        ScheduleDue.For(pk, s, null, north);
        var best = double.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            s.Apply(new AddLogLine(LogKind.Calc, "tick " + i));
            best = Math.Min(best, Time(() => ScheduleDue.For(pk, s, null, north)));
        }
        var before = Time(() => Reference(pk, s, north));
        output.WriteLine($"guarded refresh best of 5: {best:F2} ms ({Rows} rows, {s.Pieces.Count} pieces); per-row reference: {before:F1} ms");
        Assert.True(best < RefreshBudgetMs, $"guarded due list refresh took {best:F1} ms (budget {RefreshBudgetMs} ms)");
    }

    [Fact]
    public void Guarded_rows_list_only_the_waiting_counters_and_match_the_reference()
    {
        var pk = GuardPack(60);
        var s = GuardBoard(60);
        s.Apply(new MarkScheduled("r3", "done"));
        var due = ScheduleDue.For(pk, s, null, null);
        Assert.Equal(new[] { "w0-0" }, due.Single(d => d.Row.Id == "r0").PieceIds);
        Assert.Equal(new[] { "w8-0", "w9-0" }, due.Single(d => d.Row.Id == "r8").PieceIds);
        foreach (var sides in new IReadOnlySet<string>?[] { null, new HashSet<string> { "north" }, new HashSet<string> { "south" },
                     new HashSet<string> { "north", "south" } })
        {
            Assert.Equal(Reference(pk, s, sides), Flat(ScheduleDue.For(pk, s, null, sides)));
            if (sides == null) continue;
            var view = PlayerView.For(s, pk, null!, sides);
            var vs = new HashSet<string>(view.ViewSides ?? (IEnumerable<string>)sides, StringComparer.Ordinal);
            Assert.Equal(Reference(pk, view, vs), Flat(ScheduleDue.For(pk, view, null, vs)));
        }
        Set(s, "w0-0", "placed", 1);   // a direct ledger edit is not a command: apply one so the memo recomputes
        s.Apply(new AddLogLine(LogKind.Calc, "placed"));
        Assert.Empty(ScheduleDue.For(pk, s, null, null).Single(d => d.Row.Id == "r0").PieceIds);
    }

    /// <summary>Shapes at the edge of the fast path: two name lists intersected, a name list under "or" with a guard (general path), a guard
    /// that errors (text in "and"), a negated name list (general path), a missing table key, and a Leave row without a zone map.</summary>
    [Fact]
    public void Guarded_shapes_match_the_reference()
    {
        var pk = GuardPack(0) with
        {
            Tables = new()
            {
                new TableDef { Id = "t", Name = "DueAt", Kind = TableKind.TwoD, RowKeys = new() { "North a" }, ColumnKeys = new() { "Turn" },
                    Cells = new() { new() { "1" } } },
            },
            Schedule = new()
            {
                new ScheduleRow { Id = "both", Turn = 1, PhaseId = "A", ZoneMapId = "Main",
                    Piece = "(name() == \"North a\" or name() == \"North b\") and not has(Placed) and (name() == \"north B\" or name() == \"North c\")" },
                new ScheduleRow { Id = "or", Turn = 1, PhaseId = "A", ZoneMapId = "Main", Piece = "name() == \"North a\" or not has(Placed)" },
                new ScheduleRow { Id = "err", Turn = 1, PhaseId = "A", ZoneMapId = "Main", Piece = "name() == \"North a\" and \"text\"" },
                new ScheduleRow { Id = "not", Turn = 1, PhaseId = "A", ZoneMapId = "Main", Piece = "not (name() == \"North a\") and not has(Placed)" },
                new ScheduleRow { Id = "key", Turn = 1, PhaseId = "A", ZoneMapId = "Main",
                    Piece = "(name() == \"North a\" or name() == \"North b\") and lookup(DueAt, name(), \"Turn\") <= turn()" },
                new ScheduleRow { Id = "away", Turn = 1, PhaseId = "A", Action = ScheduleAction.Leave,
                    Piece = "name() == \"North b\" and not has(Placed)" },
            },
        };
        var s = new GameState { GameId = "g" };
        s.Apply(new AdvancePhase(null, new PhasePosition(2, 1, "A", 0), "", "Arrivals"));
        Add(s, "a", "North a", "Main");
        Add(s, "b1", "North b", "Main");
        Add(s, "b2", "North B", "Other");
        Add(s, "c", "North c", "Main");
        Add(s, "b3", "North b", "Main");
        Set(s, "b3", "placed", 1);
        s.Apply(new AddLogLine(LogKind.Calc, "set"));
        foreach (var sides in new IReadOnlySet<string>?[] { null, new HashSet<string> { "north" } })
            Assert.Equal(Reference(pk, s, sides), Flat(ScheduleDue.For(pk, s, null, sides)));
        var due = ScheduleDue.For(pk, s, null, null);
        Assert.Equal(new[] { "b1" }, due.Single(d => d.Row.Id == "both").PieceIds);
        Assert.Equal(new[] { "a", "b1", "c" }, due.Single(d => d.Row.Id == "or").PieceIds);
        Assert.Empty(due.Single(d => d.Row.Id == "err").PieceIds);
        Assert.Equal(new[] { "b1", "c" }, due.Single(d => d.Row.Id == "not").PieceIds);
        Assert.Equal(new[] { "a" }, due.Single(d => d.Row.Id == "key").PieceIds);
        Assert.Equal(new[] { "b1", "b2" }, due.Single(d => d.Row.Id == "away").PieceIds);
    }

    [Fact]
    public void Name_key_of_filter_shapes()
    {
        static (IReadOnlyCollection<string> Names, bool Guard)? Key(string f) => ScheduleDue.NameKeyOf(Quartermaster.Rules.Expr.Parser.Parse(f));
        Assert.False(Key("name() == \"a\" or \"b\" == name()")!.Value.Guard);
        Assert.True(Key("name() == \"a\" and has(P)")!.Value.Guard);
        Assert.Equal(new[] { "b" }, Key("(name() == \"a\" or name() == \"b\") and has(P) and name() == \"B\"")!.Value.Names.Select(x => x.ToLowerInvariant()));
        Assert.Empty(Key("name() == \"a\" and name() == \"b\"")!.Value.Names);
        Assert.Null(Key("name() == \"a\" or has(P)"));
        Assert.Null(Key("not (name() == \"a\") and has(P)"));
        Assert.Null(Key("has(P) and P == 1"));
    }
}
