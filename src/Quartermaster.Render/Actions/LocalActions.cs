using Quartermaster.Core;

namespace Quartermaster.Render;

/// <summary>
/// The action port of solo and hot-seat play (and of the online host's own actions): exactly the direct calls the UI made before the port
/// existed, with the same action scopes, <see cref="CommandLog"/> stamping, hot-seat side stamps and may-act checks.
/// </summary>
/// <param name="prepare">Stamps and words a command before it executes; defaults to <see cref="CommandLog.Prepare"/>.</param>
public sealed class LocalActions(ModuleSession s, PhaseController c, HistoryController h, Func<GameCommand, GameState, GameCommand>? prepare = null)
    : IActionPort
{
    private readonly Func<GameCommand, GameState, GameCommand> _prepare = prepare ?? ((cmd, st) => CommandLog.Prepare(cmd, st, s));

    public bool IsRemote => false;

    /// <summary>A viewer copy is read-only and a turn being replayed is not the player's yet: every action is blocked then.</summary>
    private bool Blocked => s.IsViewerCopy || s.IsReplaying;

    private string BlockedText => s.IsReplaying ? ModuleSession.ReplayingText : ModuleSession.ViewerCopyText;

    private void Exec(GameSession g, GameCommand cmd)
    {
        var prepared = _prepare(cmd, g.State);
        g.Execute(prepared);
        if (prepared is AddPiece add) s.SeedAfterAdd(add);   // inside the caller's action: a clone's copied values undo with it
    }

    public void Move(IReadOnlyList<MovePieces> moves)
    {
        if (Blocked || s.Game is not { } g || moves == null || moves.Count == 0) return;
        // One scope per gesture so a multi-group drop undoes as a single action; the controller fires the phase's OnMove formulas.
        using var scope = g.BeginAction();
        c.ExecuteMove(moves);
    }

    public void PieceCommand(GameCommand command)
    {
        if (Blocked || s.Game is not { } g || command == null) return;
        // An add and its seeds (a clone's copied values) are one undoable action; anything else keeps its own (a folding command none).
        using (command is AddPiece ? g.BeginAction() : null) Exec(g, command);
        if (command is RemovePiece) c.RecheckAskTurn();   // B20 review: a removed piece may close a side's last open row
    }

    public void PieceCommands(IReadOnlyList<GameCommand> commands)
    {
        if (Blocked || s.Game is not { } g || commands == null) return;
        var gesture = new List<MovePieces>();
        void FlushMoves()
        {
            if (gesture.Count == 0) return;
            var moves = gesture.ToList();
            gesture.Clear();
            c.ExecuteMove(moves);
        }
        using var scope = g.BeginAction();   // one undoable action per call; label comes from the first command
        foreach (var cmd in commands)
        {
            // Move commands (Send to, keyboard moves) are move gestures: consecutive ones go through the phase controller as one call.
            if (cmd is MovePieces m) { gesture.Add(m); continue; }
            FlushMoves();
            Exec(g, cmd);
        }
        FlushMoves();
        scope.Dispose();
        if (commands.Any(x => x is RemovePiece)) c.RecheckAskTurn();   // B20 review: a removed piece may close a side's last open row
    }

    public FormulaVerdict ApplyFormula(FormulaIntent intent) =>
        Blocked ? FormulaVerdict.Refused(BlockedText) : FormulaIntentRunner.Run(s, c, s.ViewSides, intent, guest: false);

    public Task<FormulaVerdict> ApplyFormulaAsync(FormulaIntent intent) => Task.FromResult(ApplyFormula(intent));

    /// <summary>A menu batch as a guest's would run, checked for the session's own view (no pins: the host's own grid pins in its models).</summary>
    public Task<FormulaBatchVerdict> ApplyFormulaBatchAsync(FormulaBatchIntent intent) =>
        Task.FromResult(Blocked ? FormulaBatchVerdict.Refused(BlockedText) : FormulaBatchRunner.Run(s, c, s.ViewSides, intent, guest: false));

    public bool ApplyTrace(string? runId, string? pieceId, FormulaTrace trace, bool calculated) =>
        !Blocked && c.ApplyFormula(runId, pieceId, trace, calculated);

    public (int Applied, IReadOnlyList<string> Failed) ApplyMissingInputs(PendingRun run, IReadOnlyDictionary<string, string> values) =>
        Blocked ? (0, new[] { BlockedText }) : MissingInputs.ApplyAll(s, c, run, values);

    public void EditLedger(string key, string propertyId, double after, string note)
    {
        if (Blocked || s.Game is not { } g || !s.CanEditLedger(key)) return;
        var prop = s.Rules?.Properties.FirstOrDefault(p => p != null && p.Id == propertyId);
        if (prop != null && Quartermaster.Rules.PropertyFacts.IsComputed(prop)) return;   // never stored (the Ledger refuses it with LedgerViewRules.ComputedRefusal)
        if (Quartermaster.Rules.KeyedFacts.IsKeyed(prop)) return;   // a keyed value is changed with EditKeyed (never in Ledgers)
        var before = prop != null ? Ledger.GetOrDefault(g.State, key, prop) : Ledger.Get(g.State, key, propertyId) ?? 0;
        Exec(g, new LedgerDelta(key, propertyId, before, after, "manual", null, null, (note ?? "").Trim(), null));
    }

    /// <summary>As <see cref="EditLedger"/> for one key of a keyed property: the key is normalised (a bad key, an unkeyed property or a place
    /// off the Global holder does nothing), the working names it (<c>{Prop}[{key}] {before} → {after}</c>) and an unchanged value records nothing.</summary>
    public void EditKeyed(string key, string propertyId, string valueKey, double after, string note)
    {
        if (Blocked || s.Game is not { } g || s.Rules is not { } pack || !double.IsFinite(after) || !s.CanEditLedger(key)) return;
        // a value the viewer may not see (a Private place, another side's keyed value) is not written blind, as the host refuses a guest's
        if (s.ViewSides is { } sides && (pack.Properties ?? new()).FirstOrDefault(p => p != null && p.Id == propertyId) is { } prop
            && KeyedValues.HiddenForEdit(g.State, pack, sides, key, prop)) return;
        if (LedgerViewRules.KeyedEdit(pack, s.Model, g.State, key, propertyId, valueKey, after, (note ?? "").Trim()) is { } delta) Exec(g, delta);
    }

    public void Roll(DiceSpec spec, string purpose)
    {
        if (Blocked || s.Game is not { } g || spec == null) return;
        var results = s.Roll(spec.Count, spec.Sides);
        if (results.Count != spec.Count || results.Any(v => v < 1 || v > spec.Sides)) return;
        Exec(g, new RollDice(purpose, spec.Count, spec.Sides, results, DiceExpr.Format(spec), null, spec.Modifier));
    }

    public void RecordRoll(RollDice roll)
    {
        if (Blocked || s.Game is not { } g || roll == null) return;
        Exec(g, roll);
    }

    public void Tick(int index, bool ticked)
    {
        if (!Blocked) c.Tick(index, ticked);
    }

    public void Ack(int warningIndex)
    {
        if (!Blocked) c.Acknowledge(warningIndex);
    }

    public string? NextPhase() => NextPhase(false);

    public string? NextPhase(bool repeat) => NextPhase(repeat, false);

    public string? NextPhase(bool repeat, bool discardOpenAsks)
    {
        if (Blocked || s.Game == null) return null;
        var v = c.View();
        // hot-seat: another side's phase (the UI says so before calling); other sides' open rows only with the confirmed override
        if (v.NoPhases || (v.PlayingText != null && !(discardOpenAsks && v.MayDiscardAsks))) return null;
        if (v.BeforeStart) { c.Start(); return null; }
        // The repeat choice holds only where the game's own state still asks it: a dialog awaited before this press may have seen another
        // position (a guest's intent on a host moved the game meanwhile).
        return c.Advance(repeat && s.Rules is { } pack && PhaseController.RepeatAskOf(pack, s.Game.State) != null, discardOpenAsks);
    }

    public string? ActOnSchedule(string rowId) => Blocked ? BlockedText : c.ActOnSchedule(rowId);

    public string? DismissSchedule(string rowId) => Blocked ? BlockedText : c.DismissSchedule(rowId);
    /// <summary>B22 #108.</summary>
    public string? AskSealed(string formulaId, string? pieceId) => Blocked ? BlockedText : c.AskSealed(formulaId, pieceId);

    public string? DismissOverdue() => Blocked ? BlockedText : c.DismissOverdue();

    public string? MarkEarlierScheduleDone() => Blocked ? BlockedText : c.MarkEarlierScheduleDone();

    /// <summary>B12 #114: End the game (<see cref="PhaseController.ConfirmEnd"/>) or Cancel (undo through the history until the end is gone).</summary>
    public string? AnswerEnd(bool end) => Blocked ? BlockedText : end ? c.ConfirmEnd() : c.CancelEnd(() => h.CanUndo, h.Undo);

    public void HideAlert(string alertId, string? name)
    {
        if (Blocked || s.Game is not { } g) return;
        Exec(g, new HideAlert(alertId, Name: string.IsNullOrWhiteSpace(name) ? null : name));
    }

    public void Chat(string text)
    {
        if (Blocked || s.Game is not { } g || ChatText.Clean(text) is not { } clean) return;
        // The player at the screen (their own sides, never an ally's: in an ally's phase the stamp is the ally's, the author is not).
        var name = s.ActorSideFor(s.PlayerSides) is { } side ? Players.Holding(g.State, s.Rules, side)?.Name : null;
        Exec(g, new AddLogLine(LogKind.Chat, ChatText.Line(name, clean)));
    }

    public void SetTurn(int turn, string? phase)
    {
        if (Blocked || s.Game is not { } g) return;
        Exec(g, new SetTurn(turn, phase));
    }

    public void SetNotes(string text)
    {
        if (Blocked || s.Game is not { } g) return;
        Exec(g, new SetNotes(text));
    }

    public void Undo()
    {
        if (!Blocked) h.Undo();
    }

    public void Redo()
    {
        if (!Blocked) h.Redo();
    }

    public void StepBack(CheckpointRow row)
    {
        if (!Blocked) h.StepBack(row);
    }
}
