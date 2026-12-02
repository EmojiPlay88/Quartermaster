using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>B20 #79: an end entry of a phase without a side that asks each unit's own side. Invented PhaseFixture sides and counters only
/// (Red 1, Red 2 of Red; Blue 1 of Blue).</summary>
public class B20AskOwnerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b20owner-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    private static readonly PlayerDef Alice = new("p1", "Alice", new[] { "red" });
    private static readonly PlayerDef Bob = new("p2", "Bob", new[] { "blue" });

    public B20AskOwnerTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static RulesPack Pack(string sha, bool blueOwnsNothing)
    {
        var p = PhaseFixture.Pack(sha);
        return p with
        {
            Format = 4,
            Sides = blueOwnsNothing ? p.Sides.Select(x => x.Id == "blue" ? x with { UnitFilter = "startsWith(name(), \"Green\")" } : x).ToList() : p.Sides,
            Phases = p.Phases.Select(x => x.Id == "ph-supply"
                ? x with
                {
                    SideId = null, OnStart = new(),
                    OnEnd = new() { new StartEntry { FormulaId = "f-water", ForEach = ForEachMode.Units, AskOwner = true } },
                }
                : x).ToList(),
        };
    }

    private (ModuleSession S, PhaseController C, HotSeat HS, IntentExecutor X, List<string> Raised) Make(bool blueOwnsNothing = false)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto);
        s.NewRules("t");
        s.UpdateRules(_ => Pack(s.Archive.Sha256, blueOwnsNothing));
        s.Game!.Execute(new SetPlayers(new[] { Alice, Bob }));
        Func<GameCommand, GameState, GameCommand> prepare = (c, _) => c;
        var phases = new PhaseController(s, prepare);
        var hs = new HotSeat(s, phases);
        var raised = new List<string>();
        hs.HandoverRequired += p => raised.Add(p.Id);
        return (s, phases, hs, new IntentExecutor(s, phases), raised);
    }

    /// <summary>Start (Weather rolls by itself), Next Phase to Supply, Next Phase runs Supply's end entry.</summary>
    private static void ToSupplyEnd(PhaseController c)
    {
        c.Start();
        c.Advance();
        c.Advance();
    }

    private static bool Answer(ModuleSession s, PhaseController c, PendingRun run, string pieceId)
    {
        var trace = s.Runner!.Run(s.Game!.State, new RunRequest("f-water", pieceId, new Dictionary<string, string>(),
            new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>(), null, true));
        return c.ApplyFormula(run.Id, pieceId, trace, false);
    }

    [Fact]
    public void One_run_per_owning_side_in_side_order_even_in_fully_automatic()
    {
        var (s, c, _, _, _) = Make();
        ToSupplyEnd(c);
        Assert.Equal("ph-supply", s.Game!.State.Position!.PhaseId);   // the press stops for the rows
        var runs = s.Game.State.Pending;
        Assert.Equal(new[] { "red", "blue" }, runs.Select(r => r.AskSideId));
        Assert.Equal(new[] { PhaseFixture.RedOne, PhaseFixture.RedTwo }, runs[0].Units.Select(u => u.PieceId));
        Assert.Equal(new[] { PhaseFixture.BlueOne }, runs[1].Units.Select(u => u.PieceId));
        Assert.All(runs, r => Assert.Equal("end", r.Trigger));
    }

    [Fact]
    public void Hot_seat_hands_over_to_the_next_side_once_a_side_has_answered()
    {
        var (s, c, hs, _, raised) = Make();
        c.Start();
        c.Advance();
        hs.TakeOver(Bob);
        raised.Clear();
        c.Advance();
        Assert.Equal(new[] { "p1" }, raised);   // Red's rows come first
        hs.TakeOver(Alice);
        var red = s.Game!.State.Pending[0];
        Assert.True(Answer(s, c, red, PhaseFixture.RedOne));
        Assert.Equal(new[] { "p1" }, raised);   // Red still has a row open
        Assert.True(Answer(s, c, red, PhaseFixture.RedTwo));
        Assert.Equal(new[] { "p1", "p2" }, raised);   // Red is done: the screen goes to Blue
        Assert.Equal(Bob.Id, hs.Pending?.Id);
        hs.TakeOver(Bob);
        Assert.False(Answer(s, c, red, PhaseFixture.RedOne));   // already applied
        var blue = s.Game.State.Pending.Single(r => r.AskSideId == "blue");
        Assert.True(Answer(s, c, blue, PhaseFixture.BlueOne));
        Assert.Equal(9, s.Game.State.Ledgers[LedgerKey.Piece(PhaseFixture.BlueOne)]["water"]);
    }

    [Fact]
    public void Online_a_side_cannot_press_on_while_another_side_has_rows_open()
    {
        var (s, c, _, x, _) = Make();
        ToSupplyEnd(c);
        var r = x.Execute("p2", new HashSet<string> { "blue" }, new NextPhaseIntent());
        Assert.False(r.Ok);
        Assert.Equal("Red is playing Supply; wait for your phase.", r.Message);
        Assert.Equal(2, s.Game!.State.Pending.Count);
    }

    [Fact]
    public void A_player_view_shows_only_its_own_side_rows()
    {
        var (s, c, _, _, _) = Make();
        ToSupplyEnd(c);
        s.SetViewSides(new HashSet<string> { "blue" });
        var run = Assert.Single(s.View!.Pending);
        Assert.Equal("blue", run.AskSideId);
        Assert.Null(c.View().PlayingText);   // its own row comes first (B7)
        s.SetViewSides(new HashSet<string> { "green" });
        Assert.Empty(s.View!.Pending);
    }

    [Fact]
    public void Units_of_no_side_run_as_without_the_option()
    {
        var (s, c, _, _, _) = Make(blueOwnsNothing: true);
        ToSupplyEnd(c);
        var run = Assert.Single(s.Game!.State.Pending);   // Blue 1 has no side: applied by itself in Fully automatic
        Assert.Equal("red", run.AskSideId);
        Assert.Equal(9, s.Game.State.Ledgers[LedgerKey.Piece(PhaseFixture.BlueOne)]["water"]);
    }
}
