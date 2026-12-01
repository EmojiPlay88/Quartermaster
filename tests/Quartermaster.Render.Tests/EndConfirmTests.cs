using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B12 #114: with <see cref="RulesPack.ConfirmEnd"/> a met victory condition or the last turn proposes the end (nothing revealed) until a
/// player ends the game or cancels (undo). Hot-seat / solo through <see cref="LocalActions"/>, online through <see cref="IntentExecutor"/>,
/// the dialog through <see cref="PhaseRunDispatch"/>. Invented PhaseFixture pack (Red, Blue); temp roots only.
/// </summary>
public class EndConfirmTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-endconfirm-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public EndConfirmTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private sealed record T(ModuleSession S, PhaseController C, HistoryController H, LocalActions Port, string ModulePath);

    private T Make(bool confirm, int? lastTurn = null, params VictoryCondition[] victory)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var path = fx.Build();
        var s = ModuleSession.Open(path, Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto);
        s.NewRules("t");
        s.UpdateRules(_ =>
        {
            var p = PhaseFixture.Pack(s.Archive.Sha256);
            p = p with
            {
                Properties = p.Properties.Append(new PropertyDef { Id = "river", Name = "River", Scope = PropertyScope.Holders, Default = 0 }).ToList(),
                LastTurn = lastTurn,
                Victory = victory.Length == 0 ? null : victory.ToList(),
            };
            return GameEndEdit.WithConfirmEnd(p, confirm);
        });
        Func<GameCommand, GameState, GameCommand> prep = (c, st) => CommandLog.Prepare(c, st, s);
        var c = new PhaseController(s, prep);
        var h = new HistoryController(s, c, prep);
        return new T(s, c, h, new LocalActions(s, c, h, prep), path);
    }

    private static VictoryCondition V(string id, string condition, string side, params string[] phases) =>
        new() { Id = id, Condition = condition, SideId = side, PhaseIds = phases.Length == 0 ? null : phases.ToList() };

    private static void SetRiver(ModuleSession s, double v)
    {
        using (s.Game!.BeginAction("river"))
            s.Game.Execute(new LedgerDelta(LedgerKey.Holder(HolderDef.GlobalId), "river", 0, v, "manual", null, null, "test", null));
    }

    /// <summary>Start, set River to 1 (one action), then Next Phase into Supply, where the condition is checked on entry.</summary>
    private static PhasePosition ProposeOnEntry(T t)
    {
        t.C.Start();
        SetRiver(t.S, 1);
        var before = t.S.Game!.State.Position!;
        t.C.Advance();
        return before;
    }

    private static readonly VictoryCondition RedRiver = V("v-river", "River >= 1", "red", "ph-supply");

    [Fact]
    public void Victory_on_entry_proposes_and_reveals_nothing()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var st = t.S.Game!.State;
        Assert.Null(st.GameOver);
        Assert.Equal("Red wins", st.EndPending!.Text);
        Assert.Equal("v-river", st.EndPending.VictoryId);
        Assert.Equal("Game end pending: Red wins", st.Log[^1].Text);
        Assert.True(PlayerView.For(st, t.S.Rules, t.S.Model, new HashSet<string> { "blue" }).IsPlayerView);   // still masked
        var v = t.C.View();
        Assert.Null(v.GameOverText);
        Assert.Equal(new EndAsk("Red wins", "v-river", "River >= 1"), v.EndAsk);
        Assert.Equal("Game end pending: Red wins", v.Notice);
        Assert.Contains("Victory condition v-river (River >= 1) is met: Red wins.", v.EndAsk!.Message);
        Assert.Empty(st.Pending);   // the start entries did not run
    }

    [Fact]
    public void Next_phase_and_schedule_refused_while_pending()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var pos = t.S.Game!.State.Position;
        Assert.Null(t.C.Advance());
        Assert.Equal(pos, t.S.Game.State.Position);
        Assert.Equal(PhaseController.EndPendingText, t.C.View().Notice);
        Assert.Equal(PhaseController.EndPendingText, t.C.ActOnSchedule("any"));
    }

    [Fact]
    public void End_the_game_ends_and_reveals()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var boundaries = 0;
        t.C.PhaseBoundary += () => boundaries++;
        Assert.Null(t.Port.AnswerEnd(true));
        var st = t.S.Game!.State;
        Assert.Null(st.EndPending);
        Assert.Equal("Red wins", st.GameOver!.Text);
        Assert.Equal(new[] { "red" }, st.GameOver.Winners);
        Assert.Equal("End the game", t.S.Game.UndoLabel);
        Assert.Equal(1, boundaries);
        Assert.False(PlayerView.For(st, t.S.Rules, t.S.Model, new HashSet<string> { "blue" }).IsPlayerView);
        Assert.Null(t.C.View().EndAsk);
        Assert.Equal(PhaseController.NoEndPendingText, t.Port.AnswerEnd(true));
    }

    [Fact]
    public void Cancel_undoes_the_press_and_keeps_the_record()
    {
        var t = Make(true, null, RedRiver);
        var before = ProposeOnEntry(t);
        Assert.Null(t.Port.AnswerEnd(false));
        var st = t.S.Game!.State;
        Assert.Null(st.EndPending);
        Assert.Null(st.GameOver);
        Assert.Equal(before, st.Position);
        Assert.Equal(1, Ledger.Get(st, LedgerKey.Holder(HolderDef.GlobalId), "river"));   // the record stays; Undo takes it back
        Assert.Null(t.C.View().EndAsk);
        t.C.Advance();   // still met: proposed again
        Assert.NotNull(t.S.Game.State.EndPending);
    }

    [Fact]
    public void Cancel_refused_after_later_steps_and_keeps_them()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        t.Port.Chat("hm");   // a step after the proposal (the end answered Later)
        var actions = t.S.Game!.Actions.Count;
        Assert.Equal(PhaseController.EndCancelLaterStepsText, t.Port.AnswerEnd(false));
        Assert.NotNull(t.S.Game.State.EndPending);
        Assert.Equal(actions, t.S.Game.Actions.Count);
        Assert.Contains(t.S.Game.State.Log, l => l.Text.Contains("hm"));
        t.Port.Undo();   // the player undoes the later step, then cancels
        Assert.Null(t.Port.AnswerEnd(false));
        Assert.Null(t.S.Game.State.EndPending);
    }

    [Fact]
    public void Guest_next_phase_refused_while_pending()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var x = new IntentExecutor(t.S, t.C) { History = t.H };
        Assert.Equal(PhaseController.EndPendingText, x.Execute("p1", new HashSet<string> { "red" }, new NextPhaseIntent()).Message);
    }

    [Fact]
    public void Last_turn_proposes_with_confirm()
    {
        var t = Make(true, 1);
        t.C.Start();
        for (var i = 0; i < 20 && t.S.Game!.State.Position!.PhaseId != "ph-end"; i++) t.C.Advance();
        t.C.Advance();
        var st = t.S.Game!.State;
        Assert.Null(st.GameOver);
        Assert.Equal(GameEnd.LastTurnText, st.EndPending!.Text);
        Assert.Equal(new EndAsk(GameEnd.LastTurnText, null, null), t.C.View().EndAsk);
        Assert.StartsWith("The last turn has been played: ", t.C.View().EndAsk!.Message);
        Assert.Null(t.Port.AnswerEnd(false));
        Assert.Equal("ph-end", t.S.Game.State.Position!.PhaseId);
        Assert.Null(t.S.Game.State.EndPending);
    }

    [Fact]
    public void Without_confirm_the_game_ends_at_once()
    {
        var t = Make(false, null, RedRiver);
        ProposeOnEntry(t);
        Assert.Null(t.S.Game!.State.EndPending);
        Assert.Equal("Red wins", t.S.Game.State.GameOver!.Text);
        Assert.Null(t.C.View().EndAsk);
    }

    // ---- online ----

    [Fact]
    public void Guest_ends_the_game_through_the_host()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var x = new IntentExecutor(t.S, t.C) { History = t.H };
        var r = x.Execute("p2", new HashSet<string> { "blue" }, new EndAnswerIntent(true));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("Red wins", t.S.Game!.State.GameOver!.Text);
        Assert.Contains(t.S.Game.State.Log, l => l.Text == "Game over: Red wins" && l.Who == "p2");
    }

    [Fact]
    public void Guest_cancels_through_the_host_history()
    {
        var t = Make(true, null, RedRiver);
        var before = ProposeOnEntry(t);
        var x = new IntentExecutor(t.S, t.C) { History = t.H };
        Assert.True(x.Execute("p1", new HashSet<string> { "red" }, new EndAnswerIntent(false)).Ok);
        Assert.Null(t.S.Game!.State.EndPending);
        Assert.Equal(before, t.S.Game.State.Position);
        Assert.True(t.S.Game.CanRedo);   // an ordinary undo
    }

    [Fact]
    public void Spectator_and_missing_history_refused()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var x = new IntentExecutor(t.S, t.C);
        Assert.Equal(PhaseController.EndSpectatorText, x.Execute("p9", new HashSet<string>(), new EndAnswerIntent(true)).Message);
        Assert.Equal(PhaseController.EndCancelBlockedText, x.Execute("p1", new HashSet<string> { "red" }, new EndAnswerIntent(false)).Message);
        Assert.NotNull(t.S.Game!.State.EndPending);
    }

    [Fact]
    public void Guest_snapshot_is_masked_and_asks()
    {
        var t = Make(true, null, RedRiver);
        ProposeOnEntry(t);
        var blue = new HashSet<string> { "blue" };
        var guest = ModuleSession.Open(t.ModulePath, Path.Combine(_tmp, "gcache"), Path.Combine(_tmp, "groot"));
        _sessions.Add(guest);
        guest.EnterGuestMode();
        guest.LoadGuestRules(t.S.Rules!);
        guest.ApplySnapshot(PlayerView.For(t.S.Game!.State, t.S.Rules, t.S.Model, blue), blue);
        Assert.True(guest.Game!.State.IsPlayerView);
        var gc = new PhaseController(guest, (c, _) => c);
        Assert.Equal("v-river", gc.View().EndAsk!.VictoryId);
        Assert.Equal(IntentExecutor.HostOnlyText, gc.ConfirmEnd());   // a guest never decides by itself
        var json = System.Text.Json.JsonSerializer.Serialize<GameIntent>(new EndAnswerIntent(false), QuartermasterJson.Options);
        Assert.Contains("endAnswer", json);
        Assert.Equal(new EndAnswerIntent(false), System.Text.Json.JsonSerializer.Deserialize<GameIntent>(json, QuartermasterJson.Options));
    }

    // ---- the dialog ----

    private sealed class Ui(bool? answer) : IPhaseUi
    {
        public readonly List<EndAsk> Asked = new();
        public Task<bool> ConfirmOpenDecisions(IReadOnlyList<Decision> open) => Task.FromResult(true);
        public Task<CheckpointRow?> PickCheckpoint(IReadOnlyList<CheckpointRow> rows, bool confirmOnly) => Task.FromResult<CheckpointRow?>(null);
        public void OpenUnitDialog(string formulaId, string? pieceId, string runId, double? moved) { }
        public void OpenBatch(string runId) { }
        public Task<MissingInputResult> AskMissing(PendingRun run) => Task.FromResult(MissingInputResult.Cancel);
        public void CloseFormulaWindows() { }
        public void Centre(string pieceId) { }
        public void Status(string text) { }
        public void RevealPhasePanel() { }
        public Task<bool?> AskEnd(EndAsk ask) { Asked.Add(ask); return Task.FromResult(answer); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Dispatch_asks_after_the_press_that_proposed(bool? answer)
    {
        var t = Make(true, null, RedRiver);
        t.C.Start();
        SetRiver(t.S, 1);
        var ui = new Ui(answer);
        var d = new PhaseRunDispatch(t.S, t.C, t.H, () => t.Port, ui, null, () => DateTimeOffset.UnixEpoch);
        await d.NextPhase();
        Assert.Single(ui.Asked);
        var st = t.S.Game!.State;
        Assert.Equal(answer == true, st.GameOver != null);
        Assert.Equal(answer == null, st.EndPending != null);
        if (answer != null) return;
        await d.OfferEnd();   // already offered: not again
        Assert.Single(ui.Asked);
        await d.NextPhase();   // Next Phase asks again
        Assert.Equal(2, ui.Asked.Count);
    }
}
