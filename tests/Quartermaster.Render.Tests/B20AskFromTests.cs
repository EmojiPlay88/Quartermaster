using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>B20 #78: a start entry whose asked side is the one a global numbers (1 = Red, 2 = Blue). Invented PhaseFixture sides only.</summary>
public class B20AskFromTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b20from-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    private static readonly PlayerDef Alice = new("p1", "Alice", new[] { "red" });
    private static readonly PlayerDef Bob = new("p2", "Bob", new[] { "blue" });

    public B20AskFromTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static RulesPack Pack(string sha, double lead, bool neverApplies = false)
    {
        var p = PhaseFixture.Pack(sha);
        return p with
        {
            Formulas = neverApplies ? p.Formulas.Select(f => f.Id == "f-weather" ? f with { Precondition = "turn() > 99" } : f).ToList() : p.Formulas,
            Format = 4,
            Properties = p.Properties.Append(new PropertyDef { Id = "lead", Name = "Lead", Scope = PropertyScope.Holders, Default = lead, Visibility = Visibility.Public }).ToList(),
            Phases = p.Phases.Select(x => x.Id == "ph-weather"
                ? x with { OnStart = new() { new StartEntry { FormulaId = "f-weather", ForEach = ForEachMode.Once, AskSideFrom = "lead" } } }
                : x).ToList(),
        };
    }

    private (ModuleSession S, PhaseController C, HotSeat HS, IntentExecutor X) Make(double lead, bool players = true, bool neverApplies = false, Difficulty mode = Difficulty.FullyAuto)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], mode);
        s.NewRules("t");
        s.UpdateRules(_ => Pack(s.Archive.Sha256, lead, neverApplies));
        if (players) s.Game!.Execute(new SetPlayers(new[] { Alice, Bob }));
        Func<GameCommand, GameState, GameCommand> prepare = (c, _) => c;
        var phases = new PhaseController(s, prepare);
        return (s, phases, new HotSeat(s, phases), new IntentExecutor(s, phases));
    }

    [Theory]
    [InlineData(1, "red")]
    [InlineData(2, "blue")]
    public void Run_asks_the_side_the_global_numbers_even_in_fully_automatic(double lead, string side)
    {
        var (s, c, _, _) = Make(lead);
        c.Start();
        var run = Assert.Single(s.Game!.State.Pending);
        Assert.Equal(side, run.AskSideId);
        Assert.Equal("f-weather", run.FormulaId);
    }

    [Fact]
    public void Hot_seat_hands_over_to_the_numbered_side_and_others_wait()
    {
        var (s, c, hs, _) = Make(2);
        c.Start();
        hs.TakeOver(Alice);
        Assert.Equal(Bob.Id, hs.HandoverDue()?.Id);
        s.SetViewSides(new HashSet<string> { "red" });
        Assert.Equal("Blue is playing Weather", c.View().PlayingText);
    }

    [Fact]
    public void Online_only_the_numbered_side_answers_and_presses()
    {
        var (s, c, _, x) = Make(2);
        c.Start();
        var r = x.Execute("p1", new HashSet<string> { "red" }, new NextPhaseIntent());
        Assert.False(r.Ok);
        Assert.Equal("Blue is playing Weather; wait for your phase.", r.Message);
        Assert.True(x.Execute("p2", new HashSet<string> { "blue" }, new NextPhaseIntent()).Ok);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(1.5)]
    public void A_value_that_names_no_side_queues_an_unasked_run_and_says_so(double lead)
    {
        var (s, c, _, _) = Make(lead);
        c.Start();
        var run = Assert.Single(s.Game!.State.Pending);   // never applied by itself, even in Fully automatic
        Assert.Null(run.AskSideId);
        Assert.Contains(s.Game.State.Log, l => l.Text == "Weather roll: Lead names no side, so no side is asked");
        Assert.DoesNotContain(s.Game.State.Log, l => l.Text.Contains(lead.ToString(System.Globalization.CultureInfo.InvariantCulture)) && l.Text.Contains("Lead"));
    }

    [Fact]
    public void The_asked_side_follows_the_global_when_it_changes()
    {
        var (s, c, _, _) = Make(1);
        s.Game!.Execute(new LedgerDelta(LedgerKey.Holder(HolderDef.GlobalId), "lead", 1, 2, "TEST", null, null, null, null));
        c.Start();
        Assert.Equal("blue", Assert.Single(s.Game.State.Pending).AskSideId);
    }

    [Fact]
    public void Nothing_queued_means_no_names_no_side_line()
    {
        var (s, c, _, _) = Make(0, neverApplies: true, mode: Difficulty.SemiAuto);
        c.Start();
        Assert.Empty(s.Game!.State.Pending);
        Assert.DoesNotContain(s.Game.State.Log, l => l.Text.Contains("names no side"));
    }
}
