using Quartermaster.Core;

namespace Quartermaster.Render;

/// <summary>
/// One interface for every user action that changes the game. Solo and hot-seat use <see cref="LocalActions"/> (exactly the direct calls
/// the UI made before); an online guest uses a remote port that sends <see cref="GameIntent"/>s to the host. Local calls are synchronous.
/// Members marked "host only" are refused by a remote port (spec 8a.5); members marked "local" need the full game state and are not
/// available to a guest (a remote port refuses them; guests use the intent-shaped member instead).
/// </summary>
public interface IActionPort
{
    /// <summary>True for an online guest: actions are sent to the host and the state changes when its snapshot arrives.</summary>
    bool IsRemote { get; }

    /// <summary>One move gesture (one undoable action); fires the phase's OnMove formulas.</summary>
    void Move(IReadOnlyList<MovePieces> moves);

    /// <summary>One piece command on its own (palette drop, property sheet); an AddPiece also seeds the new piece's ledgers.</summary>
    void PieceCommand(GameCommand command);

    /// <summary>Several commands from one menu choice as one undoable action; consecutive moves form one move gesture.</summary>
    void PieceCommands(IReadOnlyList<GameCommand> commands);

    /// <summary>Runs a formula from typed values (or calculated) and applies it when it checks out.</summary>
    FormulaVerdict ApplyFormula(FormulaIntent intent);

    /// <summary>As <see cref="ApplyFormula"/>; a remote port completes when the host's verdict arrives.</summary>
    Task<FormulaVerdict> ApplyFormulaAsync(FormulaIntent intent);

    /// <summary>
    /// A menu batch (B4, <see cref="FormulaBatchIntent"/>): every row run in order and applied as one action, or nothing; a preview only runs
    /// the chain. A remote port completes when the host's verdict arrives. The default (a port written before menu batches) refuses with
    /// <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    Task<FormulaBatchVerdict> ApplyFormulaBatchAsync(FormulaBatchIntent intent) =>
        Task.FromResult(FormulaBatchVerdict.Refused(IntentExecutor.NotUnderstoodText));

    /// <summary>Local: applies a formula run the dialog already made (see <see cref="PhaseController.ApplyFormula"/>).</summary>
    bool ApplyTrace(string? runId, string? pieceId, FormulaTrace trace, bool calculated);

    /// <summary>Local: finishes every open unit of a pending run with one set of answers (see <see cref="MissingInputs.ApplyAll(ModuleSession, PhaseController, PendingRun, IReadOnlyDictionary{string, string})"/>).</summary>
    (int Applied, IReadOnlyList<string> Failed) ApplyMissingInputs(PendingRun run, IReadOnlyDictionary<string, string> values);

    /// <summary>A manual ledger change with its note.</summary>
    void EditLedger(string key, string propertyId, double after, string note);

    /// <summary>
    /// B6: a manual change of one keyed value (<paramref name="valueKey"/>: a table row, a turn number or a hex name, normalised by the
    /// receiver) with its note. The default (a port written before keyed values) does nothing.
    /// </summary>
    void EditKeyed(string key, string propertyId, string valueKey, double after, string note) { }

    /// <summary>A dice-tool roll made with the session roller (on the host).</summary>
    void Roll(DiceSpec spec, string purpose);

    /// <summary>Local: records a roll whose results the player supplied (physical dice) or a special die.</summary>
    void RecordRoll(RollDice roll);

    void Tick(int index, bool ticked);
    void Ack(int warningIndex);

    /// <summary>Starts the game or advances one phase. Returns "Pass to {side} player" when the acting side changed, else null.</summary>
    string? NextPhase();

    /// <summary>
    /// As <see cref="NextPhase()"/>, with the player's answer to <see cref="PhaseView.RepeatAsk"/>: true plays another pass of the block
    /// that repeats until a player stops, false continues. The default (a port written before B5) ignores it and continues.
    /// </summary>
    string? NextPhase(bool repeat) => NextPhase();

    /// <summary>
    /// B20 review: as <see cref="NextPhase(bool)"/>; <paramref name="discardOpenAsks"/> true is the local player's confirmed override of a
    /// press held by another side's open ask rows (<see cref="PhaseController.DiscardAsksQuestion"/>). A guest's port ignores it (the host
    /// decides). The default ignores it.
    /// </summary>
    string? NextPhase(bool repeat, bool discardOpenAsks) => NextPhase(repeat);

    /// <summary>
    /// Acts on a schedule row (B5 #62: Place or Withdraw, one action). Returns null when done (a remote port: when sent; the host's refusal
    /// comes as a notice), else the refusal. The default (a port written before B5) refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    string? ActOnSchedule(string rowId) => IntentExecutor.NotUnderstoodText;

    /// <summary>
    /// B18 #109: Dismiss a due row (marks it done; no counter touched, no formula run). Null when done (a remote port: when sent), else the
    /// refusal. The default (a port written before B18) refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    string? DismissSchedule(string rowId) => IntentExecutor.NotUnderstoodText;

    /// <summary>B22 #108: asks a sealed question on a counter (<see cref="PhaseController.AskSealed"/>). Null when asked (a remote port: when
    /// sent), else the refusal. The default refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.</summary>
    string? AskSealed(string formulaId, string? pieceId) => IntentExecutor.NotUnderstoodText;

    /// <summary>
    /// B18 #109: Dismiss every overdue row of the player's due list in one action. Null when done (a remote port: when sent), else the
    /// refusal. The default (a port written before B18) refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    string? DismissOverdue() => IntentExecutor.NotUnderstoodText;

    /// <summary>
    /// B18 review I2: the host's catch-up: marks every schedule row before this position done, whoever's counters it names. Host and local
    /// games only (a remote port refuses with <see cref="IntentExecutor.HostOnlyText"/>). Null when done, else the refusal. The default (a
    /// port written before B18) refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    string? MarkEarlierScheduleDone() => IntentExecutor.NotUnderstoodText;

    /// <summary>
    /// B12 #114: answers the confirm before a game end: <paramref name="end"/> true ends the game with the pending result (the reveal), false
    /// cancels it (undoes the step that proposed it). Null when done (a remote port: when sent; the host's refusal comes as a notice), else
    /// the refusal. The default (a port written before B12) refuses with <see cref="IntentExecutor.NotUnderstoodText"/>.
    /// </summary>
    string? AnswerEnd(bool end) => IntentExecutor.NotUnderstoodText;

    /// <summary>Host only.</summary>
    void HideAlert(string alertId, string? name);

    void Chat(string text);

    /// <summary>Host only.</summary>
    void SetTurn(int turn, string? phase);

    /// <summary>Host only.</summary>
    void SetNotes(string text);

    /// <summary>Host only.</summary>
    void Undo();

    /// <summary>Host only.</summary>
    void Redo();

    /// <summary>Host only.</summary>
    void StepBack(CheckpointRow row);
}
