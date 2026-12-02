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

    private static RulesPack Pack(string sha, bool blueOwnsNothing, bool twice = false)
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
                    OnEnd = twice
                        ? new() { new StartEntry { FormulaId = "f-water", ForEach = ForEachMode.Units, AskOwner = true }, new StartEntry { FormulaId = "f-water", ForEach = ForEachMode.Units, AskOwner = true } }
                        : new() { new StartEntry { FormulaId = "f-water", ForEach = ForEachMode.Units, AskOwner = true } },
                }
                : x).ToList(),
        };
    }

    private (ModuleSession S, PhaseController C, HotSeat HS, IntentExecutor X, List<string> Raised) Make(bool blueOwnsNothing = false, bool twice = false)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto);
        s.NewRules("t");
        s.UpdateRules(_ => Pack(s.Archive.Sha256, blueOwnsNothing, twice));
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
    public void Several_entries_hand_over_once_per_side_not_back_and_forth()
    {
        var (s, c, hs, _, raised) = Make(twice: true);
        c.Start();
        c.Advance();
        hs.TakeOver(Alice);
        raised.Clear();
        c.Advance();
        Assert.Equal(new[] { "red", "blue", "red", "blue" }, s.Game!.State.Pending.Select(r => r.AskSideId));
        foreach (var run in s.Game.State.Pending.Where(r => r.AskSideId == "red").ToList())
        {
            Assert.True(Answer(s, c, run, PhaseFixture.RedOne));
            Assert.True(Answer(s, c, run, PhaseFixture.RedTwo));
        }
        Assert.Equal(new[] { "p2" }, raised);   // one hand-over, after Red's last row
    }

    [Fact]
    public void Removing_the_piece_of_a_sides_last_row_hands_over()
    {
        var (s, c, hs, _, raised) = Make();
        c.Start();
        c.Advance();
        hs.TakeOver(Alice);
        raised.Clear();
        c.Advance();
        Assert.Empty(raised);   // Red's rows come first: Alice keeps the screen
        Func<GameCommand, GameState, GameCommand> prepare = (cmd, _) => cmd;
        new LocalActions(s, c, new HistoryController(s, c, prepare), prepare)
            .PieceCommands(new GameCommand[] { new RemovePiece(PhaseFixture.RedOne), new RemovePiece(PhaseFixture.RedTwo) });
        Assert.Equal(new[] { "p2" }, raised);   // Red's rows are gone: Blue answers next
        Assert.Equal("blue", PhaseController.OpenAskSide(s.Game!.State));
    }

    private const string BlueWaits = "Blue is playing Supply; wait for your phase.";

    [Fact]
    public void Next_phase_is_refused_while_another_side_has_rows_even_with_own_rows_open()
    {
        var (s, c, hs, _, _) = Make();
        ToSupplyEnd(c);
        hs.TakeOver(Alice);   // hot-seat; an online host or a turn-file player holding Red presses the same way
        Assert.Null(c.View().PlayingText);   // Red's own rows are open: the panel is Red's
        Assert.Equal(BlueWaits, c.OtherSideAsking());
        Assert.Null(c.Advance());
        Assert.Equal("ph-supply", s.Game!.State.Position!.PhaseId);
        Assert.Equal(2, s.Game.State.Pending.Count);
        Assert.Equal(BlueWaits, c.View().Notice);
    }

    [Fact]
    public void The_host_may_override_and_the_override_is_logged()
    {
        var (s, c, hs, _, _) = Make();
        ToSupplyEnd(c);
        hs.TakeOver(Alice);
        Assert.Equal("Blue has not answered yet. Discard their open rows and go on?", PhaseController.DiscardAsksQuestion("Blue"));
        c.Advance(false, discardOpenAsks: true);
        Assert.NotEqual("ph-supply", s.Game!.State.Position!.PhaseId);
        Assert.Contains(s.Game.State.Log, l => l.Text == "Next Phase pressed before Blue answered: their open rows were discarded");
    }

    [Fact]
    public void Solo_presses_are_not_gated()
    {
        var (s, c, _, _, _) = Make();
        s.Game!.Execute(new SetPlayers(Array.Empty<PlayerDef>()));
        ToSupplyEnd(c);
        Assert.Equal(2, s.Game.State.Pending.Count);
        Assert.Null(c.OtherSideAsking());   // no seats: the player plays every side
        c.Advance();
        Assert.NotEqual("ph-supply", s.Game!.State.Position!.PhaseId);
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

    private sealed class DiscardUi(bool discard) : IPhaseUi
    {
        public readonly List<string> Asked = new();
        public readonly List<string> Statuses = new();
        public Task<bool> ConfirmOpenDecisions(IReadOnlyList<Decision> open) => Task.FromResult(true);
        public Task<bool> ConfirmDiscardAsks(string question) { Asked.Add(question); return Task.FromResult(discard); }
        public Task<CheckpointRow?> PickCheckpoint(IReadOnlyList<CheckpointRow> rows, bool confirmOnly) => Task.FromResult<CheckpointRow?>(null);
        public void OpenUnitDialog(string formulaId, string? pieceId, string runId, double? moved) { }
        public void OpenBatch(string runId) { }
        public Task<MissingInputResult> AskMissing(PendingRun run) => Task.FromResult(MissingInputResult.Cancel);
        public void CloseFormulaWindows() { }
        public void Centre(string pieceId) { }
        public void Status(string text) => Statuses.Add(text);
        public void RevealPhasePanel() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Next_phase_asks_the_local_player_before_discarding_another_sides_rows(bool discard)
    {
        var (s, c, hs, _, _) = Make();
        ToSupplyEnd(c);
        hs.TakeOver(Alice);
        Func<GameCommand, GameState, GameCommand> prepare = (cmd, _) => cmd;
        var h = new HistoryController(s, c, prepare);
        var port = new LocalActions(s, c, h, prepare);
        var ui = new DiscardUi(discard);
        await new PhaseRunDispatch(s, c, h, () => port, ui, null, () => DateTimeOffset.UnixEpoch).NextPhase();
        Assert.Equal(new[] { PhaseController.DiscardAsksQuestion("Blue") }, ui.Asked);
        if (discard) Assert.NotEqual("ph-supply", s.Game!.State.Position!.PhaseId);
        else
        {
            Assert.Equal("ph-supply", s.Game!.State.Position!.PhaseId);
            Assert.Equal(new[] { BlueWaits }, ui.Statuses);
        }
    }

    [Fact]
    public async Task A_host_with_no_rows_of_its_own_may_press_next_and_is_asked_before_discarding()
    {
        var (s, c, hs, _, _) = Make();
        ToSupplyEnd(c);
        hs.TakeOver(Alice);
        var red = s.Game!.State.Pending.Single(r => r.AskSideId == "red");
        Assert.True(Answer(s, c, red, PhaseFixture.RedOne));
        Assert.True(Answer(s, c, red, PhaseFixture.RedTwo));
        s.SetViewSides(new HashSet<string> { "red" });   // the host (or the player at the screen) holds Red; Blue's rows are open
        var v = c.View();
        Assert.Equal("Blue is playing Supply", v.PlayingText);
        Assert.True(v.MayDiscardAsks);
        Assert.True(PhaseTexts.Panel(v, "red").NextEnabled);   // Next stays pressable: the confirm decides
        Func<GameCommand, GameState, GameCommand> prepare = (cmd, _) => cmd;
        var h = new HistoryController(s, c, prepare);
        var port = new LocalActions(s, c, h, prepare);
        var ui = new DiscardUi(true);
        await new PhaseRunDispatch(s, c, h, () => port, ui, null, () => DateTimeOffset.UnixEpoch).NextPhase();
        Assert.Equal(new[] { PhaseController.DiscardAsksQuestion("Blue") }, ui.Asked);
        Assert.NotEqual("ph-supply", s.Game.State.Position!.PhaseId);
        Assert.Contains(s.Game.State.Log, l => l.Text == PhaseController.DiscardedAsksText("Blue"));
    }

    [Fact]
    public void Another_sides_phase_stays_unpressable()
    {
        var (s, c, _, _, _) = Make();
        ToSupplyEnd(c);
        c.Advance(false, discardOpenAsks: true);   // on to Movement, Red's phase
        s.SetViewSides(new HashSet<string> { "blue" });
        var v = c.View();
        Assert.Equal("Red is playing Movement", v.PlayingText);
        Assert.False(v.MayDiscardAsks);   // only open ask rows may be discarded, never another side's phase
        Assert.False(PhaseTexts.Panel(v, "blue").NextEnabled);
    }
}
