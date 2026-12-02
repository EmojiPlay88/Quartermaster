using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B17 #97: a property's starting value is stored the first time its <see cref="PropertyDef.DefaultWhen"/> holds on a piece.</summary>
public class B17DefaultWhenTests
{
    /// <summary>InPlay (Default 0), Strength (Default 4), Charted (starting value Strength * 2, only once InPlay == 1), Drilled (Default 3,
    /// only once InPlay == 1), Plain (starting value 7, always).</summary>
    private static RulesPack Pack() => new()
    {
        Format = 4,
        Properties = new()
        {
            new PropertyDef { Id = "inplay", Name = "InPlay", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "str", Name = "Strength", Scope = PropertyScope.Pieces, Default = 4, Visibility = Visibility.Public },
            new PropertyDef { Id = "chart", Name = "Charted", Scope = PropertyScope.Pieces, DefaultExpr = "Strength * 2", DefaultWhen = "InPlay == 1" },
            new PropertyDef { Id = "drill", Name = "Drilled", Scope = PropertyScope.Pieces, Default = 3, DefaultWhen = "InPlay == 1" },
            new PropertyDef { Id = "plain", Name = "Plain", Scope = PropertyScope.Pieces, DefaultExpr = "7" },
        },
    };

    private static GameState State()
    {
        var s = new GameState { GameId = "g" };
        foreach (var id in new[] { "u1", "u2" })
            s.Pieces[id] = new PieceInstance { Id = id, TypeString = "piece;;;unit.svg;Rifles " + id, MapId = "Main Map", Pos = new PointD(60, 40), TraitStates = new() { "" } };
        s.Ledgers[LedgerKey.Piece("u1")] = new() { ["inplay"] = 1 };
        return s;
    }

    private static double? V(GameState s, string piece, string prop) => Ledger.Get(s, LedgerKey.Piece(piece), prop);

    private static LedgerDelta InPlay(string piece) => new(LedgerKey.Piece(piece), "inplay", 0, 1, "manual", null, null, null, null);

    [Fact]
    public void Seeding_waits_for_the_condition()
    {
        var s = State();
        var seed = LedgerSeeder.BuildSeeds(s, Pack(), _ => true);
        s.Apply(seed!);
        Assert.Equal((8.0, 3.0, 7.0), (V(s, "u1", "chart")!.Value, V(s, "u1", "drill")!.Value, V(s, "u1", "plain")!.Value));
        Assert.Null(V(s, "u2", "chart"));
        Assert.Null(V(s, "u2", "drill"));
        Assert.Equal(7, V(s, "u2", "plain"));
    }

    [Fact]
    public void When_seeds_cover_only_conditional_properties()
    {
        var s = State();
        var seed = LedgerSeeder.BuildWhenSeeds(s, Pack(), null);
        Assert.NotNull(seed);
        Assert.Equal(new[] { ("chart", 8.0), ("drill", 3.0) }, seed!.Seeds.Select(x => (x.PropertyId, x.Value)).ToArray());
        Assert.All(seed.Seeds, x => Assert.Equal(LedgerKey.Piece("u1"), x.Key));
        var plainPack = Pack() with { Properties = Pack().Properties.Select(p => p with { DefaultWhen = null }).ToList() };
        Assert.Null(LedgerSeeder.BuildWhenSeeds(s, plainPack, null));
    }

    [Fact]
    public void A_stored_value_is_never_replaced()
    {
        var s = State();
        s.Ledgers[LedgerKey.Piece("u1")]["chart"] = 1;
        var seed = LedgerSeeder.BuildWhenSeeds(s, Pack(), null);
        Assert.DoesNotContain(seed!.Seeds, x => x.PropertyId == "chart");
    }

    private static GameSession Session(GameState s, RulesPack pack)
    {
        var g = new GameSession(s, "sha");
        g.ActionClosing = st => LedgerSeeder.BuildWhenSeeds(st, pack, null);
        return g;
    }

    [Fact]
    public void An_action_that_makes_it_true_seeds_in_the_same_action()
    {
        var pack = Pack();
        var g = Session(State(), pack);
        g.Execute(InPlay("u2"));
        Assert.Equal(8, V(g.State, "u2", "chart"));
        Assert.Equal(3, V(g.State, "u2", "drill"));
        Assert.Single(g.Actions);
        Assert.IsType<SeedLedger>(g.Log[^1]);
        // u1 held the condition before any action: its seeds came with this action's close too
        Assert.Equal(8, V(g.State, "u1", "chart"));

        g.Undo();
        Assert.Null(V(g.State, "u2", "chart"));
        Assert.Empty(g.Log);
        g.Redo();
        Assert.Equal(8, V(g.State, "u2", "chart"));
        Assert.Single(g.Log.OfType<SeedLedger>());   // replayed as recorded, not seeded again
    }

    [Fact]
    public void A_scope_seeds_once_after_its_last_command()
    {
        var pack = Pack();
        var s = State();
        s.Ledgers[LedgerKey.Piece("u1")]["chart"] = 1;
        s.Ledgers[LedgerKey.Piece("u1")]["drill"] = 1;
        var g = Session(s, pack);
        using (g.BeginAction("two"))
        {
            g.Execute(InPlay("u2"));
            Assert.Null(V(g.State, "u2", "chart"));   // not in the middle of the action
            g.Execute(new LedgerDelta(LedgerKey.Piece("u2"), "str", 4, 5, "manual", null, null, null, null));
        }
        Assert.Equal(10, V(g.State, "u2", "chart"));   // worked out after the action's last command
        Assert.Single(g.Actions);
        Assert.Equal(3, g.Log.Count);
        Assert.IsType<SeedLedger>(g.Log[2]);
    }

    [Fact]
    public void Folding_commands_and_no_hook_change_nothing()
    {
        var pack = Pack();
        var g = Session(State(), pack);
        g.Execute(new SetStackExpanded("x", true));   // folding: no action, no hook
        Assert.Null(V(g.State, "u1", "chart"));
        var plain = new GameSession(State(), "sha");
        plain.Execute(InPlay("u2"));
        Assert.Null(V(plain.State, "u2", "chart"));
        Assert.Single(plain.Log);
    }

    [Fact]
    public void A_failing_hook_leaves_no_half_closed_action()
    {
        // review M7: the scope is closed whatever the closing step does
        var g = new GameSession(State(), "sha");
        g.ActionClosing = _ => throw new InvalidOperationException("boom");
        var changed = new List<GameCommand>();
        g.Changed += changed.Add;
        var scope = g.BeginAction("one");
        g.Execute(InPlay("u2"));
        Assert.Throws<InvalidOperationException>(() => scope.Dispose());
        Assert.False(g.InAction);
        Assert.Single(g.Actions);
        Assert.Throws<InvalidOperationException>(() => g.Execute(InPlay("u1")));   // one-shot: same
        Assert.False(g.InAction);
        Assert.Equal(2, g.Actions.Count);
        Assert.Equal(2, changed.Count);   // listeners still hear of both commands
        g.ActionClosing = null;
        g.Undo();
        g.Undo();
        Assert.Empty(g.Log);
    }

    [Fact]
    public void A_failing_condition_warns_once_and_a_missing_value_stays_quiet()
    {
        // review I1: an error other than a missing value is reported once per property, as a failing starting value is
        var pack = Pack();
        pack.Properties.Add(new PropertyDef { Id = "bad", Name = "Broken", Scope = PropertyScope.Pieces, Default = 1, DefaultWhen = "lookup(Nowhere, 1) == 1" });
        pack.Properties.Add(new PropertyDef { Id = "boat", Name = "Boat drill", Scope = PropertyScope.Pieces, Default = 1, DefaultWhen = "marker(\"Kind\") == \"Boat\"" });
        var log = new DiagnosticLog();
        var s = State();
        LedgerSeeder.BuildWhenSeeds(s, pack, null, log);
        LedgerSeeder.BuildWhenSeeds(s, pack, null, log);
        LedgerSeeder.BuildSeeds(s, pack, _ => true, null, log);
        var w = Assert.Single(log.Items);
        Assert.Equal(DiagnosticSeverity.Warning, w.Severity);
        Assert.Equal("rules", w.Category);
        Assert.Equal("Property 'Broken': the \"default when\" condition could not be worked out: No table named 'Nowhere'", w.Message);
        Assert.Null(V(s, "u1", "bad"));
        Assert.Null(V(s, "u1", "boat"));
    }

    [Fact]
    public void The_action_end_scan_is_cheap()
    {
        // review M4: about 1300 counters and many properties, two with a condition: the per-action scan stays well under a frame budget
        var pack = Pack();
        for (var i = 0; i < 150; i++) pack.Properties.Add(new PropertyDef { Id = "x" + i, Name = "Extra" + i, Scope = PropertyScope.Pieces, Default = i });
        var s = new GameState { GameId = "g" };
        for (var i = 0; i < 1300; i++)
            s.Pieces["u" + i] = new PieceInstance { Id = "u" + i, TypeString = "piece;;;unit.svg;Rifles " + i, MapId = "Main Map", Pos = new PointD(60, 40), TraitStates = new() { "" } };
        Assert.Null(LedgerSeeder.BuildWhenSeeds(s, pack, null));   // warm-up: nothing is due (InPlay unset everywhere)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var k = 0; k < 10; k++) Assert.Null(LedgerSeeder.BuildWhenSeeds(s, pack, null));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 1500, $"10 scans took {sw.ElapsedMilliseconds} ms");
        s.Ledgers[LedgerKey.Piece("u7")] = new() { ["inplay"] = 1 };
        var seed = LedgerSeeder.BuildWhenSeeds(s, pack, null);
        Assert.Equal(new[] { ("chart", 8.0), ("drill", 3.0) }, seed!.Seeds.Select(x => (x.PropertyId, x.Value)).ToArray());
    }
}
