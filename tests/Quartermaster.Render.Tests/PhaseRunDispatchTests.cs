using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>Next Phase, pending-run and Step Back dispatch shared by both apps. Invented pack from PhaseFixture; temp roots only.</summary>
public class PhaseRunDispatchTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-dispatch-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public PhaseRunDispatchTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static readonly DateTimeOffset Stamp = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public required ModuleSession S;
        public required PhaseController C;
        public required HistoryController H;
        public required RecordingPort Port;
        public required FakeUi Ui;
        public required PhaseRunDispatch D;
        public required List<string> Order;
        public string? Position => S.Game!.State.Position?.PhaseId;
    }

    /// <param name="asking">False: a UI written before B5, without <see cref="IPhaseUi.AskRepeat"/> (its default continues).</param>
    private Rig Make(Difficulty d, Func<RulesPack, RulesPack>? tweak = null, bool autosaver = true, bool asking = true)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache"), Path.Combine(_tmp, "root"));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], d);
        s.NewRules("t");
        s.UpdateRules(_ => { var p = PhaseFixture.Pack(s.Archive.Sha256); return tweak == null ? p : tweak(p); });
        Func<GameCommand, GameState, GameCommand> prepare = (cmd, _) => cmd;
        var c = new PhaseController(s, prepare);
        var h = new HistoryController(s, c, prepare);
        var order = new List<string>();
        var port = new RecordingPort(new LocalActions(s, c, h, prepare), order);
        var ui = asking ? new AskingUi(order) : new FakeUi(order);
        var saver = autosaver
            ? new Autosaver(() => s.Archive.Sha256, p => { order.Add("save"); File.WriteAllText(p, "x"); }, Path.Combine(_tmp, "saves"))
            : null;
        var dispatch = new PhaseRunDispatch(s, c, h, () => port, ui, saver, () => Stamp);
        return new Rig { S = s, C = c, H = h, Port = port, Ui = ui, D = dispatch, Order = order };
    }

    private static RulesPack NoAutoTerrain(RulesPack p) => p with
    {
        Formulas = p.Formulas.Select(f => f.Id != "f-fuel" ? f : f with
        {
            Bindings = f.Bindings.Select(b => b.Variable == "Terrain" ? b with { AutoValue = null } : b).ToList(),
        }).ToList(),
    };

    private static MovePieces Move(string id, int x) => new(new[] { id }, "Main Map", new PointD(x, 50), null);

    private static void ToMovement(PhaseController c) { c.Start(); c.Advance(); c.Advance(); }

    // ---- Next Phase ----

    [Fact]
    public async Task Next_turn_without_phases_uses_fallback()
    {
        var r = Make(Difficulty.FullyAuto, p => p with { Phases = new(), Blocks = new() });
        var fell = 0;
        Assert.True(await r.D.NextTurnCommand(() => { fell++; return true; }));
        Assert.Equal(1, fell);
        Assert.DoesNotContain("next", r.Order);

        var phased = Make(Difficulty.FullyAuto);
        Assert.True(await phased.D.NextTurnCommand(() => { fell++; return true; }));
        Assert.Equal(1, fell);
        Assert.Equal("ph-weather", phased.Position);   // Start game
        Assert.Contains("next", phased.Order);
    }

    [Fact]
    public async Task Next_phase_with_open_decisions_asks_and_go_back_keeps_phase()
    {
        var r = Make(Difficulty.SemiAuto);
        var advanced = 0;
        r.D.Advanced += () => advanced++;
        await r.D.NextPhase();             // Start game: no question
        Assert.Equal("ph-weather", r.Position);
        Assert.Equal(1, advanced);
        Assert.NotEmpty(r.C.View().Decisions);   // the weather roll waits

        r.Ui.Continue = false;
        await r.D.NextPhase();
        Assert.Equal(1, r.Ui.ConfirmCalls);
        Assert.Equal("ph-weather", r.Position);
        Assert.Equal(1, advanced);

        r.Ui.Continue = true;
        await r.D.NextPhase();
        Assert.Equal(2, r.Ui.ConfirmCalls);
        Assert.Equal("ph-supply", r.Position);
        Assert.Equal("Pass to Red player", r.Ui.Statuses[^1]);
        Assert.Equal(2, advanced);
    }

    [Fact]
    public async Task Next_phase_reentry_returns_immediately()
    {
        var r = Make(Difficulty.SemiAuto);
        r.C.Start();
        var gate = new TaskCompletionSource<bool>();
        r.Ui.ConfirmTask = gate.Task;
        var first = r.D.NextPhase();
        Assert.False(first.IsCompleted);
        var second = r.D.NextPhase();
        Assert.True(second.IsCompleted);
        Assert.Equal(1, r.Ui.ConfirmCalls);
        gate.SetResult(true);
        await first;
        Assert.Equal("ph-supply", r.Position);
        Assert.Equal(1, r.Order.Count(x => x == "next"));
    }

    [Fact]
    public async Task Next_phase_replaying_or_other_side_says_why()
    {
        var r = Make(Difficulty.SemiAuto);
        r.C.Start();
        r.S.SetViewSides(new HashSet<string> { "blue" });
        r.C.Advance();   // Supply: Red's phase
        await r.D.NextPhase();
        Assert.Equal("Red is playing Supply", r.Ui.Statuses[^1]);
        Assert.Equal("ph-supply", r.Position);
        Assert.Equal(0, r.Ui.ConfirmCalls);
    }

    // ---- Next Phase: the repeat question (B5 #6) and game over (B5 #73) ----

    /// <summary>The Round block (Movement–Combat) repeats until a player stops.</summary>
    private static RulesPack OpenRound(RulesPack p) =>
        p with { Blocks = new() { new PhaseBlock { FirstPhaseId = "ph-move", LastPhaseId = "ph-combat", Count = 0, Label = "Round" } } };

    /// <summary>Start, then Next Phase until Combat (Weather, Supply, Movement, Combat).</summary>
    private static void ToCombat(Rig r)
    {
        r.C.Start(); r.C.Advance(); r.C.Advance(); r.C.Advance();
        Assert.Equal("ph-combat", r.Position);
    }

    [Fact]
    public async Task Dispatch_asks_repeat_and_passes_choice()
    {
        var r = Make(Difficulty.FullyAuto, OpenRound);
        ToCombat(r);
        var advanced = 0;
        r.D.Advanced += () => advanced++;
        r.Ui.Repeat = true;
        await r.D.NextPhase();
        Assert.Equal(new RepeatAsk("Round", 1), Assert.Single(r.Ui.Asked));
        Assert.Equal("next repeat", r.Order[^1]);
        Assert.Equal(("ph-move", 2), (r.Position, r.S.Game!.State.Position!.Repeat));
        Assert.Equal(1, advanced);

        await r.D.NextPhase();   // Movement: nothing to choose
        Assert.Single(r.Ui.Asked);
        r.Ui.Repeat = false;
        await r.D.NextPhase();   // Combat, Round 2: Continue
        Assert.Equal(new RepeatAsk("Round", 2), r.Ui.Asked[^1]);
        Assert.Equal("next", r.Order[^1]);
        Assert.Equal("ph-end", r.Position);
    }

    [Fact]
    public async Task Dispatch_cancel_does_nothing()
    {
        var r = Make(Difficulty.FullyAuto, OpenRound);
        ToCombat(r);
        var advanced = 0;
        r.D.Advanced += () => advanced++;
        var actions = r.S.Game!.Actions.Count;
        r.Ui.Repeat = null;
        await r.D.NextPhase();
        Assert.Single(r.Ui.Asked);
        Assert.DoesNotContain(r.Order, x => x.StartsWith("next"));
        Assert.Equal("ph-combat", r.Position);
        Assert.Equal(actions, r.S.Game.Actions.Count);
        Assert.Equal(0, advanced);
    }

    [Fact]
    public async Task Dispatch_no_question_without_open_block()
    {
        var r = Make(Difficulty.FullyAuto);   // the fixture's Round block repeats a fixed 2 times
        ToCombat(r);
        r.Ui.Repeat = null;                   // would cancel if asked
        await r.D.NextPhase();
        Assert.Empty(r.Ui.Asked);
        Assert.Equal("next", r.Order[^1]);
        Assert.Equal(("ph-move", 2), (r.Position, r.S.Game!.State.Position!.Repeat));
    }

    [Fact]
    public async Task Dispatch_end_entries_first_then_asks()
    {
        // Fully automatic: the first press runs Combat's end entries and stays (with a notice); the next press asks.
        var r = Make(Difficulty.FullyAuto, p => OpenRound(p) with
        {
            Phases = p.Phases.Select(x => x.Id != "ph-combat" ? x : x with
            {
                OnEnd = new() { new StartEntry { FormulaId = "f-weather", ForEach = ForEachMode.Once } },
            }).ToList(),
        });
        ToCombat(r);
        r.Ui.Repeat = true;
        await r.D.NextPhase();
        Assert.Empty(r.Ui.Asked);
        Assert.Equal("ph-combat", r.Position);
        Assert.Equal(PhaseController.RepeatStopText("Round"), r.C.View().Notice);
        await r.D.NextPhase();
        Assert.Equal(new RepeatAsk("Round", 1), Assert.Single(r.Ui.Asked));
        Assert.Equal(("ph-move", 2), (r.Position, r.S.Game!.State.Position!.Repeat));
    }

    [Fact]
    public async Task Old_ui_default_continues()
    {
        var r = Make(Difficulty.FullyAuto, OpenRound, asking: false);
        ToCombat(r);
        await r.D.NextPhase();
        Assert.Empty(r.Ui.Asked);
        Assert.Equal("next", r.Order[^1]);
        Assert.Equal("ph-end", r.Position);
    }

    [Fact]
    public async Task Dispatch_game_over_status()
    {
        var r = Make(Difficulty.FullyAuto, p => p with { LastTurn = 1 });
        r.C.Start();
        for (var i = 0; i < 20 && r.Position != "ph-end"; i++) r.C.Advance();
        await r.D.NextPhase();   // the last turn has been played
        Assert.NotNull(r.S.Game!.State.GameOver);
        var nexts = r.Order.Count(x => x.StartsWith("next"));
        var actions = r.S.Game.Actions.Count;
        await r.D.NextPhase();
        Assert.Equal("The game is over.", r.Ui.Statuses[^1]);
        Assert.Equal(nexts, r.Order.Count(x => x.StartsWith("next")));
        Assert.Equal(actions, r.S.Game.Actions.Count);
    }

    [Fact]
    public void Jump_to_decision_by_kind()
    {
        var r = Make(Difficulty.SemiAuto);
        r.D.JumpToDecision(new Decision(DecisionKind.Checklist, "Resolve attacks", 2, null, Array.Empty<string>()));
        Assert.Equal(new[] { "reveal", "checklist 2" }, r.Ui.Calls);
        r.Ui.Calls.Clear();
        r.D.JumpToDecision(new Decision(DecisionKind.Warning, "Out of fuel", 0, null, new[] { "r1" }));
        Assert.Equal(new[] { "centre r1" }, r.Ui.Calls);
    }

    // ---- pending runs ----

    [Fact]
    public async Task Fully_auto_applies_without_dialog()
    {
        var r = Make(Difficulty.SemiAuto);
        r.C.Start();   // the weather roll waits
        var run = Assert.Single(r.S.Game!.State.Pending);
        r.C.SetDifficulty(Difficulty.FullyAuto);
        await r.D.OpenPendingRun(run.Id);
        Assert.Empty(r.S.Game.State.Pending);
        Assert.Equal("Weather roll: 1 unit(s) calculated automatically", r.Ui.Statuses[^1]);
        Assert.Empty(r.Ui.Calls);
        Assert.Contains("apply-missing", r.Order);

        await r.D.OpenPendingRun("gone");
        Assert.Equal("That calculation is no longer waiting.", r.Ui.Statuses[^1]);
    }

    [Fact]
    public async Task Ask_run_of_a_side_not_held_is_refused_on_open()
    {
        // Weather (no side) asks Red for its roll (spec #72).
        var r = Make(Difficulty.SemiAuto, p => p with
        {
            Phases = p.Phases.Select(x => x.Id != "ph-weather" ? x : x with
            {
                OnStart = new() { new StartEntry { FormulaId = "f-weather", ForEach = ForEachMode.Once, AskSideId = "red" } },
            }).ToList(),
        });
        r.C.Start();
        var run = Assert.Single(r.S.Game!.State.Pending);
        r.S.SetViewSides(new HashSet<string> { "blue" });
        await r.D.OpenPendingRun(run.Id);
        Assert.Equal("That calculation belongs to a side you don't hold.", r.Ui.Statuses[^1]);
        Assert.Empty(r.Ui.Calls);
        Assert.Single(r.S.Game.State.Pending);

        r.S.SetViewSides(new HashSet<string> { "red" });
        await r.D.OpenPendingRun(run.Id);
        Assert.NotEmpty(r.Ui.Calls);   // the asked side opens it
    }

    /// <summary>The weather roll also reads a picked piece's Water (times zero): a pick is per unit, never auto-filled.</summary>
    private static RulesPack PickInWeather(RulesPack p) => p with
    {
        Formulas = p.Formulas.Select(f => f.Id != "f-weather" ? f : f with
        {
            Text = "R + P * 0",
            Bindings = f.Bindings.Append(new VariableBinding { Variable = "P", Kind = BindingKind.Piece, Property = "water" }).ToList(),
        }).ToList(),
    };

    [Fact]
    public async Task Fully_auto_piece_binding_opens_the_unit_dialog()
    {
        var r = Make(Difficulty.FullyAuto, PickInWeather);
        r.C.Start();
        var run = Assert.Single(r.S.Game!.State.Pending);
        r.Ui.Calls.Clear();
        r.Order.Clear();
        await r.D.OpenPendingRun(run.Id);
        Assert.Equal(new[] { $"unit f-weather - {run.Id} -" }, r.Ui.Calls);   // straight to the dialog: no missing-input question
        Assert.DoesNotContain("apply-missing", r.Order);
        Assert.Single(r.S.Game!.State.Pending);

        // The player picks in that dialog and the run applies.
        var m = new FormulaDialogModel(r.S.Runner!, r.S.Rules!.ById<FormulaDef>("f-weather")!, null);
        FormulaMasking.Configure(m, r.S);
        var label = m.Evaluate(r.S.Game!.State).Boxes.Single(b => b.Variable == "P").Choices![0];
        m.SetBoxText("P", label);
        var v = m.Evaluate(r.S.Game!.State);
        Assert.True(v.CanApply, v.Status);
        Assert.True(r.Port.ApplyTrace(run.Id, null, v.Trace, false));
        Assert.Empty(r.S.Game!.State.Pending);
    }

    [Fact]
    public async Task Fully_auto_missing_input_asks_then_per_unit_opens_units()
    {
        var r = Make(Difficulty.FullyAuto, NoAutoTerrain);
        ToMovement(r.C);
        r.C.ExecuteMove(new[] { new MovePieces(new[] { "r1", "r2" }, "Main Map", new PointD(130, 50), null) });
        var run = Assert.Single(r.S.Game!.State.Pending, x => x.FormulaId == "f-fuel");

        r.Ui.Missing = MissingInputResult.Cancel;
        await r.D.OpenPendingRun(run.Id);
        Assert.Equal(new[] { "ask " + run.Id }, r.Ui.Calls);

        r.Ui.Calls.Clear();
        r.Ui.Missing = MissingInputResult.PerUnit;
        await r.D.OpenPendingRun(run.Id);
        Assert.Equal(new[] { "ask " + run.Id, "batch " + run.Id }, r.Ui.Calls);

        r.Ui.Calls.Clear();
        r.Ui.Missing = MissingInputResult.Ok;
        await r.D.OpenPendingRun(run.Id);
        Assert.Equal(new[] { "ask " + run.Id }, r.Ui.Calls);
    }

    [Fact]
    public async Task Semi_auto_one_unit_opens_unit_dialog_many_opens_batch()
    {
        var r = Make(Difficulty.SemiAuto);
        r.C.Start();
        var weather = Assert.Single(r.S.Game!.State.Pending);
        await r.D.OpenPendingRun(weather.Id);
        Assert.Equal(new[] { $"unit f-weather - {weather.Id} -" }, r.Ui.Calls);

        r.C.Advance(); r.C.Advance();   // Movement (the weather run is dropped)
        r.C.ExecuteMove(new[] { new MovePieces(new[] { "r1", "r2" }, "Main Map", new PointD(130, 50), null) });
        var fuel = Assert.Single(r.S.Game.State.Pending, x => x.FormulaId == "f-fuel");
        r.Ui.Calls.Clear();
        await r.D.OpenPendingRun(fuel.Id);
        Assert.Equal(new[] { "batch " + fuel.Id }, r.Ui.Calls);

        r.Ui.Calls.Clear();
        r.D.OpenBatchRow(fuel.Id, 1);
        Assert.Equal(new[] { $"unit f-fuel r2 {fuel.Id} {fuel.Units[1].Moved}" }, r.Ui.Calls);
    }

    [Fact]
    public void Runs_queued_says_how_many_and_opens_each_unless_held()
    {
        var r = Make(Difficulty.SemiAuto);
        r.C.Start();
        var runs = r.S.Game!.State.Pending.ToList();
        r.D.HoldRuns = _ => true;
        r.D.OnRunsQueued(runs);
        Assert.Equal("1 calculation(s) waiting in the phase panel", r.Ui.Statuses[^1]);
        Assert.Empty(r.Ui.Calls);
        r.D.HoldRuns = null;
        r.D.OnRunsQueued(runs);
        Assert.Single(r.Ui.Calls, x => x.StartsWith("unit f-weather", StringComparison.Ordinal));
    }

    /// <summary>Weather (no side): Red answers a River level roll (spec #72).</summary>
    private static RulesPack AskRed(RulesPack p) => p with
    {
        Properties = p.Properties.Append(new PropertyDef { Id = "river", Name = "River", Scope = PropertyScope.Holders }).ToList(),
        Formulas = p.Formulas.Append(new FormulaDef
        {
            Id = "f-river", Name = "River level roll", Text = "R",
            Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6 } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "river", Op = OutputOp.Set } },
        }).ToList(),
        Phases = p.Phases.Select(x => x.Id != "ph-weather" ? x : x with
        {
            OnStart = new() { new StartEntry { FormulaId = "f-river", ForEach = ForEachMode.Once, AskSideId = "red" } },
        }).ToList(),
    };

    [Fact]
    public async Task Runs_queued_skips_ask_run_of_unheld_side_and_next_phase_waits()
    {
        var r = Make(Difficulty.SemiAuto, AskRed);
        r.S.Game!.Execute(new SetPlayers(new[] { new PlayerDef("p1", "Alice", new[] { "red" }), new PlayerDef("p2", "Bob", new[] { "blue" }) }));
        r.C.Start();
        var runs = r.S.Game.State.Pending.ToList();
        Assert.Equal("red", Assert.Single(runs).AskSideId);

        r.S.SetViewSides(new HashSet<string> { "blue" });
        r.D.OnRunsQueued(runs);
        Assert.Equal(new[] { "1 calculation(s) waiting in the phase panel" }, r.Ui.Statuses);   // no refusal of something never tried
        Assert.Empty(r.Ui.Calls);

        await r.D.NextPhase();   // Blue cannot skip Red's answer: the confirm (this UI's default: Wait) holds the press
        Assert.Equal("Red is playing Weather; wait for your phase.", r.Ui.Statuses[^1]);
        Assert.Equal("ph-weather", r.Position);
        Assert.Equal("Red is playing Weather", r.C.View().PlayingText);

        r.S.SetViewSides(new HashSet<string> { "red" });
        Assert.Null(r.C.View().PlayingText);
        r.D.OnRunsQueued(runs);
        Assert.Single(r.Ui.Calls, x => x.StartsWith("unit f-river", StringComparison.Ordinal));
    }

    [Fact]
    public void Difficulty_change_closes_formula_windows()
    {
        var r = Make(Difficulty.SemiAuto);
        r.D.OnDifficultyChanged();
        Assert.Equal(new[] { "close" }, r.Ui.Calls);
        Assert.Equal("Difficulty changed — reopen from the phase panel", r.Ui.Statuses[^1]);
    }

    // ---- step back and autosave ----

    [Fact]
    public async Task Step_back_to_start_saves_forced_then_rewinds_and_closes_windows()
    {
        var r = Make(Difficulty.FullyAuto);
        ToMovement(r.C);
        r.C.ExecuteMove(new[] { Move("r1", 130) });
        var saved = 0;
        r.D.Autosaved += () => saved++;
        r.Order.Clear();
        await r.D.StepBackToStart();
        Assert.Equal(new[] { "pick 1 confirm", "save", "stepback Movement", "close" }, r.Order);
        Assert.Equal(1, saved);
        Assert.Equal("Stepped back — reopen from the phase panel", r.Ui.Statuses[^1]);
        Assert.Equal(PhaseRunDispatch.SteppedBackText, r.Ui.Statuses[^1]);
        Assert.Equal("ph-move", r.Position);
        Assert.True(r.H.CanRedo);
    }

    [Fact]
    public async Task Step_back_to_lists_checkpoints_and_rewinds_to_the_pick()
    {
        var r = Make(Difficulty.FullyAuto);
        ToMovement(r.C);
        r.Ui.Pick = rows => rows.Single(x => x.Phase == "Supply");
        var n = r.H.Checkpoints().Count;
        Assert.True(n > 1);
        r.Order.Clear();
        await r.D.StepBackTo();
        Assert.Equal($"pick {n} list", r.Order[0]);
        Assert.Equal("ph-supply", r.Position);
        Assert.Contains("stepback Supply", r.Order);
    }

    [Fact]
    public async Task Step_back_to_cancelled_does_nothing()
    {
        var r = Make(Difficulty.FullyAuto);
        ToMovement(r.C);
        r.Ui.Pick = _ => null;
        r.Order.Clear();
        await r.D.StepBackTo();
        await r.D.StepBackToStart();
        Assert.Equal(new[] { "pick", "pick" }, r.Order.Select(x => x.Split(' ')[0]));
        Assert.Empty(r.Ui.Statuses);
        Assert.Equal("ph-move", r.Position);
        Assert.False(r.H.CanRedo);
    }

    [Fact]
    public async Task Step_back_declined_by_history_closes_nothing()
    {
        var r = Make(Difficulty.FullyAuto);
        ToMovement(r.C);
        r.Ui.Pick = rows => rows[0] with { LogIndex = 9999 };   // no longer in this game's history
        r.Order.Clear();
        await r.D.StepBackTo();
        Assert.DoesNotContain("close", r.Order);
        Assert.Empty(r.Ui.Statuses);
    }

    [Fact]
    public void Phase_boundary_autosaves()
    {
        var r = Make(Difficulty.FullyAuto);
        var saved = 0;
        r.D.Autosaved += () => saved++;
        r.D.OnPhaseBoundary();
        Assert.Equal(new[] { "save" }, r.Order);
        Assert.Equal(1, saved);

        r.D.AutosaveMinutes = () => 0;   // autosave off: the boundary writes nothing
        r.D.OnPhaseBoundary();
        Assert.Single(r.Order);
        r.D.AutosaveMinutes = () => 5;
        r.D.OnPhaseBoundary();
        Assert.Equal(2, r.Order.Count);

        Make(Difficulty.FullyAuto, autosaver: false).D.OnPhaseBoundary();   // no autosaver: nothing to do
    }

    // ---- fakes ----

    private class FakeUi(List<string> order) : IPhaseUi
    {
        /// <summary>The answer an <see cref="AskingUi"/> gives (true = another pass, false = Continue, null = Cancel).</summary>
        public bool? Repeat;
        public readonly List<RepeatAsk> Asked = new();

        public readonly List<string> Calls = new();
        public readonly List<string> Statuses = new();
        public bool Continue = true;
        public Task<bool>? ConfirmTask;
        public int ConfirmCalls;
        public MissingInputResult Missing = MissingInputResult.Cancel;
        public Func<IReadOnlyList<CheckpointRow>, CheckpointRow?> Pick = rows => rows[0];

        private void Call(string c) { Calls.Add(c); order.Add(c); }

        public Task<bool> ConfirmOpenDecisions(IReadOnlyList<Decision> open) { ConfirmCalls++; return ConfirmTask ?? Task.FromResult(Continue); }

        public Task<CheckpointRow?> PickCheckpoint(IReadOnlyList<CheckpointRow> rows, bool confirmOnly)
        {
            order.Add($"pick {rows.Count} {(confirmOnly ? "confirm" : "list")}");
            return Task.FromResult(Pick(rows));
        }

        public void OpenUnitDialog(string formulaId, string? pieceId, string runId, double? moved) => Call($"unit {formulaId} {pieceId ?? "-"} {runId} {moved?.ToString() ?? "-"}");
        public void OpenBatch(string runId) => Call("batch " + runId);
        public Task<MissingInputResult> AskMissing(PendingRun run) { Call("ask " + run.Id); return Task.FromResult(Missing); }
        public void CloseFormulaWindows() => Call("close");
        public void Centre(string pieceId) => Call("centre " + pieceId);
        public void Status(string text) => Statuses.Add(text);
        public void RevealPhasePanel() => Call("reveal");
        public void SelectChecklist(int index) => Call("checklist " + index);
    }

    /// <summary>A UI that answers the repeat question (B5 #6).</summary>
    private sealed class AskingUi(List<string> order) : FakeUi(order), IPhaseUi
    {
        public Task<bool?> AskRepeat(RepeatAsk ask) { Asked.Add(ask); return Task.FromResult(Repeat); }
    }

    private sealed class RecordingPort(IActionPort inner, List<string> order) : IActionPort
    {
        public bool IsRemote => inner.IsRemote;
        public void Move(IReadOnlyList<MovePieces> moves) => inner.Move(moves);
        public void PieceCommand(GameCommand command) => inner.PieceCommand(command);
        public void PieceCommands(IReadOnlyList<GameCommand> commands) => inner.PieceCommands(commands);
        public FormulaVerdict ApplyFormula(FormulaIntent intent) => inner.ApplyFormula(intent);
        public Task<FormulaVerdict> ApplyFormulaAsync(FormulaIntent intent) => inner.ApplyFormulaAsync(intent);
        public bool ApplyTrace(string? runId, string? pieceId, FormulaTrace trace, bool calculated) => inner.ApplyTrace(runId, pieceId, trace, calculated);
        public (int Applied, IReadOnlyList<string> Failed) ApplyMissingInputs(PendingRun run, IReadOnlyDictionary<string, string> values)
        {
            order.Add("apply-missing");
            return inner.ApplyMissingInputs(run, values);
        }
        public void EditLedger(string key, string propertyId, double after, string note) => inner.EditLedger(key, propertyId, after, note);
        public void Roll(DiceSpec spec, string purpose) => inner.Roll(spec, purpose);
        public void RecordRoll(RollDice roll) => inner.RecordRoll(roll);
        public void Tick(int index, bool ticked) => inner.Tick(index, ticked);
        public void Ack(int warningIndex) => inner.Ack(warningIndex);
        public string? NextPhase() { order.Add("next"); return inner.NextPhase(); }
        public string? NextPhase(bool repeat) { order.Add(repeat ? "next repeat" : "next"); return inner.NextPhase(repeat); }
        public void HideAlert(string alertId, string? name) => inner.HideAlert(alertId, name);
        public void Chat(string text) => inner.Chat(text);
        public void SetTurn(int turn, string? phase) => inner.SetTurn(turn, phase);
        public void SetNotes(string text) => inner.SetNotes(text);
        public void Undo() => inner.Undo();
        public void Redo() => inner.Redo();
        public void StepBack(CheckpointRow row) { order.Add("stepback " + row.Phase); inner.StepBack(row); }
    }
}
