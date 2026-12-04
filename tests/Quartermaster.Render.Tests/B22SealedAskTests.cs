using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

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

    /// <summary>B22 review: an Obscurable trait; its state "red;" masks the counter from every side but Red.</summary>
    private const string MaskTrait = "obs;M;m.png;Mask it;I;?";
    /// <summary>B22 review: Red's masked counter (<c>rm</c>, "Red Dummy").</summary>
    private const string Masked = "rm";

    private (ModuleSession S, PhaseController C, IntentExecutor X) Open(bool green = false, List<string>? sealedSides = null,
        FormulaDef? extra = null, bool masked = false, IEnumerable<StartEntry>? supplyStart = null)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(4, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto, new[] { Alice, Bob });
        if (masked)
        {
            var type = PieceTypeParser.EncodeState(new[] { MaskTrait, "piece;;;unit.svg;Red Dummy" });
            var state = PieceTypeParser.EncodeState(new[] { "red;", "" });
            s.Game!.Execute(new AddPiece(Masked, type, state, "Main Map", new PointD(130, 50), null, "placed"));
        }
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
            }).Append(new PropertyDef { Id = "grade", Name = "Grade", Scope = PropertyScope.Pieces, Default = 6, Visibility = Visibility.Private })
            .Append(new PropertyDef { Id = "banner", Name = "Banner", Scope = PropertyScope.Pieces, Default = 4, Visibility = Visibility.Public }).ToList(),
            Tables = p.Tables.Append(new TableDef
            {
                Id = "t-sides", Name = "Wager sides", Kind = TableKind.OneD, RowKeys = new() { "Red", "Blue", "Green" },
                ColumnKeys = new() { "Value" }, Cells = new() { new() { "1" }, new() { "2" }, new() { "3" } },
            }).ToList(),
            Formulas = p.Formulas.Append(Wager(sealedSides)).Concat(extra == null ? Array.Empty<FormulaDef>() : new[] { extra }).ToList(),
            Phases = supplyStart == null ? p.Phases
                : p.Phases.Select(ph => ph.Id == "ph-supply" ? ph with { OnStart = supplyStart.ToList() } : ph).ToList(),
        });
        if (masked) s.Game!.Rebase();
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

    /// <summary>B23 (B22 review M2): an asker has one open question per formula, so a guest cannot hold another side's runs open with a
    /// question on every counter; once answered it may ask again. The runs record their asker's sides.</summary>
    [Fact]
    public void An_asker_has_one_open_question_per_formula()
    {
        var (s, c, x) = Open();
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));
        Assert.All(Asks(s), r => Assert.Equal(new[] { "red" }, r.AskedBy));
        Assert.Equal(PhaseController.SealedAskLimitText, c.AskSealed("f-wager", PhaseFixture.RedTwo));
        var guest = x.Execute("p1", Red, new SealedAskIntent("f-wager", PhaseFixture.RedTwo));
        Assert.False(guest.Ok);
        Assert.Equal(PhaseController.SealedAskLimitText, guest.Message);
        Assert.Equal(2, Asks(s).Count);
        Assert.True(Answer(s, c, "red", 3));
        Assert.True(Answer(s, c, "blue", 2));
        Assert.Empty(Asks(s));
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedTwo));   // the first question was answered
    }

    /// <summary>B23: the asker's sides stay on the host; a view keeps them only for a viewer holding one of them (on a masked counter they
    /// would tell another side whose counter it is).</summary>
    [Fact]
    public void A_view_keeps_the_asker_only_for_the_asker()
    {
        var (s, c, _) = Open();
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-wager", PhaseFixture.RedOne));
        var blueView = PlayerView.For(s.Game!.State, s.Rules!, s.Model, Blue);
        Assert.Null(Assert.Single(blueView.Pending, r => r.FormulaId == "f-wager").AskedBy);
        var redView = PlayerView.For(s.Game!.State, s.Rules!, s.Model, Red);
        Assert.Equal(new[] { "red" }, Assert.Single(redView.Pending, r => r.FormulaId == "f-wager").AskedBy);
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

    // ---- B22 final review: C1, C2, I1, I4, M3 ----

    /// <summary>A sealed question "Bluff" on a Red counter: Unit G (Grade, Private), Input bid (auto value <paramref name="auto"/>), result
    /// <paramref name="text"/>, keyed into Wagers by askside().</summary>
    private static FormulaDef Bluff(string text = "bid", string? auto = "G", string appliesTo = "startsWith(name(), \"Red\")") => new()
    {
        Id = "f-bluff", Name = "Bluff", Text = text, SealedAsk = true, AppliesTo = appliesTo,
        Bindings = new()
        {
            new VariableBinding { Variable = "G", Kind = BindingKind.Unit, Property = "grade" },
            new VariableBinding { Variable = "bid", Kind = BindingKind.Input, Min = 0, Max = 20, AutoValue = auto },
        },
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "p-wager", Op = OutputOp.Set, Key = "askside()" } },
    };

    /// <summary>A sealed question "Peek" on Red's masked counter: Unit B (Banner, Public), Input bid (typed) and Input nm (auto value from
    /// name()).</summary>
    private static FormulaDef Peek() => new()
    {
        Id = "f-peek", Name = "Peek", Text = "B + bid + nm", SealedAsk = true, AppliesTo = "startsWith(name(), \"Red\")",
        Bindings = new()
        {
            new VariableBinding { Variable = "B", Kind = BindingKind.Unit, Property = "banner" },
            new VariableBinding { Variable = "bid", Kind = BindingKind.Input, Min = 0, Max = 20 },
            new VariableBinding { Variable = "nm", Kind = BindingKind.Input, AutoValue = "if(startsWith(name(), \"Red Dummy\"), 1, 0)" },
        },
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "p-wager", Op = OutputOp.Set, Key = "askside()" } },
    };

    private static PendingRun AskOf(ModuleSession s, string formulaId, string side) =>
        s.Game!.State.Pending.Single(r => r.FormulaId == formulaId && r.AskSideId == side);

    [Fact]
    public void C1_sealed_answer_never_stores_an_input_the_engine_filled_from_the_counters_hidden_value()
    {
        var (s, c, x) = Open(extra: Bluff());
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-bluff", PhaseFixture.RedOne));
        var blue = AskOf(s, "f-bluff", "blue");
        // Bob types nothing: bid is hidden from him (its auto value reads Red's Private Grade), so the host fills it from Grade (6).
        var r = x.Execute("p2", Blue, new FormulaIntent("f-bluff", PhaseFixture.RedOne, blue.Id, new Dictionary<string, string>(), false));
        Assert.True(r.Ok, r.Message);
        var stored = AskOf(s, "f-bluff", "blue").SealedAnswer;
        Assert.NotNull(stored);
        Assert.False(stored!.ContainsKey("bid"));
        var view = PlayerView.For(s.Game!.State, s.Rules, s.Model, Blue);
        Assert.DoesNotContain(view.Pending.Where(q => q.FormulaId == "f-bluff").SelectMany(q => q.SealedAnswer ?? new Dictionary<string, string>()),
            kv => kv.Key == "bid" || kv.Value == "6");
        // The release reads bid from its auto value then.
        Assert.True(Answer2(s, c, "f-bluff", "red", PhaseFixture.RedOne, 2));
        Assert.Equal(6, WagerOf(s, "Blue"));
    }

    [Fact]
    public void C2_guest_preview_of_a_sealed_question_on_a_masked_counter_shows_nothing_of_it()
    {
        var (s, c, x) = Open(extra: Peek(), masked: true);
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-peek", Masked));
        var blue = AskOf(s, "f-peek", "blue");
        var r = x.Execute("p2", Blue, new FormulaIntent("f-peek", Masked, blue.Id, new Dictionary<string, string> { ["bid"] = "2" }, false, Preview: true));
        var v = Assert.IsType<FormulaVerdict>(r.Verdict);
        var values = v.Values ?? new Dictionary<string, string>();
        Assert.False(values.ContainsKey("B"));    // a Public value of a counter Bob sees only as a placeholder
        Assert.False(values.ContainsKey("nm"));   // a value built from its name
        Assert.DoesNotContain(values.Values, val => val == "4" || val == "7");
        Assert.Equal(FormulaBox.Hidden, v.Boxes.Single(b => b.Var == "B").State);
        Assert.Equal(FormulaBox.Hidden, v.Boxes.Single(b => b.Var == "nm").State);
        Assert.DoesNotContain("Red Dummy", v.Message ?? "");
        // The answer is still taken; the name-built Input is not stored.
        var a = x.Execute("p2", Blue, new FormulaIntent("f-peek", Masked, blue.Id, new Dictionary<string, string> { ["bid"] = "2" }, false));
        Assert.True(a.Ok, a.Message);
        var stored = AskOf(s, "f-peek", "blue").SealedAnswer!;
        Assert.Equal("2", stored["bid"]);
        Assert.False(stored.ContainsKey("nm"));
    }

    [Fact]
    public void C2_hot_seat_dialog_of_a_sealed_question_on_a_masked_counter_shows_nothing_of_it()
    {
        var (s, c, _) = Open(extra: Peek(), masked: true);
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-peek", Masked));
        s.SetViewSides(Blue);
        var f = s.Rules!.ById<FormulaDef>("f-peek")!;
        var m = new FormulaDialogModel(s.Runner!, f, Masked) { AskSideId = "blue" };
        FormulaMasking.Configure(m, s);
        Assert.Contains("B", m.Hidden);
        Assert.Contains("nm", m.Hidden);
        m.SetBoxText("bid", "2");
        var view = m.Evaluate(s.Game!.State);
        Assert.Equal(FormulaMasking.HiddenText, view.Boxes.Single(b => b.Variable == "B").Text);
        Assert.Equal(FormulaMasking.HiddenText, view.Boxes.Single(b => b.Variable == "nm").Text);
        Assert.Equal(FormulaMasking.HiddenText, view.ResultText);
        Assert.DoesNotContain("4", view.WorkingText);
        Assert.DoesNotContain("Red Dummy", view.WorkingText + view.Status);
        // Red holds the counter: nothing is hidden from it.
        s.SetViewSides(Red);
        Assert.Empty(FormulaMasking.HiddenFor(s, f, Masked));
    }

    [Fact]
    public void I1_a_failed_release_never_logs_the_raw_error_to_a_side_the_counter_hides_data_from()
    {
        var (s, c, x) = Open(extra: Bluff(text: "bid / (G - 6 + if(askside() == \"Red\", 1, 0))", auto: null));
        s.Game!.Execute(new LedgerDelta(LedgerKey.Piece(PhaseFixture.RedOne), "grade", 6, 5, "seed", null, null, null, null));
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-bluff", PhaseFixture.RedOne));
        var blue = AskOf(s, "f-bluff", "blue");
        Assert.True(x.Execute("p2", Blue, new FormulaIntent("f-bluff", PhaseFixture.RedOne, blue.Id, new Dictionary<string, string> { ["bid"] = "3" }, false)).Ok);
        s.Game.Execute(new LedgerDelta(LedgerKey.Piece(PhaseFixture.RedOne), "grade", 5, 6, "edit", null, null, null, null));   // now Blue's run divides by zero (Red's does not)
        Assert.True(Answer2(s, c, "f-bluff", "red", PhaseFixture.RedOne, 2));
        var log = s.Game.State.Log.Select(l => l.Text).ToList();
        Assert.Contains($"Bluff: Blue: {FormulaMasking.ErrorHiddenText}", log);
        Assert.DoesNotContain("Bluff: Blue: Division by zero", log);
    }

    [Fact]
    public void I4_guest_preview_of_a_sealed_run_on_another_sides_counter_masks_its_private_unit_value()
    {
        var (s, c, x) = Open(extra: Bluff(text: "G + bid", auto: null));
        s.SetViewSides(Red);
        Assert.Null(c.AskSealed("f-bluff", PhaseFixture.RedOne));
        var blue = AskOf(s, "f-bluff", "blue");
        var r = x.Execute("p2", Blue, new FormulaIntent("f-bluff", PhaseFixture.RedOne, blue.Id, new Dictionary<string, string> { ["bid"] = "3" }, false, Preview: true));
        var v = Assert.IsType<FormulaVerdict>(r.Verdict);
        var values = v.Values ?? new Dictionary<string, string>();
        Assert.False(values.ContainsKey("G"));
        Assert.DoesNotContain(values.Values, val => val == "6" || val == "9");
        Assert.Equal(FormulaBox.Hidden, v.Boxes.Single(b => b.Var == "G").State);
        Assert.Equal("3", values["bid"]);
    }

    [Fact]
    public void M3_a_guest_answers_its_sealed_start_entry_even_when_the_formula_writes_another_sides_holder()
    {
        // A sealed start entry of Red's phase: each side answers; the host applies the pack's formula at release, so the guest's write rule
        // (the Global holder during another side's phase) is not checked on the stored answer. Pinned as intended (B22 review M3).
        var poll = new FormulaDef
        {
            Id = "f-poll", Name = "Poll", Text = "bid",
            Bindings = new() { new VariableBinding { Variable = "bid", Kind = BindingKind.Input, Min = 0, Max = 10 } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "p-wager", Op = OutputOp.Set, Key = "askside()" } },
        };
        var (s, c, x) = Open(extra: poll, supplyStart: new[] { new StartEntry { FormulaId = "f-poll", ForEach = ForEachMode.Once, Sealed = true } });
        c.Advance();   // Weather -> Supply (Red's phase)
        Assert.Equal("ph-supply", s.Game!.State.Position!.PhaseId);
        var blue = AskOf(s, "f-poll", "blue");
        var r = x.Execute("p2", Blue, new FormulaIntent("f-poll", null, blue.Id, new Dictionary<string, string> { ["bid"] = "4" }, false));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("4", AskOf(s, "f-poll", "blue").SealedAnswer!["bid"]);
    }

    private static bool Answer2(ModuleSession s, PhaseController c, string formulaId, string side, string? piece, int bid)
    {
        s.SetViewSides(new HashSet<string> { side });
        var run = AskOf(s, formulaId, side);
        var t = s.Runner!.Run(s.Game!.State, new RunRequest(formulaId, piece, new Dictionary<string, string> { ["bid"] = bid.ToString() },
            new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()) { AskSideId = side });
        return c.ApplyFormula(run.Id, piece, t, false);
    }
}
