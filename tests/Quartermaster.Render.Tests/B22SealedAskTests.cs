using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B22 #108: a sealed question asked on demand from a counter: one ask run per alliance, answers sealed until all are in, then released in
/// side order on that counter. Invented data: sides Red (<c>red</c>), Blue (<c>blue</c>) and, in the alliance test, Green (<c>green</c>,
/// allied with Red); formula "Wager" (Input bid 0-10, Global keyed Wagers by askside(), and the counter's Fuel set to 7).
/// </summary>
public class B22SealedAskTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b22ask-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    private static readonly PlayerDef Alice = new("p1", "Alice", new[] { "red" });
    private static readonly PlayerDef Bob = new("p2", "Bob", new[] { "blue" });
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };

    public B22SealedAskTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static FormulaDef Wager(List<string>? sides = null) => new()
    {
        Id = "f-wager", Name = "Wager", Text = "bid", SealedAsk = true, SealedSides = sides, AppliesTo = "startsWith(name(), \"Red\")",
        Bindings = new() { new VariableBinding { Variable = "bid", Kind = BindingKind.Input, Min = 0, Max = 10 } },
        Outputs = new()
        {
            new FormulaOutput { Target = OutputTarget.Global, Property = "p-wager", Op = OutputOp.Set, Key = "askside()" },
            new FormulaOutput { Target = OutputTarget.Unit, Property = "fuel", Op = OutputOp.Set, Expr = "7" },
        },
    };

    private (ModuleSession S, PhaseController C, IntentExecutor X) Open(bool green = false, List<string>? sealedSides = null)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(4, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto, new[] { Alice, Bob });
        s.NewRules("t");
        var p = PhaseFixture.Pack(s.Archive.Sha256);
        s.UpdateRules(_ => p with
        {
            Format = 4,
            Sides = green
                ? new()
                {
                    new SideDef { Id = "red", Name = "Red", UnitFilter = "startsWith(name(), \"Red\")", AllianceId = "a1" },
                    new SideDef { Id = "blue", Name = "Blue", UnitFilter = "startsWith(name(), \"Blue\")" },
                    new SideDef { Id = "green", Name = "Green", UnitFilter = "startsWith(name(), \"Green\")", AllianceId = "a1" },
                }
                : p.Sides,
            Properties = p.Properties.Append(new PropertyDef
            {
                Id = "p-wager", Name = "Wagers", Scope = PropertyScope.Holders, KeyedBy = "table:t-sides", Holders = new() { "global" }, Visibility = Visibility.Public,
            }).ToList(),
            Tables = p.Tables.Append(new TableDef
            {
                Id = "t-sides", Name = "Wager sides", Kind = TableKind.OneD, RowKeys = new() { "Red", "Blue", "Green" },
                ColumnKeys = new() { "Value" }, Cells = new() { new() { "1" }, new() { "2" }, new() { "3" } },
            }).ToList(),
            Formulas = p.Formulas.Append(Wager(sealedSides)).ToList(),
        });
        var c = new PhaseController(s, (cmd, st) => CommandLog.Prepare(cmd, st, s));
        c.Start();
        return (s, c, new IntentExecutor(s, c));
    }

    private static List<PendingRun> Asks(ModuleSession s) => s.Game!.State.Pending.Where(r => r.FormulaId == "f-wager").ToList();

    private static FormulaTrace Bid(ModuleSession s, PendingRun run, int bid) =>
        s.Runner!.Run(s.Game!.State, new RunRequest("f-wager", run.Units[0].PieceId, new Dictionary<string, string> { ["bid"] = bid.ToString() },
            new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()) { AskSideId = run.AskSideId });

    private static bool Answer(ModuleSession s, PhaseController c, string side, int bid)
    {
        s.SetViewSides(new HashSet<string> { side });
        var run = Asks(s).Single(r => r.AskSideId == side);
        return c.ApplyFormula(run.Id, run.Units[0].PieceId, Bid(s, run, bid), false);
    }

    private static double? WagerOf(ModuleSession s, string sideName) =>
        s.Game!.State.Keyed?.GetValueOrDefault(LedgerKey.Holder(HolderDef.GlobalId))?.GetValueOrDefault("p-wager")?.GetValueOrDefault(sideName) is { } v ? v : null;

    private static double? Fuel(ModuleSession s, string piece) => Ledger.Get(s.Game!.State, LedgerKey.Piece(piece), "fuel");

    [Fact]
    public void Ask_queues_one_sealed_run_per_side_on_the_counter()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Red);
        var mark = s.Game!.Log.Count;
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));
        var runs = Asks(s);
        Assert.Equal(new[] { "red", "blue" }, runs.Select(r => r.AskSideId).ToArray());
        Assert.All(runs, r => Assert.Equal(runs[0].Id, r.Seal));
        Assert.All(runs, r => Assert.Equal(PhaseController.SealedAskTrigger, r.Trigger));
        Assert.All(runs, r => Assert.Equal(PhaseFixture.RedOne, Assert.Single(r.Units).PieceId));
        Assert.All(runs, r => Assert.Equal("Wager", r.Units[0].Label));   // the counter's name is not shown
        Assert.Single(s.Game.Log.Skip(mark).OfType<QueueRuns>());
        Assert.Contains(s.Game.State.Log, l => l.Text == "Wager: sealed question for Red, Blue");
        Assert.Equal(PhaseController.SealedAskOpenText, c.AskSealed("f-wager", PhaseFixture.RedOne));   // one open question per counter
    }

    [Fact]
    public void Answers_are_sealed_then_released_on_the_counter()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));
        Assert.True(Answer(s, c, "blue", 3));   // Blue answers on Red's counter
        Assert.Null(WagerOf(s, "Blue"));
        Assert.Equal(40, Fuel(s, PhaseFixture.RedOne));
        Assert.True(Answer(s, c, "red", 5));
        Assert.Equal(5, WagerOf(s, "Red"));
        Assert.Equal(3, WagerOf(s, "Blue"));
        Assert.Equal(7, Fuel(s, PhaseFixture.RedOne));
        Assert.Empty(Asks(s));
    }

    [Fact]
    public void A_gone_counter_leaves_the_question_to_be_discarded()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));
        Assert.True(Answer(s, c, "red", 5));
        s.Game!.Execute(new RemovePiece(PhaseFixture.RedOne, "gone"));
        Assert.False(Answer(s, c, "blue", 3));   // nothing to answer on
        s.SetViewSides(null);
        c.Advance();
        Assert.Contains(s.Game.State.Log, l => l.Text == "Wager: not every side answered; the sealed answers were discarded");
        Assert.Empty(Asks(s));
    }

    [Fact]
    public void One_run_per_alliance()
    {
        var (s, c, _) = Open(green: true);
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));   // Red and Green are one alliance: Red answers for it
        Assert.Equal(new[] { "red", "blue" }, Asks(s).Select(r => r.AskSideId).ToArray());
        var (s2, c2, _) = Open(green: true, sealedSides: new() { "green" });
        s2.SetViewSides(Red);
        Assert.Null(c2.AskSealed("f-wager", PhaseFixture.RedOne));
        Assert.Equal(new[] { "green", "blue" }, Asks(s2).Select(r => r.AskSideId).ToArray());
    }

    [Fact]
    public void Refusals()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Blue);
        Assert.Equal(PhaseController.SealedAskRefusedText, c.AskSealed("f-wager", PhaseFixture.RedOne));   // not Blue's counter
        s.SetViewSides(Red);
        Assert.Equal(PhaseController.SealedAskRefusedText, c.AskSealed("f-weather", PhaseFixture.RedOne));   // not a sealed question
        Assert.Equal(PhaseController.SealedAskRefusedText, c.AskSealed("f-nope", PhaseFixture.RedOne));
        Assert.Empty(Asks(s));
    }

    [Fact]
    public void Guest_intent_asks_and_is_checked_on_the_host()
    {
        var (s, c, x) = Open();
        s.SetViewSides(Blue);
        Assert.False(x.Execute("p2", Blue, new SealedAskIntent("f-wager", PhaseFixture.RedOne)).Ok);   // Bob may not act on Red's counter
        Assert.Empty(Asks(s));
        Assert.True(x.Execute("p1", Red, new SealedAskIntent("f-wager", PhaseFixture.RedOne)).Ok);
        Assert.Equal(2, Asks(s).Count);
        // Bob answers his sealed run on Red's counter through an intent.
        var blue = Asks(s).Single(r => r.AskSideId == "blue");
        var r = x.Execute("p2", Blue, new FormulaIntent("f-wager", PhaseFixture.RedOne, blue.Id, new Dictionary<string, string> { ["bid"] = "2" }, false));
        Assert.True(r.Ok, r.Message);
        Assert.NotNull(Asks(s).Single(q => q.AskSideId == "blue").SealedAnswer);
    }

    [Fact]
    public void Counter_menu_offers_the_question_under_Calculate()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Red);
        var asked = new List<(string, string)>();
        var hooks = new PieceMenuHooks { ShowFormula = (_, _) => { }, AskSealed = (f, p) => asked.Add((f, p)) };
        var menu = PieceMenuModel.Build(s, "Main Map", new[] { PhaseFixture.RedOne }, null, hooks);
        var item = menu.Single(e => e.Label == "Calculate").Children.Single(e => e.Label == "Wager (sealed question)");
        Assert.True(item.Enabled);
        item.Run!();
        Assert.Equal(("f-wager", PhaseFixture.RedOne), Assert.Single(asked));
    }

    [Fact]
    public void Intent_round_trips_as_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize<GameIntent>(new SealedAskIntent("f-wager", "r1"), QuartermasterJson.Options);
        Assert.Contains("\"sealedAsk\"", json);
        Assert.Equal(new SealedAskIntent("f-wager", "r1"), System.Text.Json.JsonSerializer.Deserialize<GameIntent>(json, QuartermasterJson.Options));
        Assert.DoesNotContain("pieceId", System.Text.Json.JsonSerializer.Serialize<GameIntent>(new SealedAskIntent("f-wager", null), QuartermasterJson.Options),
            StringComparison.OrdinalIgnoreCase);
    }
}
