using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Render;

/// <summary>Where a piece was before a move gesture (for measuring the distance moved).</summary>
public sealed record MoveRecord(string PieceId, string FromMap, PointD From);

public enum ChipState { Done, Current, Upcoming, Skipped, WillSkip }

public sealed record PhaseChip(string Id, string Name, ChipState State, string? Notes = null, string? Tip = null);

/// <summary>Everything the tracker strip and phase panel show. Built fresh by <see cref="PhaseController.View"/>.</summary>
public sealed record PhaseView(bool NoPhases, bool BeforeStart, int Turn, string? StageText, string? SideName,
    IReadOnlyList<PhaseChip> Chips, PhaseDef? Current, string? NextName, IReadOnlyList<Decision> Decisions,
    IReadOnlyList<WarningHit> Warnings, string? Notice, string? PlayingText = null)
{
    /// <summary>B5 #6: set when Next Phase pressed now ends a pass of a block that repeats until a player stops, so the player chooses to
    /// play another pass or continue (null: nothing to choose, another side's phase, the game is over, or end-of-phase entries still to run).</summary>
    public RepeatAsk? RepeatAsk { get; init; }

    /// <summary>B5 #7: the names of the sides that may also act in the current phase (its known reacting sides), in the phase's order.</summary>
    public IReadOnlyList<string> Reactors { get; init; } = Array.Empty<string>();

    /// <summary>B5 #73: <c>Game over: {text}</c> once the game has ended; null while it goes on.</summary>
    public string? GameOverText { get; init; }

    /// <summary>B12 #114: set while a game end waits for a player's confirm (<see cref="GameState.EndPending"/>); null otherwise.</summary>
    public EndAsk? EndAsk { get; init; }

    /// <summary>
    /// B20 review: <see cref="PlayingText"/> is shown only because another side has open ask rows in a phase without a side, and the viewer
    /// is not a guest (hot-seat, the online host, a turn-file player): Next Phase stays pressable and asks
    /// <see cref="PhaseController.DiscardAsksQuestion"/> before discarding them. False for another side's phase and for a guest.
    /// </summary>
    public bool MayDiscardAsks { get; init; }
}

/// <summary>B12 #114: the confirm before a game end: the result text it would record, the victory condition met (null: the last turn has
/// been played) and that condition's expression (null without one).</summary>
public sealed record EndAsk(string Text, string? VictoryId, string? Condition)
{
    /// <summary>The question: names the condition met and the result, and says the end reveals everything.</summary>
    public string Message => (VictoryId == null ? "The last turn has been played"
            : $"Victory condition {VictoryId}{(string.IsNullOrWhiteSpace(Condition) ? "" : $" ({Condition.Trim()})")} is met")
        + $": {Text}. End the game now? Every hidden value is then shown to every player. Cancel undoes the step that ended it.";
}

/// <summary>The Next Phase question at the end of a pass of a block that repeats until a player stops: the block's label (blank reads
/// "Stage") and the number of the pass just played.</summary>
public sealed record RepeatAsk(string Label, int Number);

/// <summary>
/// Drives the turn sequence: advancing, OnStart / OnMove formula triggers per difficulty mode, checklist ticks and warning
/// acknowledgements. Every game change is a command that goes through <c>prepare</c> (which stamps At/Who) and then
/// <see cref="GameSession.Execute"/>. Bad pack data gives log lines, never exceptions. The Phase boundary autosave is wired by the
/// caller to <see cref="PhaseBoundary"/> (see <see cref="Autosaver.SaveNow"/>).
/// </summary>
public sealed class PhaseController(ModuleSession s, Func<GameCommand, GameState, GameCommand> prepare)
{
    private sealed record Unit(string? PieceId, string Label, double? Moved);

    private string? _notice;
    private PhasePosition? _noticeAt;   // the position the notice belongs to; once the game is elsewhere (undo, step back) it is dropped
    private PhasePosition? _noticeEnded; // and its end-of-phase mark (undoing a press that stopped for end runs drops its notice)
    private bool _noticeOver;            // and whether the game was over (ending it, or undoing the end, keeps the position)

    private string? Notice
    {
        get
        {
            if (_notice != null && (s.Game?.State.Position != _noticeAt || s.Game?.State.EndedAt != _noticeEnded
                || (s.Game?.State.GameOver != null) != _noticeOver)) _notice = null;
            return _notice;
        }
    }

    private void SetNotice(string? text)
    {
        _notice = text;
        _noticeAt = s.Game?.State.Position;
        _noticeEnded = s.Game?.State.EndedAt;
        _noticeOver = s.Game?.State.GameOver != null;
    }

    /// <summary>Runs queued (or needing input) by a trigger; raised once per OnStart / OnMove batch that queued any.</summary>
    public event Action<IReadOnlyList<PendingRun>>? RunsQueued;

    /// <summary>Raised after the phase changed (start, advance), once its OnStart has run and the "Next Phase" action has closed.</summary>
    public event Action? PhaseBoundary;

    /// <summary>B7 #53: a sealed answer was stored and another side of its group has yet to answer (no phase boundary, nothing queued):
    /// the side that acts next has changed, so hot-seat re-checks its handover.</summary>
    public event Action? AskTurnChanged;

    /// <summary>Raised after the difficulty of the open game changed (windows that were checking in the old mode must close).</summary>
    public event Action? DifficultyChanged;

    private void Exec(GameCommand c)
    {
        if (s.Game is not { } g) return;
        if (_actorWho != null) c = CommandLog.Stamp(c, _actorWho);
        g.Execute(prepare(c, g.State));
    }

    // Online host: a guest's intent runs for the guest's sides (not the host's view) and its commands carry the guest as Who.
    private bool _actorSet;
    private IReadOnlySet<string>? _actorSides;
    private IReadOnlySet<string>? _actorOwn;
    private string? _actorWho;

    /// <summary>The sides the current action is run for: the guest's while <see cref="ActingFor"/> is open, else the session's view.</summary>
    private IReadOnlySet<string>? ActorSides => _actorSet ? _actorSides : s.ViewSides;

    /// <summary>The player's own sides (without allies) for the stamp's last fallback: the guest's while <see cref="ActingFor"/> is open, else
    /// <see cref="ModuleSession.PlayerSides"/>.</summary>
    private IReadOnlySet<string>? ActorOwn => _actorSet ? _actorOwn : s.PlayerSides;

    /// <summary>Optional thread-affinity check for <see cref="ActingFor"/> (debug assert); the online host sets it to "not InvokeRequired".</summary>
    public Func<bool>? IsOwnerThread { get; set; }

    /// <summary>
    /// Until disposed, actions run for a player holding <paramref name="sides"/>: formula stamps, OnMove trigger stamps and the
    /// "may act on this unit" check use them instead of the session's view; commands are stamped with <paramref name="who"/>.
    /// Used by the online host to execute a guest's intent. Not reentrant (a nested call throws <see cref="InvalidOperationException"/>).
    /// Like every game change it must run on the thread that owns the game (the host's UI thread); <see cref="IsOwnerThread"/> lets the
    /// host check that in debug builds.
    /// </summary>
    public IDisposable ActingFor(IReadOnlySet<string> sides, string? who) => ActingFor(sides, who, null);

    /// <summary>As <see cref="ActingFor(IReadOnlySet{string}, string?)"/> with the player's own sides (<paramref name="own"/>, without allies):
    /// a stamp that falls back to the first side in pack order takes it from them (null: from <paramref name="sides"/>).</summary>
    public IDisposable ActingFor(IReadOnlySet<string> sides, string? who, IReadOnlySet<string>? own)
    {
        System.Diagnostics.Debug.Assert(IsOwnerThread?.Invoke() ?? true, "PhaseController.ActingFor called off the game's owning thread.");
        if (_actorSet) throw new InvalidOperationException("ActingFor is already open.");
        _actorSet = true;
        _actorSides = sides;
        _actorOwn = own;
        _actorWho = who;
        return new ActorScope(this);
    }

    private sealed class ActorScope(PhaseController owner) : IDisposable
    {
        public void Dispose()
        {
            owner._actorSet = false;
            owner._actorSides = null;
            owner._actorOwn = null;
            owner._actorWho = null;
        }
    }

    /// <param name="error">Marks a failure line (LogEntry.Error): a failed or refused run, a missing formula, a bad filter.</param>
    private void Calc(string text, string? pieceId = null, string? formulaId = null, bool error = false) =>
        Exec(new AddLogLine(LogKind.Calc, text, pieceId, SideId: Stamp(), FormulaId: formulaId, Error: error));

    // Hot-seat stamps. Player-driven applies are run for the player at the table (ModuleSession.ActorSide). Automatic triggers
    // (OnStart, OnMove) are run for the phase: its acting side when it has one, held or not; else the player at the table.
    private bool _inTrigger;
    private string? _triggerSide;

    private string? _askStamp;   // while an ask run is applied: the asked side (spec #72)

    private string? Stamp() => _inTrigger ? _triggerSide : _askStamp ?? s.ActorSideFor(ActorSides, ActorOwn);

    private string? TriggerSide(PhaseDef phase, IReadOnlySet<string>? sides, IReadOnlySet<string>? own) =>
        sides == null || s.Rules is not { } pack ? null : Sequencer.ActingSide(pack, phase)?.Id ?? s.ActorSideFor(sides, own);

    /// <summary>Runs an automatic trigger with the phase's stamp (nested calls keep the outer one). <paramref name="hostView"/>: the stamp is
    /// worked out from the session's view, as Next Phase works it out, even while a guest's intent is run (entries continued after an answer).</summary>
    private T AsTrigger<T>(PhaseDef phase, Func<T> run, bool hostView = false)
    {
        if (_inTrigger) return run();
        _triggerSide = TriggerSide(phase, hostView ? s.ViewSides : ActorSides, hostView ? s.PlayerSides : ActorOwn);
        _inTrigger = true;
        try { return run(); }
        finally { _inTrigger = false; _triggerSide = null; }
    }

    private bool HasPhases => s.Game != null && s.Rules is { Phases.Count: > 0 };

    /// <summary>The stored position resolved against the current pack (never null with phases once started).</summary>
    private PhasePosition? Resolved(out string? notice)
    {
        notice = null;
        if (s.Game?.State.Position is not { } stored || s.Rules is not { } pack) return null;
        var (pos, n) = Sequencer.Resolve(pack, stored);
        notice = n;
        return pos;
    }

    private PhaseDef? CurrentPhase()
    {
        if (s.Rules is not { } pack || Resolved(out _) is not { } pos) return null;
        return pack.Phases.FirstOrDefault(p => p.Id == pos.PhaseId);
    }

    // ---- view ----

    // View() also runs on guests: the will-skip chips evaluate phase conditions against the guest's own (viewer-filtered) state. That is safe because
    // conditions read only globals, which PlayerView never hides (except Lockdown, where previews show the defaults). Advancing is still the host's job.
    public PhaseView View()
    {
        var none = Array.Empty<Decision>();
        if (!HasPhases)
            return new PhaseView(true, false, s.Game?.State.Turn.Turn ?? 1, null, null, Array.Empty<PhaseChip>(), null, null, none, Array.Empty<WarningHit>(), Notice);
        var pack = s.Rules!;
        var st = s.Game!.State;
        if (Resolved(out _) is not { } pos)
        {
            var first = PhaseConditions.First(pack, st, s.Model);
            var willSkip0 = WillSkip(pack, st, s.Model, first, 1);
            var chips0 = pack.Phases.Select(p => Chip(p, willSkip0.Contains(p.Id) ? ChipState.WillSkip : ChipState.Upcoming)).ToList();
            var firstName = first == null ? pack.Phases[0].Name : pack.Phases.ElementAtOrDefault(first.To.PhaseIndex)?.Name;
            return new PhaseView(false, true, 1, null, null, chips0, null, firstName, none, Array.Empty<WarningHit>(), Notice);
        }
        var cur = pack.Phases[pos.PhaseIndex];
        var over = st.GameOver is { } go ? "Game over: " + go.Text : null;
        var reactors = ReactorNames(pack, cur);
        var endAsk = st.GameOver == null && st.EndPending is { } pend ? EndAskOf(pack, pend) : null;
        PhaseView Finish(PhaseView v) => v with
        {
            Reactors = reactors, GameOverText = over, EndAsk = endAsk,
            Notice = v.Notice ?? (endAsk == null ? null : EndPendingNotice(endAsk.Text)),
        };
        var next = PhaseConditions.Next(pack, st, pos, s.Model);
        var skippedBefore = SkippedBefore(pack, st, pos);
        var willSkip = WillSkip(pack, st, s.Model, next, pos.Turn);
        var chips = pack.Phases.Select((p, i) => Chip(p,
            i < pos.PhaseIndex ? (skippedBefore.Contains(p.Id) ? ChipState.Skipped : ChipState.Done)
            : i == pos.PhaseIndex ? ChipState.Current
            : willSkip.Contains(p.Id) ? ChipState.WillSkip : ChipState.Upcoming)).ToList();
        var side = Sequencer.ActingSide(pack, cur);
        var nextName = next == null ? null : pack.Phases.ElementAtOrDefault(next.To.PhaseIndex)?.Name;
        // Hot-seat: another side's phase shows who is playing and none of their decisions. A viewer holding a reacting side (hot-seat or
        // online guest) is told it may react; it still cannot tick, acknowledge or press Next Phase.
        var viewer = s.IsGuest ? s.GuestSides : s.ViewSides;
        if (side != null && viewer is { } reacting && !reacting.Contains(side.Id) && Sequencer.MayAct(pack, cur, reacting))
            return Finish(new PhaseView(false, false, pos.Turn, Sequencer.StageText(pack, pos), side.Name, chips, cur, nextName, none,
                Array.Empty<WarningHit>(), Notice, $"{SideName(side)} is playing {cur.Name}; you may react"));
        if (s.ViewSides is { } held && side != null && !held.Contains(side.Id))
            return Finish(new PhaseView(false, false, pos.Turn, Sequencer.StageText(pack, pos), side.Name, chips, cur, nextName, none,
                Array.Empty<WarningHit>(), Notice, $"{SideName(side)} is playing {cur.Name}"));
        // Hot-seat or online: a phase without a side whose ask run another player answers shows who is answering, as a side's phase does.
        // Not shown to a viewer with an open ask run of its own: its own answer comes first (B7), and the text would name another side.
        if (s.ViewSides is { } holds && side == null && !HasOpenAsk(st, holds)
            && OpenAskFor(st, holds)?.AskSideId is { } ask
            && Players.Holding(st, pack, ask) != null && pack.ById<SideDef>(ask) is { } asked)
            return Finish(new PhaseView(false, false, pos.Turn, Sequencer.StageText(pack, pos), null, chips, cur, nextName, none,
                Array.Empty<WarningHit>(), Notice, $"{SideName(asked)} is playing {cur.Name}") { MayDiscardAsks = !s.IsGuest });
        var seen = s.View ?? st;   // decisions and warnings over what this player may see (a player view: only its own sides' items)
        // A guest of another side gets no PlayingText (the host refuses its press), but it is not asked the question either.
        var mayPress = !s.IsGuest || side == null || s.GuestSides?.Contains(side.Id) == true;
        var repeatAsk = over == null && mayPress ? AskAt(pack, st, cur, pos) : null;
        // The host's notice never reaches a guest: a guest whose press ran the end-of-phase entries and stopped for the question reads
        // the same stop from the state it was sent (the entries ran at this position, and the question is now due).
        var notice = Notice;
        if (notice == null && s.IsGuest && repeatAsk != null && cur.OnEnd is { Count: > 0 } && st.EndedAt == pos)
            notice = RepeatStopText(repeatAsk.Label);
        return Finish(new PhaseView(false, false, pos.Turn, Sequencer.StageText(pack, pos), side?.Name, chips, cur, nextName,
            Decisions.Compute(pack, seen, s.Model), Decisions.Warnings(pack, seen, cur, s.Model), notice)
        {
            RepeatAsk = repeatAsk,
        });
    }

    private static string SideName(SideDef side) => string.IsNullOrWhiteSpace(side.Name) ? side.Id : side.Name;

    /// <summary>The names of the phase's known reacting sides, in the phase's order (unknown ids and the acting side are left out).</summary>
    private static IReadOnlyList<string> ReactorNames(RulesPack pack, PhaseDef phase)
    {
        if (phase.Reactors is not { Count: > 0 } ids) return Array.Empty<string>();
        var res = new List<string>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
            if (id != phase.SideId && pack.Sides.FirstOrDefault(x => x != null && x.Id == id) is { } sd) res.Add(SideName(sd));
        return res;
    }

    /// <summary>
    /// The repeat question at <paramref name="pos"/> (B5 #6): a block that repeats until a player stops ends a pass here, and the press
    /// would advance (no end-of-phase entries, or they already ran this pass). A press that still runs end entries asks nothing.
    /// </summary>
    private static RepeatAsk? AskAt(RulesPack pack, GameState st, PhaseDef phase, PhasePosition pos)
    {
        if (Sequencer.RepeatChoice(pack, pos) is not { } block) return null;
        if (phase.OnEnd is { Count: > 0 } && st.EndedAt != pos) return null;
        var inner = ReferenceEquals(Sequencer.InnerBlock(pack, pos.PhaseIndex), block);
        return new RepeatAsk(BlockLabel(block), inner ? Math.Max(pos.Inner, 1) : pos.Repeat);
    }

    private static string BlockLabel(PhaseBlock block) => string.IsNullOrWhiteSpace(block.Label) ? "Stage" : block.Label;

    /// <summary>
    /// The repeat question the game's own state asks at its position, whoever views it (null: nothing to choose, before the start, the
    /// game is over, or end-of-phase entries still to run). The host checks a guest's repeat choice against it.
    /// </summary>
    internal static RepeatAsk? RepeatAskOf(RulesPack pack, GameState st)
    {
        if (st.GameOver != null || st.Position is not { } stored || pack.Phases is not { Count: > 0 }) return null;
        var (pos, _) = Sequencer.Resolve(pack, stored);
        return pos == null ? null : AskAt(pack, st, pack.Phases[pos.PhaseIndex], pos);
    }

    /// <summary>
    /// The one test of an open ask run (spec #72, B7): a pending run asking a side, with a unit still open and no sealed answer yet (an answered
    /// sealed run waits for the other sides; it is not answered again). <paramref name="held"/> null: any side; else the asked side must be in
    /// it (<paramref name="inHeld"/> true) or not in it (false).
    /// </summary>
    /// <remarks>B20 review: a unit whose piece is gone (deleted or removed meanwhile) is no open row: nobody can answer it.</remarks>
    private static bool IsOpenAsk(GameState st, PendingRun? r, IReadOnlySet<string>? held = null, bool inHeld = true) =>
        r != null && !string.IsNullOrEmpty(r.AskSideId) && r.SealedAnswer == null
        && (held == null || held.Contains(r.AskSideId) == inHeld)
        && (r.Units ?? Array.Empty<PendingUnit>()).Any(u => u is { Applied: false } && (u.PieceId == null || st.Pieces.ContainsKey(u.PieceId)));

    /// <summary>The side asked by the first open ask run (<see cref="IsOpenAsk"/>), else null.</summary>
    public static string? OpenAskSide(GameState st) => OpenAskSides(st).FirstOrDefault();

    /// <summary>The sides asked by open ask runs (<see cref="IsOpenAsk"/>), each once, in queue order.</summary>
    public static IReadOnlyList<string> OpenAskSides(GameState st) =>
        (st.Pending ?? new()).Where(r => IsOpenAsk(st, r)).Select(r => r.AskSideId!).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The first open ask run (<see cref="IsOpenAsk"/>) of a side not in <paramref name="sides"/> (B7): what another side is
    /// answering while the holder of <paramref name="sides"/> waits; null when there is none.</summary>
    public static PendingRun? OpenAskFor(GameState st, IReadOnlySet<string> sides) =>
        (st.Pending ?? new()).FirstOrDefault(r => IsOpenAsk(st, r, sides, inHeld: false));

    private static bool HasOpenAsk(GameState st, IReadOnlySet<string> sides) => (st.Pending ?? new()).Any(r => IsOpenAsk(st, r, sides));

    /// <summary>
    /// B20 review: the refusal of a Next Phase press while a side the presser does not hold has open ask rows ("{Side} is playing {phase};
    /// wait for your phase."), else null. Only where seats are kept apart (hot-seat, an online host, a turn-file game: the press's sides are
    /// known); a solo player plays every side. The host may still go on with <see cref="Advance(bool, bool)"/> and discardOpenAsks.
    /// </summary>
    public string? OtherSideAsking() =>
        s.Game?.State is { } st && s.Rules is { } pack && ActorSides is { } held ? WaitText(pack, st, held) : null;

    /// <summary>The text of a press refused while another side answers (also the host's refusal of a guest's press), else null.</summary>
    public static string? WaitText(RulesPack pack, GameState st, IReadOnlySet<string> sides) =>
        OpenAskFor(st, sides) is { } open && Sequencer.Current(pack, st) is { } cur && pack.ById<SideDef>(open.AskSideId!) is { } asked
            ? $"{SideName(asked)} is playing {cur.Name}; wait for your phase."
            : null;

    /// <summary>B20 review: the host's confirm before a press that discards another side's open ask rows.</summary>
    public static string DiscardAsksQuestion(string sideName) => $"{sideName} has not answered yet. Discard their open rows and go on?";

    /// <summary>B20 review: the public log line of that override.</summary>
    public static string DiscardedAsksText(string sideName) => $"Next Phase pressed before {sideName} answered: their open rows were discarded";

    /// <summary>The name of the side whose open ask holds a press by the holder of the current sides (for <see cref="DiscardAsksQuestion"/>).</summary>
    public string? WaitingSideName() =>
        s.Game?.State is { } st && s.Rules is { } pack && ActorSides is { } held && OpenAskFor(st, held) is { } open
            ? (pack.ById<SideDef>(open.AskSideId!) is { } d ? SideName(d) : open.AskSideId)
            : null;

    /// <summary>
    /// B20 review: the hand-over check after rows closed outside an answer (a piece of an open row was removed or deleted): raises
    /// <see cref="AskTurnChanged"/> when an ask is still open, so hot-seat hands the screen to its side if the player at it is done.
    /// </summary>
    public void RecheckAskTurn()
    {
        if (s.Game?.State is { } st && OpenAskSide(st) != null) AskTurnChanged?.Invoke();
    }

    // ---- sealed answers (B7 #53) ----

    /// <summary>The phase notice after a sealed answer that does not complete its group.</summary>
    public const string SealedNoticeText = "Answer sealed; it is applied when every side has answered.";

    /// <summary>The refusal of a second answer to a sealed run.</summary>
    public const string SealedAlreadyInText = "Your sealed answer is already in.";

    /// <summary>The refusal, known before anything is run, of an answer to the pending run <paramref name="runId"/>: a sealed run already
    /// answered (<see cref="SealedAlreadyInText"/>). Null otherwise (also for no run). The host dialog and a guest's intent check it.</summary>
    public static string? AnswerRefusal(GameState st, string? runId) =>
        runId != null && (st.Pending ?? new()).FirstOrDefault(r => r != null && r.Id == runId) is { Seal: not null, SealedAnswer: not null }
            ? SealedAlreadyInText : null;

    private const string SkippedTip = "Skipped this pass (condition false)";
    private const int MaxWalk = 10_000;   // a bound for the preview walks; a turn of a real pack is far shorter

    private static PhaseChip Chip(PhaseDef p, ChipState state) => new(p.Id, p.Name, state, p.Notes,
        state == ChipState.Skipped ? SkippedTip : state == ChipState.WillSkip ? $"Will be skipped unless {p.Condition} changes" : null);

    /// <summary>
    /// Ids of the phases before <paramref name="pos"/> whose most recent pass this turn was skipped: a phase that both ran and was skipped
    /// this turn (block repeats) shows its latest pass. The latest pass of each phase is found by walking the plain sequence from the turn's
    /// start to <paramref name="pos"/>; at a block that repeats until a player stops the walk plays another pass while its pass number is
    /// below the target's in that same block, else continues. If that walk never gets there, any skip this turn counts.
    /// </summary>
    /// <remarks>A skip records the outer pass only (<see cref="SkippedPhase.Repeat"/>), so inside an inner block the latest outer pass decides.</remarks>
    private static HashSet<string> SkippedBefore(RulesPack pack, GameState st, PhasePosition pos)
    {
        var res = new HashSet<string>();
        var skips = st.SkippedPhases?.Where(k => k != null && k.Turn == pos.Turn).ToList();
        if (skips is not { Count: > 0 }) return res;
        var lastRepeat = new Dictionary<string, int>();
        var at = Sequencer.First(pack)! with { Turn = pos.Turn };
        var open = pack.Blocks.Any(b => b is { Count: 0 });   // only a block that repeats until a player stops has a choice to walk
        var reached = false;
        for (var guard = 0; guard < MaxWalk && at.Turn == pos.Turn; guard++)
        {
            if (at.PhaseId == pos.PhaseId && at.Repeat == pos.Repeat && at.Inner == pos.Inner) { reached = true; break; }
            lastRepeat[at.PhaseId] = at.Repeat;
            if (Sequencer.Next(pack, at, open && RepeatTowards(pack, at, pos)) is not { } n) break;
            at = n;
        }
        foreach (var k in skips)
            if (!reached || (lastRepeat.TryGetValue(k.PhaseId, out var r) && r == k.Repeat)) res.Add(k.PhaseId);
        return res;
    }

    /// <summary>The walk's choice at <paramref name="at"/> on its way to <paramref name="target"/>: another pass of the block that repeats
    /// until a player stops ending here while the target lies in a later pass of that same block.</summary>
    private static bool RepeatTowards(RulesPack pack, PhasePosition at, PhasePosition target)
    {
        if (Sequencer.RepeatChoice(pack, at) is not { } block) return false;
        if (ReferenceEquals(Sequencer.InnerBlock(pack, at.PhaseIndex), block))
            return at.Repeat == target.Repeat && ReferenceEquals(Sequencer.InnerBlock(pack, target.PhaseIndex), block) && at.Inner < target.Inner;
        return ReferenceEquals(Sequencer.OuterBlock(pack, target.PhaseIndex), block) && at.Repeat < target.Repeat;
    }

    /// <summary>
    /// Ids of the phases a walk from <paramref name="step"/> to the end of turn <paramref name="turn"/> skips and never reaches. A preview
    /// only: it evaluates conditions against the current state and applies nothing. Empty when the walk hits the loop guard.
    /// </summary>
    private static HashSet<string> WillSkip(RulesPack pack, GameState st, ModuleModel? model, PhaseStep? step, int turn)
    {
        var skipped = new HashSet<string>();
        var reached = new HashSet<string>();
        for (var guard = 0; step != null && guard < MaxWalk; guard++)
        {
            if (step.Notice == PhaseConditions.GuardNotice) return new HashSet<string>();
            foreach (var k in step.Skipped)
                if (k.Turn == turn) skipped.Add(k.PhaseId);
            if (step.To.Turn != turn) break;
            reached.Add(step.To.PhaseId);
            var n = PhaseConditions.Next(pack, st, step.To, model);
            if (n == null || n.To == step.To) break;
            step = n;
        }
        skipped.ExceptWith(reached);
        return skipped;
    }

    /// <summary>The strip notice: the non-empty parts joined with ". ".</summary>
    private static string? Join(params string?[] parts)
    {
        var text = string.Join(". ", parts.Where(x => !string.IsNullOrEmpty(x)));
        return text.Length == 0 ? null : text;
    }

    private static string? SkippedText(PhaseStep step) =>
        step.Skipped.Count == 0 ? null : "Skipped: " + string.Join(", ", step.Skipped.Select(k => k.Name));

    // ---- advancing ----

    public void Start()
    {
        if (!HasPhases || s.Game!.State.Position != null) return;
        var pack = s.Rules!;
        var step = PhaseConditions.First(pack, s.Game.State, s.Model);
        if (step == null) return;
        var to = pack.Phases[step.To.PhaseIndex];
        var startNotice = Join(SkippedText(step), step.Notice);
        List<PendingRun> queued;
        // One action; the boundary (and the autosave it triggers) comes after the action closed, so the save holds it and its checkpoint.
        using (s.Game.BeginAction("Next Phase"))
        {
            Exec(new AdvancePhase(null, step.To, "", to.Name, Skipped: step.Skipped.Count == 0 ? null : step.Skipped, Notice: step.Notice));
            queued = EnterPhase(to);   // only the destination's OnStart runs; skipped phases trigger nothing
            SetNotice(startNotice);    // after the entry, which may end the game (victory on entry)
        }
        RaiseQueued(queued);
        PhaseBoundary?.Invoke();
    }

    /// <summary>The strip notice when a press ran end-of-phase entries that queued runs, so the game stays in the phase.</summary>
    public const string EndStopNotice = "Finish the end-of-phase runs, then press Next Phase again";

    /// <summary>The strip notice when a press ran the end-of-phase entries at the end of a pass the player may repeat (they applied at
    /// once): the game stays so the next press asks the question. <paramref name="label"/> is the block's label (blank reads "Stage").</summary>
    public static string RepeatStopText(string label) =>
        $"End-of-phase runs done; press Next Phase again to play another {label} or continue";

    /// <summary>The notice (and refusal) once the game has ended: Next Phase does nothing.</summary>
    public const string GameOverText = "The game is over.";

    /// <summary>Presses Next Phase, choosing Continue at a block that repeats until a player stops.</summary>
    /// <returns>"Pass to {side} player" when the acting side changed, else null (also when the press stopped for end-of-phase runs).</returns>
    public string? Advance() => Advance(false);

    /// <summary>
    /// Presses Next Phase. <paramref name="repeat"/> is the player's answer to <see cref="PhaseView.RepeatAsk"/>: true plays another pass
    /// of the block, false continues; ignored where there is nothing to choose. With a last turn (or stage) reached, the press ends the game
    /// instead of advancing (the victory conditions decide the result); after the end it does nothing but set <see cref="GameOverText"/>.
    /// At the last phase of a block that repeats until a player stops, a press with <paramref name="repeat"/> false that runs the phase's
    /// end-of-phase entries stays in the phase (notice <see cref="RepeatStopText"/>) so the question can be asked: there
    /// <c>Advance()</c> (Continue) needs two presses to leave the block.
    /// </summary>
    /// <returns>"Pass to {side} player" when the acting side changed, else null (also when the press stopped or ended the game).</returns>
    public string? Advance(bool repeat) => Advance(repeat, false);

    /// <summary>
    /// As <see cref="Advance(bool)"/>. B20 review: a press is refused while a side the presser does not hold has open ask rows
    /// (<see cref="OtherSideAsking"/>; the notice says who). <paramref name="discardOpenAsks"/> true is the host's explicit override after
    /// <see cref="DiscardAsksQuestion"/>: the press goes on, the rows are discarded as any open run is, and the log says so.
    /// </summary>
    public string? Advance(bool repeat, bool discardOpenAsks)
    {
        if (!HasPhases) return null;
        if (s.Game!.State.GameOver != null) { SetNotice(GameOverText); return null; }
        if (s.Game.State.EndPending != null) { SetNotice(EndPendingText); return null; }
        if (s.Game.State.Position == null) { Start(); return null; }
        var wait = OtherSideAsking();
        if (wait != null && !discardOpenAsks) { SetNotice(wait); return null; }
        var waiting = wait == null ? null : WaitingSideName();
        var pack = s.Rules!;
        string? pass = null;
        List<PendingRun> queued;
        var stopped = false;
        using (s.Game.BeginAction("Next Phase"))
        {
            if (waiting != null) PublicLine(DiscardedAsksText(waiting));
            var relocated = Reconcile();
            if (Resolved(out _) is not { } cur) return null;
            var from = pack.Phases[cur.PhaseIndex];
            // End-of-phase entries run once per pass, in this press's action. All applied: the same press advances (one undo step).
            // Any run queued for the player: the press stops in the phase; the next press finds EndedAt set and advances without
            // re-running them. Skipped phases are never left, so they run none.
            var ranEnd = from.OnEnd is { Count: > 0 } && s.Game.State.EndedAt != cur;
            queued = ranEnd ? OnLeave(from, cur) : new();
            if (queued.Count > 0)
            {
                SetNotice(Join(relocated, EndStopNotice));
                stopped = true;
            }
            else if (ranEnd && !repeat && Sequencer.RepeatChoice(pack, cur) is { } block)
            {
                // The end entries just ran at the end of a pass the player may repeat, before the question could be asked (it is asked
                // only once they ran): stay, so the next press asks. A press already choosing to repeat goes on.
                SetNotice(Join(relocated, RepeatStopText(BlockLabel(block))));
                stopped = true;
            }
            else
            {
                // Conditions are evaluated here, against the state before the step (after any end entries); the command records the
                // outcome (replay never re-evaluates).
                var step = PhaseConditions.Next(pack, s.Game.State, cur, s.Model, repeat);
                if (step == null) return null;
                SetNotice(relocated);
                LogNotRun(from, cur);
                LogDiscarded(from);
                LogChainsNotRun();
                if (Decides && GameEnd.Reached(pack, cur, step.To))
                {
                    // The last turn (or stage) has been played: the game ends in this press's action, every victory condition checked
                    // (first met wins); the position stays.
                    EndGameBy(pack, GameEnd.Check(pack, s.Game.State, cur, null, s.Model, WarnVictory));
                    SetNotice(relocated);
                }
                else
                {
                    var to = pack.Phases[step.To.PhaseIndex];
                    Exec(new AdvancePhase(cur, step.To, from.Name, to.Name, Skipped: step.Skipped.Count == 0 ? null : step.Skipped, Notice: step.Notice));
                    // The prompt compares the destination with the phase left; skipped phases in between never act.
                    var toSide = Sequencer.ActingSide(pack, to);
                    pass = toSide != null && toSide.Id != Sequencer.ActingSide(pack, from)?.Id ? $"Pass to {toSide.Name} player" : null;
                    queued = EnterPhase(to);
                    if (s.Game.State.GameOver != null || s.Game.State.EndPending != null) pass = null;   // won on entry (or the end waits): nobody plays the phase
                    SetNotice(Join(relocated, SkippedText(step), step.Notice, pass));
                }
            }
        }
        RaiseQueued(queued);
        if (stopped) return null;   // still in the phase: no boundary
        PhaseBoundary?.Invoke();
        return pass;
    }

    private void RaiseQueued(List<PendingRun> queued)
    {
        if (queued.Count > 0) RunsQueued?.Invoke(queued);
    }

    /// <summary>After a load or a rules change: moves a game whose phase vanished to the phase now at that place (logged). Returns the strip notice.</summary>
    /// <remarks>Nothing happens while a received turn replays: the sender's game stays exactly as sent (it may use a phase this pack lacks).</remarks>
    public string? Reconcile()
    {
        if (s.IsReplaying || !HasPhases || s.Game!.State.Position is not { } stored) return null;
        var pack = s.Rules!;
        var (pos, notice) = Sequencer.Resolve(pack, stored);
        if (pos == null || notice == null) return null;     // unchanged, or only index / repeat clamped (no state to relocate)
        Exec(new AdvancePhase(stored, pos, stored.PhaseId, pack.Phases[pos.PhaseIndex].Name, notice));
        SetNotice(notice);
        return notice;
    }

    // ---- difficulty, checklist, warnings ----

    public void SetDifficulty(Difficulty d)
    {
        if (s.Game == null || s.Game.State.Difficulty == d) return;
        Exec(new SetDifficulty(d));
        DifficultyChanged?.Invoke();
    }

    public void Tick(int index, bool ticked)
    {
        var items = CurrentPhase()?.Checklist;
        if (items == null || index < 0 || index >= items.Count || items[index] is not { } item) return;
        // The rendered text is logged, as the player read it: a link to an item of another side's phase stays as written, so the line never
        // carries text its reader may not see. An item with an id is ticked by id, so reordering items keeps the tick. The line belongs to
        // the phase's side (PlayerView drops it for another side).
        var phase = CurrentPhase()!;
        var text = s.Rules is { } pack
            ? ChecklistText.Render(pack, item.Text ?? "", ph => string.IsNullOrWhiteSpace(ph.SideId) || ph.SideId == phase.SideId)
            : item.Text ?? "";
        Exec(new TickChecklist(index, ticked, text, ItemId: item.Id) { SideId = PhaseSideStamp(phase) });
    }

    /// <summary>The side a checklist or warning line is stamped with: the phase's side; null in a phase with no side. A side that is not in
    /// the pack still stamps the line (fail closed: no player view shows it; the validator reports the phase).</summary>
    private static string? PhaseSideStamp(PhaseDef phase) =>
        string.IsNullOrWhiteSpace(phase.SideId) ? null : phase.SideId;

    public void Acknowledge(int warningIndex)
    {
        var ws = CurrentPhase()?.Warnings;
        if (ws == null || warningIndex < 0 || warningIndex >= ws.Count || ws[warningIndex] == null) return;
        Exec(new AcknowledgeWarning(warningIndex, (ws[warningIndex].Message ?? "").Replace("{unit}", "").Trim()) { SideId = PhaseSideStamp(CurrentPhase()!) });
    }

    // ---- schedule (B5 #62) ----

    /// <summary>The one refusal for a schedule row that is unknown, not reached, done, or has no counter the actor may act on.</summary>
    public const string ScheduleRefusedText = "That schedule row can't be done now.";

    /// <summary>The refusal for a schedule row acted on during a phase the actor may not act in.</summary>
    public const string ScheduleOtherPhaseText = "That can't be done during another side's phase.";

    /// <summary>
    /// Acts on a schedule row as one action labelled with the row's label (B5 #62). Place (Arrive, Return): marks the row done, then runs
    /// its formula for each of its counters as a start entry for units runs (every difficulty as there), stamped for the actor; the counters
    /// stay on the zone map. Withdraw (Leave): moves the counters to the zone map's first board centre in one move (no OnMove triggers) or
    /// deletes them without a zone map, marks the row done, then runs the formula on the moved counters. The counters are those the actor
    /// may act on (a guest's while <see cref="ActingFor"/> is open), read from the full state. <see cref="RunsQueued"/> is raised after
    /// the action.
    /// </summary>
    /// <returns>Null when done; else the refusal: <see cref="GameOverText"/>, <see cref="ScheduleOtherPhaseText"/> (the actor may not act
    /// in the current phase) or <see cref="ScheduleRefusedText"/>.</returns>
    public string? ActOnSchedule(string rowId)
    {
        if (s.Game is not { } g || s.Rules is not { } pack) return ScheduleRefusedText;
        if (g.State.GameOver != null) return GameOverText;
        if (g.State.EndPending != null) return EndPendingText;
        var phase = CurrentPhase();
        if (phase != null && !Sequencer.MayAct(pack, phase, ActorSides)) return ScheduleOtherPhaseText;
        if (phase == null || string.IsNullOrWhiteSpace(rowId)) return ScheduleRefusedText;
        if (ScheduleDue.For(pack, g.State, s.Model, ActorSides).FirstOrDefault(d => d.Row.Id == rowId) is not { PieceIds.Count: > 0 } due)
            return ScheduleRefusedText;
        var row = due.Row;
        var leave = row.Action == ScheduleAction.Leave;
        (string MapId, PointD Pos)? to = null;
        if (leave && !string.IsNullOrWhiteSpace(row.ZoneMapId))
        {
            if (ScheduleDue.ZoneMap(s.Model, row.ZoneMapId) is not { Boards.Count: > 0 } map) return ScheduleRefusedText;   // the validator reports it
            var board = map.Boards[0];
            to = (map.Id, new PointD(board.Offset.X + board.Width / 2.0, board.Offset.Y + board.Height / 2.0));
        }
        var queued = new List<PendingRun>();
        using (g.BeginAction(due.Label))
        {
            // B18 #110: a Leave row's check runs before the move; a counter it refuses or cannot decide stays where it is.
            var ids = leave ? Checked(phase, row, due.PieceIds) : due.PieceIds.ToList();
            if (to is { } z && ids.Count > 0) Exec(new MovePieces(ids, z.MapId, z.Pos, null));   // straight to the game: a schedule move fires no OnMove entries
            else if (leave && to == null) foreach (var id in ids) Exec(new RemovePiece(id));
            Exec(new MarkScheduled(row.Id, "Schedule: " + due.Label));
            // A deleting row has no counters left to run a formula on (the validator refuses that combination).
            if (row.RunFormulaIds() is { Count: > 0 } formulas && !(leave && to == null))
            {
                var units = ids.Where(g.State.Pieces.ContainsKey)
                    .Select(id => new Unit(id, PieceInfo.Name(g.State.Pieces[id]), null)).ToList();
                RunChain(phase.Name, formulas, units, queued, row.Id);   // B18 #111: each formula after the previous one applied
            }
        }
        RaiseQueued(queued);
        return null;
    }

    /// <summary>
    /// B18 #111: runs a schedule row's formulas in order as schedule runs (<see cref="Apply"/>): the units each one applies go on to the next.
    /// A unit refused or failed by one is not run through the rest. A unit left waiting (Semi-automatic and Hardcore: every unit; Fully
    /// automatic: one that needs an input) is queued with the formulas still to run (<see cref="PendingRun.Then"/>) and the row's id; review
    /// I1: each such unit goes on by itself as soon as it is applied (<see cref="ContinueChain"/>). A missing formula stops the chain for
    /// every unit (a later one may read its writes).
    /// </summary>
    private void RunChain(string where, IReadOnlyList<string> formulas, List<Unit> units, List<PendingRun> queued, string? rowId)
    {
        for (var k = 0; k < formulas.Count && units.Count > 0; k++)
        {
            if (FindFormula(where, formulas[k]) is not { } f) return;
            var applied = new List<Unit>();
            var rest = formulas.Skip(k + 1).ToList();
            Apply(f, "schedule", units, queued, then: rest.Count > 0 ? rest : null, applied: applied, rowId: rowId);
            units = applied.Where(u => u.PieceId == null || s.Game!.State.Pieces.ContainsKey(u.PieceId)).ToList();
        }
    }

    /// <summary>
    /// B18 review I1: after an answer applied unit <paramref name="pieceId"/> of chained run <paramref name="run"/> (read before the answer),
    /// in the answer's action: that unit alone goes on through the run's next formulas (Fully automatic: applied at once; otherwise queued as a
    /// run of its own). The other units of the run are not waited for. A unit whose piece is gone goes no further.
    /// </summary>
    private void ContinueChain(PendingRun? run, string? pieceId, List<PendingRun> queued)
    {
        if (run?.Then is not { Count: > 0 } then || s.Game?.State is not { } st) return;
        if (pieceId != null && !st.Pieces.ContainsKey(pieceId)) return;
        if ((run.Units ?? Array.Empty<PendingUnit>()).FirstOrDefault(u => u != null && !u.Applied && u.PieceId == pieceId) is not { } unit) return;
        RunChain(CurrentPhase()?.Name ?? "Schedule", then, new List<Unit> { new(unit.PieceId, unit.Label, unit.Moved) }, queued, run.RowId);
    }

    /// <summary>
    /// B18 review I1: before leaving a phase, one line per chained schedule run still open (some unit not applied): <c>{row label}: not run:
    /// {formula names}</c>, the formulas after the open one that those units never reach. No counter names and no counts; stamped with the
    /// side of the run's first open counter (null when it has none), so only that side's view keeps it.
    /// </summary>
    private void LogChainsNotRun()
    {
        if (s.Game?.State is not { } st || s.Rules is not { } pack) return;
        var lines = new List<(string Text, string? Side)>();
        foreach (var r in st.Pending ?? new())
        {
            if (r?.Then is not { Count: > 0 } then) continue;
            var open = (r.Units ?? Array.Empty<PendingUnit>()).FirstOrDefault(u => u != null && !u.Applied);
            if (open == null) continue;
            var row = pack.Schedule?.FirstOrDefault(x => x != null && x.Id == r.RowId);
            var label = row != null ? ScheduleDue.Label(row) : r.FormulaName;
            var names = string.Join(", ", then.Select(id => pack.ById<FormulaDef>(id)?.Name ?? id));
            var side = open.PieceId != null && st.Pieces.TryGetValue(open.PieceId, out var p) && p != null ? Ownership.SideOfPiece(p, st, pack) : null;
            lines.Add(($"{label}: not run: {names}", side));
        }
        foreach (var (text, side) in lines) Exec(new AddLogLine(LogKind.Calc, text, null, SideId: side, FormulaId: LogKind.NoWorking));
    }

    /// <summary>B18 #110: the refusal line's reason when a Leave row's check could not decide on a counter (no result, no error).</summary>
    public const string CheckUndecidedText = "the check cannot be decided here";

    /// <summary>
    /// B18 #110: the counters of a Leave row that pass its check formula (all of them without one), in order. Each counter is run through the
    /// check on the full state as <see cref="Applicable"/> checks a manual start unit, but with auto values: no typed inputs, no dice. A
    /// counter the check refuses, fails or cannot decide stays (fail closed) and gets the refusal line
    /// <c>{check}: {counter}: {reason}</c> (an error Calc line with the piece and the check's id, stamped for the actor, so other sides read it
    /// exactly as any refusal line). A missing check formula is logged as skipped and keeps every counter. The check's outputs are never applied.
    /// </summary>
    private List<string> Checked(PhaseDef phase, ScheduleRow row, IReadOnlyList<string> ids)
    {
        if (string.IsNullOrWhiteSpace(row.CheckFormulaId)) return ids.ToList();
        if (FindFormula(phase, row.CheckFormulaId) is not { } f || s.Runner is not { } runner || s.Game is not { } g) return new();
        var none = new Dictionary<string, string>();
        var noRolls = new Dictionary<string, IReadOnlyList<int>>();
        Func<string, int, int, IReadOnlyList<int>> dice = (_, _, _) => throw new NoRollsHere();
        var pass = new List<string>();
        var refused = new List<(string Id, string Text)>();
        using (runner.BeginPass(g.State))
            foreach (var id in ids)
            {
                if (!g.State.Pieces.TryGetValue(id, out var piece) || piece == null) continue;
                var trace = runner.Run(g.State, new RunRequest(f.Id, id, none, none, noRolls, null, true, dice));
                if (!trace.Refused && trace.Error == null && trace.Result != null) pass.Add(id);
                else refused.Add((id, $"{f.Name}: {PieceInfo.Name(piece)}: {trace.Error ?? CheckUndecidedText}"));
            }
        foreach (var (id, text) in refused) Calc(text, id, f.Id, error: true);   // after the pass: a log line is a state change
        return pass;
    }

    /// <summary>B18 #109: the refusal of Dismiss overdue when the actor's due list holds no overdue row.</summary>
    public const string NothingOverdueText = "No schedule row is overdue.";

    /// <summary>B18 #109: the Turn line of a dismissed row (no counter names, no counts).</summary>
    public static string DismissedText(string label) => "Schedule dismissed: " + label;

    /// <summary>B18 #109: the Turn line of Dismiss overdue.</summary>
    public static string DismissedOverdueText(int n) => n == 1 ? "Schedule: 1 overdue row dismissed" : $"Schedule: {n} overdue rows dismissed";

    /// <summary>
    /// B18 #109: Dismiss: marks a due row done without touching its counters or running its formulas, as one action <c>Dismiss: {label}</c>
    /// logging <c>Schedule dismissed: {label}</c>. Any row of the actor's due list may be dismissed (in solo also one without counters); the
    /// refusals are Place's (<see cref="ActOnSchedule"/>).
    /// </summary>
    public string? DismissSchedule(string rowId)
    {
        if (ScheduleRefusal() is { } why) return why;
        if (string.IsNullOrWhiteSpace(rowId)) return ScheduleRefusedText;
        if (ScheduleDue.For(s.Rules!, s.Game!.State, s.Model, ActorSides).FirstOrDefault(d => d.Row.Id == rowId) is not { } due) return ScheduleRefusedText;
        using (s.Game.BeginAction("Dismiss: " + due.Label)) Exec(new MarkScheduled(due.Row.Id, DismissedText(due.Label)));
        return null;
    }

    /// <summary>
    /// B18 #109: Dismiss overdue: marks every overdue row of the actor's due list (reached, not due now, not done) done in one action
    /// <c>Dismiss overdue rows</c> with one line <c>Schedule: {n} overdue row(s) dismissed</c>; rows due now stay. Refused as Place is, and
    /// with <see cref="NothingOverdueText"/> when there is none.
    /// </summary>
    public string? DismissOverdue()
    {
        if (ScheduleRefusal() is { } why) return why;
        var ids = ScheduleDue.For(s.Rules!, s.Game!.State, s.Model, ActorSides).Where(d => !d.Now && !string.IsNullOrWhiteSpace(d.Row.Id))
            .Select(d => d.Row.Id).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return NothingOverdueText;
        using (s.Game.BeginAction("Dismiss overdue rows")) Exec(new MarkScheduledRows(ids, DismissedOverdueText(ids.Count)));
        return null;
    }

    /// <summary>B18 review I2: the refusal of Mark earlier rows done when no row before this position is open.</summary>
    public const string NothingEarlierText = "No schedule row before this position is open.";

    /// <summary>B18 review I2: the ids of the schedule rows before this position (reached, not due now) not done yet, in pack order, whoever's
    /// counters they name (none needed). Depends only on the position and the public done list.</summary>
    private List<string> EarlierRowIds()
    {
        if (s.Game?.State is not { Position: { } pos } st || s.Rules is not { Schedule: { Count: > 0 } rows } pack) return new();
        var done = new HashSet<string>(st.ScheduleDone?.Where(x => x != null) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        return rows.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Id) && !done.Contains(r.Id)
                && ScheduleDue.Reached(pack, r, pos) && !ScheduleDue.IsNow(pack, r, pos))
            .Select(r => r.Id).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>B18 review I2: how many rows <see cref="MarkEarlierScheduleDone"/> would mark (0 after the end).</summary>
    public int EarlierScheduleRows() => s.Game?.State is { GameOver: null } ? EarlierRowIds().Count : 0;

    /// <summary>
    /// B18 review I2: the host's (or a local game's) catch-up for a loaded game: marks every schedule row before this position done, on the full
    /// state and whatever counters it names (also rows no side can act on), in one action <c>Mark earlier schedule rows done</c> with one
    /// public Turn line <c>Schedule: {n} rows before this position marked done</c>. Nothing is moved or run. The result depends only on the
    /// position and the public done list, so it reveals nothing hidden. Not offered to guests (no intent). Refused when the game is over or an
    /// end is pending, and with <see cref="NothingEarlierText"/>.
    /// </summary>
    public string? MarkEarlierScheduleDone()
    {
        if (s.Game is not { } g || s.Rules == null) return ScheduleRefusedText;
        if (g.State.GameOver != null) return GameOverText;
        if (g.State.EndPending != null) return EndPendingText;
        var ids = EarlierRowIds();
        if (ids.Count == 0) return NothingEarlierText;
        var text = ids.Count == 1 ? "Schedule: 1 row before this position marked done" : $"Schedule: {ids.Count} rows before this position marked done";
        using (g.BeginAction("Mark earlier schedule rows done")) Exec(new MarkScheduledRows(ids, text));
        return null;
    }

    /// <summary>The refusals every schedule action shares (no game, game over, end pending, another side's phase, no phase); null when the
    /// actor may act on schedule rows now.</summary>
    private string? ScheduleRefusal()
    {
        if (s.Game is not { } g || s.Rules is not { } pack) return ScheduleRefusedText;
        if (g.State.GameOver != null) return GameOverText;
        if (g.State.EndPending != null) return EndPendingText;
        var phase = CurrentPhase();
        if (phase != null && !Sequencer.MayAct(pack, phase, ActorSides)) return ScheduleOtherPhaseText;
        return phase == null ? ScheduleRefusedText : null;
    }

    /// <summary>Applies a formula result; <paramref name="runId"/> (when set) marks that unit of the pending run done.</summary>
    public bool ApplyFormula(string? runId, string? pieceId, FormulaTrace trace, bool calculated)
    {
        if (s.Game == null || s.Runner == null) return false;
        if (trace.Error != null || trace.Result == null) return false;   // a failed trace changes nothing and keeps the run pending
        if (WritesComputed(s.Rules, trace)) return false;   // a computed value is never stored: the whole trace is refused
        // A linked apply needs its run (and that unit) still pending: the phase may have moved on or another game been loaded.
        if (runId != null && !IsPending(runId, pieceId, trace.Formula.Id)) return false;
        var ask = runId == null ? null : s.Game.State.Pending.FirstOrDefault(r => r.Id == runId)?.AskSideId;
        // B22 #108: a sealed question's answer is stored, not applied, so its asked side answers on another side's counter too.
        var sealedAnswer = runId != null && s.Game.State.Pending.FirstOrDefault(r => r.Id == runId) is { Seal: not null };
        if (!sealedAnswer && !s.CanActFor(pieceId, ActorSides)) return false;   // hot-seat: only the units of the sides held (or of no side)
        if (!string.IsNullOrEmpty(ask) && ActorSides is { } held && !held.Contains(ask)) return false;   // an ask run is the asked side's (solo: anyone's)
        if (runId != null && s.Game.State.Pending.FirstOrDefault(r => r.Id == runId) is { Seal: not null } sealedRun) return SealRun(sealedRun, trace);
        var name = UnitName(pieceId);
        var unit = name ?? trace.Formula.Name;
        var tag = calculated ? "auto-calculated" : null;
        var groupRolls = runId == null ? null : GroupRollsOf(runId, pieceId, trace);   // read before the run's own changes
        // B18 #111 (review I1): the answered run when it is chained; its unit goes on through the next formulas once applied.
        var chained = runId == null ? null : s.Game.State.Pending.FirstOrDefault(r => r is { Then.Count: > 0 } && r.Id == runId);
        List<PendingRun> queued = new();
        IReadOnlyList<GameCommand> executed = Array.Empty<GameCommand>();
        using (s.Game.BeginAction(string.IsNullOrWhiteSpace(name) ? trace.Formula.Name : $"{trace.Formula.Name} on {name}"))
        {
            _askStamp = string.IsNullOrEmpty(ask) ? null : ask;   // its rolls and working follow the asked side's privacy
            try
            {
                // The whole run (rolls, a placed piece and its seeds, ledger lines, effects, removals) inside this one action.
                executed = FormulaApply.Execute(s, s.Runner.Commands(trace, null, tag, unit, Stamp()), Exec);
                LogWorking(trace, unit, tag);
            }
            finally { _askStamp = null; }
            if (runId != null) Exec(new ResolveRun(runId, new[] { pieceId }) { GroupRolls = groupRolls });
            var swept = executed.Any(x => x is RemovePiece) && ResolveGoneUnits();
            ContinueChain(chained, pieceId, queued);
            if (runId != null || swept) queued.AddRange(ContinueEntries());   // inside the answer's action: one undo takes back the answer and what it released
        }
        RaiseQueued(queued);
        // B20 #79: the answer closed this side's last open ask while another side's is open: that side answers next (hot-seat hands over).
        // Not while this side still has rows (several entries queue a run per side each): one hand-over per side, no back and forth.
        if (!string.IsNullOrEmpty(ask) && !HasOpenAsk(s.Game.State, new HashSet<string>(StringComparer.Ordinal) { ask })
            && OpenAskSide(s.Game.State) is { } next && next != ask) AskTurnChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// B7 #53: the answer to a sealed run is stored, not applied (<see cref="SealAnswer"/>: its Input values only, and a public line naming no
    /// value). The answer that completes the group releases it in the same action (<see cref="Release"/>), then the next start entries run.
    /// A second answer is refused (<see cref="AnswerRefusal"/>).
    /// </summary>
    private bool SealRun(PendingRun run, FormulaTrace trace)
    {
        if (s.Game is not { } g || AnswerRefusal(g.State, run.Id) != null) return false;
        var typed = new Dictionary<string, string>(StringComparer.Ordinal);
        // An Input the answering side cannot see (its value the host's engine read from hidden data) is not stored: the run is the side's own,
        // so its answer reaches that side's view. The release reads it from its auto value then. B22 review C1: masked on the run's counter
        // (a sealed question's; a start entry's has none), so an Input filled from that counter's hidden values is hidden too.
        var hidden = s.Rules is { } pack && !string.IsNullOrEmpty(run.AskSideId)
            ? FormulaMasking.HiddenVariables(pack, s.Model, g.State, trace.Formula, run.Units?.FirstOrDefault()?.PieceId,
                new HashSet<string>(StringComparer.Ordinal) { run.AskSideId })
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in trace.Formula.Bindings ?? new List<VariableBinding>())
        {
            if (b is not { Kind: BindingKind.Input, Variable: { } v } || hidden.Contains(v)) continue;
            if (trace.Variables.FirstOrDefault(x => x != null && x.Variable == v)?.Value is { } val) typed[v] = FormulaDialogModel.ExactText(val);
        }
        List<PendingRun> queued = new();
        var complete = false;
        using (g.BeginAction(trace.Formula.Name))
        {
            Exec(new SealAnswer(run.Id, typed, $"{AskedName(run.AskSideId)} has answered {run.FormulaName} (sealed)"));
            var group = g.State.Pending.Where(r => r != null && r.Seal == run.Seal).ToList();
            if (group.All(r => r.SealedAnswer != null))
            {
                complete = true;
                Release(group);
                queued = ContinueEntries();   // inside the answer's action: one undo takes back the answer and the release
            }
        }
        SetNotice(complete ? null : SealedNoticeText);
        if (!complete) AskTurnChanged?.Invoke();   // another side answers next: hot-seat hands the screen over
        RaiseQueued(queued);
        return true;
    }

    // ---- B22 #108: a sealed question asked on demand ----

    /// <summary>B22 #108: the trigger of a sealed question's runs.</summary>
    public const string SealedAskTrigger = "sealed";
    /// <summary>B22 #108: the one refusal for a question that cannot be asked (unknown, not a sealed question, a counter the asker may not
    /// act on, or no game).</summary>
    public const string SealedAskRefusedText = "That question cannot be asked now.";
    /// <summary>B22 #108: the same question on the same counter is still waiting for answers.</summary>
    public const string SealedAskOpenText = "That question is already waiting for answers.";
    /// <summary>B23 (B22 review M2): the asker's question with this formula is still waiting for answers (one open question per asker and
    /// formula, so no asker can hold another side's runs open with a question on every counter).</summary>
    public const string SealedAskLimitText = "Your question with that formula is still waiting for answers.";
    /// <summary>B22 #108: a side asked cannot see the counter (it could not answer on it).</summary>
    public const string SealedAskUnseenText = "Every side asked must see that counter.";
    /// <summary>B22 #108: the release found the counter gone.</summary>
    public const string SealedCounterGoneText = "the counter is gone";

    /// <summary>
    /// B22 #108: asks <paramref name="formulaId"/> (a <see cref="FormulaDef.SealedAsk"/> formula) as a sealed question on counter
    /// <paramref name="pieceId"/> (null: on no counter), in one action: a public line <c>{formula}: sealed question for {sides}</c> and one
    /// <see cref="QueueRuns"/> of one ask run per alliance (<see cref="SealedAskSides"/>), trigger <see cref="SealedAskTrigger"/>, each with
    /// <see cref="PendingRun.Seal"/> = the first run's id. Each asked side answers its run; the answers stay sealed and the last one releases
    /// them all on the counter in side order (as a sealed start entry's). It never blocks the start entries. Host only (a guest sends
    /// <see cref="SealedAskIntent"/>); the actor must be able to act on the counter, and the formula's phase limit applies.
    /// </summary>
    /// <returns>Null when asked; else the refusal.</returns>
    public string? AskSealed(string formulaId, string? pieceId)
    {
        if (s.Game is not { } g || s.Rules is not { } pack || s.Runner == null || s.IsGuest || s.IsViewerCopy || s.IsReplaying) return SealedAskRefusedText;
        if (g.State.GameOver != null) return GameOverText;
        if (g.State.EndPending != null) return EndPendingText;
        if (pack.ById<FormulaDef>(formulaId ?? "") is not { SealedAsk: true } f) return SealedAskRefusedText;
        if (pieceId != null)
        {
            if (!g.State.Pieces.TryGetValue(pieceId, out var piece) || !s.CanActFor(pieceId, ActorSides)) return SealedAskRefusedText;
            if (!PieceFilter.FormulasFor(pack, piece, g.State, s.Model).Any(x => x.Id == f.Id)) return SealedAskRefusedText;
        }
        else if (ActorSides != null && CurrentPhase() is { } ph && !Sequencer.MayAct(pack, ph, ActorSides)) return SealedAskRefusedText;
        if (!FormulaPhases.Allowed(pack, g.State, f, out var why)) return FormulaPhases.Refusal(f, why!);
        if ((g.State.Pending ?? new()).Any(r => r is { Trigger: SealedAskTrigger } && r.FormulaId == f.Id && r.Units?.FirstOrDefault()?.PieceId == pieceId))
            return SealedAskOpenText;
        var askedBy = ActorSides?.Where(x => x != null).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (askedBy is { Count: > 0 } && (g.State.Pending ?? new()).Any(r => r is { Trigger: SealedAskTrigger, AskedBy: { } by } && r.FormulaId == f.Id
                && by.Any(askedBy.Contains)))
            return SealedAskLimitText;
        var asked = SealedAskSides(pack, f);
        if (asked.Count == 0) return SealedAskRefusedText;
        if (pieceId != null && asked.Any(side => !new PieceAccess(g.State, pack, s.Model, SideFacts.Held(pack, new[] { side })!).CanSee(pieceId)))
            return SealedAskUnseenText;
        var seal = Guid.NewGuid().ToString("N");
        // The unit's label is the formula's: another side may not know the counter's name.
        var runs = asked.Select((side, i) => new PendingRun(i == 0 ? seal : Guid.NewGuid().ToString("N"), f.Id, f.Name, SealedAskTrigger,
            new[] { new PendingUnit(pieceId, f.Name, null, false) }, false)
            { AskSideId = side, Seal = seal, AskedBy = askedBy is { Count: > 0 } ? askedBy : null }).ToList();
        using (g.BeginAction($"{f.Name}: sealed question"))
        {
            PublicLine($"{f.Name}: sealed question for {string.Join(", ", asked.Select(AskedName))}");
            Exec(new QueueRuns(runs));
        }
        RaiseQueued(runs);
        if (OpenAskSide(g.State) is { } next && (ActorSides == null || !ActorSides.Contains(next))) AskTurnChanged?.Invoke();
        return null;
    }

    /// <summary>B22 #108: the sides a sealed question asks, one per alliance group (sides of one alliance answer once; a side without an
    /// alliance alone), in pack order of the groups: the group's side listed in <see cref="FormulaDef.SealedSides"/>, else its first side.</summary>
    public static IReadOnlyList<string> SealedAskSides(RulesPack pack, FormulaDef f)
    {
        var sides = pack.Sides.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Id)).ToList();
        string Group(SideDef d) => SideFacts.Alliance(d)?.ToUpperInvariant() ?? "\u0000" + d.Id;
        var listed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in f.SealedSides ?? new())
            if (sides.FirstOrDefault(x => x.Id == id) is { } d) listed.TryAdd(Group(d), d.Id);
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in sides)
            if (seen.Add(Group(d))) res.Add(listed.GetValueOrDefault(Group(d)) ?? d.Id);
        return res;
    }

    /// <summary>A Calc line with no working stamped with no side (every viewer reads it; it holds no value).</summary>
    private void PublicLine(string text) => Exec(new AddLogLine(LogKind.Calc, text, null, SideId: null, FormulaId: LogKind.NoWorking));

    /// <summary>The name of an asked side (its id when the name is blank or the side is unknown).</summary>
    private string AskedName(string? sideId) =>
        s.Rules?.Sides.FirstOrDefault(x => x != null && x.Id == sideId) is { } sd ? SideName(sd) : sideId ?? "";

    /// <summary>
    /// Releases a complete sealed group (B7 #53): <c>{formula}: every side has answered</c>, then each run in pack side order, stamped with its
    /// side and run on the current state with its sealed answer (later runs see earlier runs' writes; an Input hidden from the side was not
    /// stored and is read from its auto value now; with no PickSides, an Input's choices filter is judged on the full state); a run that cannot apply logs
    /// <c>{formula}: {Side}: {error}</c> (an error line of the formula, stamped with the side). Every run is then resolved.
    /// </summary>
    private void Release(List<PendingRun> group)
    {
        if (s.Game is not { } g || s.Runner is not { } runner || s.Rules is not { } pack || group.Count == 0) return;
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < pack.Sides.Count; i++)
            if (pack.Sides[i]?.Id is { } id) order.TryAdd(id, i);
        var runs = group.OrderBy(r => r.AskSideId != null && order.TryGetValue(r.AskSideId, out var i) ? i : int.MaxValue).ToList();
        PublicLine($"{runs[0].FormulaName}: every side has answered");
        var none = new Dictionary<string, string>();
        var noRolls = new Dictionary<string, IReadOnlyList<int>>();
        foreach (var r in runs)
        {
            _askStamp = string.IsNullOrEmpty(r.AskSideId) ? null : r.AskSideId;   // its working follows the asked side's privacy
            var on = r.Units?.FirstOrDefault()?.PieceId;   // B22 #108: a sealed question runs on its counter (a start entry's on none)
            try
            {
                var f = pack.ById<FormulaDef>(r.FormulaId);
                var trace = f == null ? null
                    : on != null && !g.State.Pieces.ContainsKey(on) ? null
                    : runner.Run(g.State, new RunRequest(f.Id, on, r.SealedAnswer ?? none, none, noRolls, null, UseAutoValues: true) { AskSideId = r.AskSideId });
                var error = f != null && trace == null ? SealedCounterGoneText
                    : trace == null ? $"formula \"{r.FormulaId}\" not found"
                    : trace.Error is { } raw ? (ErrorHiddenFrom(pack, f!, on, r.AskSideId) ? FormulaMasking.ErrorHiddenText : raw)
                    : trace.Result == null || WritesComputed(pack, trace) ? FormulaMasking.ErrorHiddenText : null;
                if (error != null || trace == null) Calc($"{r.FormulaName}: {AskedName(r.AskSideId)}: {error}", formulaId: f?.Id ?? r.FormulaId, error: true);
                else
                {
                    FormulaApply.Execute(s, runner.Commands(trace, null, null, trace.Formula.Name, Stamp()), Exec);
                    LogWorking(trace, trace.Formula.Name, null);
                }
            }
            finally { _askStamp = null; }
            Exec(new ResolveRun(r.Id, new string?[] { on }));
        }
    }

    /// <summary>B22 review I1: a released run's error line is stamped with its asked side and read by it in full, while the run read the full
    /// state (and a sealed question's counter): its raw error may name or echo data hidden from that side. True when the formula, run on
    /// <paramref name="on"/>, reads anything hidden from <paramref name="askSide"/>, or draws (fail closed: no side, or the state, is unknown).</summary>
    private bool ErrorHiddenFrom(RulesPack pack, FormulaDef f, string? on, string? askSide)
    {
        if (FormulaMasking.DrawErrorsHidden(f)) return true;
        if (string.IsNullOrEmpty(askSide)) return false;   // no asked side: the line has no reader to hide it from (as before)
        if (s.Game?.State is not { } st) return true;
        return FormulaMasking.HiddenVariables(pack, s.Model, st, f, on, new HashSet<string>(StringComparer.Ordinal) { askSide }).Count > 0;
    }

    /// <summary>
    /// The dice a pending unit's answer draws for its roll group (B4): with a <see cref="FormulaDef.GroupRoll"/> formula and a unit in a group,
    /// {group: the keys this run rolled itself (not the group's shared ones)}; null otherwise. Saved on the run by its <see cref="ResolveRun"/>,
    /// so the group's other units reuse them and undoing the answer drops them.
    /// </summary>
    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>? GroupRollsOf(string runId, string? pieceId, FormulaTrace trace)
    {
        if (!trace.Formula.GroupRoll || s.Game?.State.Pending.FirstOrDefault(r => r != null && r.Id == runId) is not { } run) return null;
        if ((run.Units ?? Array.Empty<PendingUnit>()).FirstOrDefault(u => u is { Applied: false } && u.PieceId == pieceId)?.Group is not { } group) return null;
        return Drawn(trace) is { } dice ? new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>(StringComparer.Ordinal) { [group] = dice } : null;
    }

    /// <summary>The keys a run rolled itself (rolled, pinned or typed dice; not those taken from its group), under their group keys
    /// (<see cref="RollGroups.GroupKey"/>), or null when none.</summary>
    private static Dictionary<string, IReadOnlyList<int>>? Drawn(FormulaTrace trace)
    {
        var res = RollGroups.Drawn(trace);
        return res.Count == 0 ? null : res;
    }

    /// <summary>
    /// After a run that deleted pieces (B3: a Piece Remove may delete another pending unit): resolves, in the caller's action, every pending
    /// run's unapplied units whose piece is gone, so a run left with only gone units ends and the start entries are not stalled.
    /// </summary>
    /// <returns>True when any unit was resolved.</returns>
    private bool ResolveGoneUnits()
    {
        if (s.Game?.State is not { } st) return false;
        var sweeps = (st.Pending ?? new()).Where(r => r != null)
            .Select(r => (r.Id, Gone: (r.Units ?? Array.Empty<PendingUnit>()).Where(u => u is { Applied: false, PieceId: { } id } && !st.Pieces.ContainsKey(id))
                .Select(u => u.PieceId).ToList()))
            .Where(x => x.Gone.Count > 0).ToList();
        foreach (var (id, gone) in sweeps) Exec(new ResolveRun(id, gone) { Gone = true });   // counted as removed, not applied
        return sweeps.Count > 0;
    }

    /// <summary>
    /// After an answer (spec #32): when the start entries stopped at this position and no start run is left waiting, runs the entries from the
    /// cursor on, stamped as Next Phase stamps them (the session's view, not a guest's sides). Host only.
    /// </summary>
    private List<PendingRun> ContinueEntries()
    {
        if (s.Game?.State is not { StartCursor: { } cursor } st || cursor.At != st.Position) return new();
        if (st.Pending.Any(r => r is { Trigger: "start" })) return new();
        if (s.IsGuest || s.IsViewerCopy || s.IsReplaying || CurrentPhase() is not { } phase || phase.Id != cursor.At.PhaseId) return new();
        return AsTrigger(phase, () => RunEntries(phase, phase.OnStart, "start", StartCursors.NextIndex(phase, cursor)), hostView: true);   // B20 #103: by formula id
    }

    /// <summary>Before leaving a phase whose start entries stopped: names the entries that never ran (Calc, no working, trigger stamp).</summary>
    private void LogNotRun(PhaseDef phase, PhasePosition at)
    {
        if (s.Game?.State.StartCursor is not { } cursor || cursor.At != s.Game.State.Position || cursor.At.PhaseId != at.PhaseId) return;
        var left = (phase.OnStart ?? new()).Skip(Math.Max(0, StartCursors.NextIndex(phase, cursor))).Where(e => e != null)
            .Select(e => s.Rules!.ById<FormulaDef>(e.FormulaId)?.Name ?? e.FormulaId).ToList();
        if (left.Count == 0) return;   // a cursor past the end (a rules edit) counts as done
        AsTrigger(phase, () => { Calc("not run: " + string.Join(", ", left), formulaId: LogKind.NoWorking); return 0; });
    }

    /// <summary>B7 #53: before leaving a phase while a sealed group has any answer, one line per such group (Calc, no working, trigger stamp);
    /// the pending runs then go as every pending run goes.</summary>
    private void LogDiscarded(PhaseDef phase)
    {
        if (s.Game?.State is not { } st) return;
        var names = (st.Pending ?? new()).Where(r => r?.Seal != null).GroupBy(r => r.Seal!, StringComparer.Ordinal)
            .Where(grp => grp.Any(r => r.SealedAnswer != null)).Select(grp => grp.First().FormulaName).ToList();
        if (names.Count == 0) return;
        AsTrigger(phase, () =>
        {
            foreach (var name in names) PublicLine($"{name}: not every side answered; the sealed answers were discarded");
            return 0;
        });
    }

    /// <summary>True when an output of the trace writes a computed property (a trace built elsewhere, or from a pack edited by hand).</summary>
    public static bool WritesComputed(RulesPack? pack, FormulaTrace trace) =>
        (trace.Outputs ?? Array.Empty<OutputPreview>()).Any(o => o != null && LedgerViewRules.ComputedRefusal(pack, o.PropertyId) != null);

    /// <summary>True while the run exists and the unit for this piece is not yet applied.</summary>
    public bool IsPending(string runId, string? pieceId, string? formulaId = null) =>
        s.Game?.State.Pending.FirstOrDefault(r => r.Id == runId) is { } run && (formulaId == null || run.FormulaId == formulaId) && run.Units.Any(u => u.PieceId == pieceId && !u.Applied);

    /// <summary>A run with no ledger outputs has no ledger line carrying its working; log it so every calculation is visible (spec 9).</summary>
    /// <remarks>That line records the applied run (<see cref="AddLogLine.AppliedRun"/>, <c>runs()</c>), as the first ledger line does for a run
    /// with outputs, so every applied run is counted exactly once.</remarks>
    private void LogWorking(FormulaTrace trace, string unit, string? tag)
    {
        // A run with any output or effect logs its working itself (FormulaRunner.Commands: on its first own write, else on a line of its own).
        if (trace.Outputs.Count > 0 || (trace.Effects?.Count ?? 0) > 0 || string.IsNullOrWhiteSpace(trace.Working)) return;
        Exec(new AddLogLine(LogKind.Calc, $"{unit}: {trace.Working}" + (tag == null ? "" : $" ({tag})"), trace.PieceId, SideId: Stamp(),
            FormulaId: trace.Formula.Id) { AppliedRun = trace.Formula.Id, RunKey = trace.RunKey, StampPhase = trace.StampPhase, SeenBy = trace.AggregateSeenBy });   // B11: who saw its aggregates
    }

    private string? UnitName(string? pieceId) =>
        pieceId != null && s.Game!.State.Pieces.TryGetValue(pieceId, out var p) ? PieceInfo.Name(p) : null;

    // ---- triggers ----

    /// <summary>Entering a phase (Start, Next Phase): resets the properties that reset there (spec #56), seeds again, then runs the start entries.
    /// A victory condition met on entry (B5 #73) ends the game instead of the start entries.</summary>
    /// <returns>The runs queued (the caller raises <see cref="RunsQueued"/> once its action has closed).</returns>
    private List<PendingRun> EnterPhase(PhaseDef phase)
    {
        ResetAtEntry(phase);
        DropPastTurnsAtEntry();
        if (VictoryOnEntry(phase)) return new();
        return OnEnter(phase);
    }

    // ---- game end (B5 #73) ----

    /// <summary>Only the game's authority decides the end: the host, solo or hot-seat; never a guest, a viewer copy or a replayed turn
    /// (replay re-applies the recorded <see cref="EndGame"/>).</summary>
    private bool Decides => !s.IsGuest && !s.IsViewerCopy && !s.IsReplaying;

    /// <summary>Checks the victory conditions of the entered phase (host only); the first met ends the game.</summary>
    private bool VictoryOnEntry(PhaseDef phase)
    {
        if (!Decides || s.Rules is not { Victory.Count: > 0 } pack || s.Game?.State is not { Position: { } at } st) return false;
        if (GameEnd.Check(pack, st, at, phase.Id, s.Model, WarnVictory) is not { } won) return false;
        EndGameBy(pack, won);
        return true;
    }

    /// <summary>Ends the game with <paramref name="won"/>'s result (null: the last turn was played, no winner); an alliance wins together
    /// (<see cref="GameEnd.Winners"/>, B10).</summary>
    private void EndGameBy(RulesPack pack, VictoryCondition? won)
    {
        // B12 #114: a pack that asks for a confirm records the end as pending (nothing revealed) until a player confirms it.
        if (pack.ConfirmEnd) Exec(new ProposeEnd(GameEnd.ResultText(pack, won), GameEnd.Winners(pack, won), won?.Id));
        else Exec(new EndGame(GameEnd.ResultText(pack, won), GameEnd.Winners(pack, won), won?.Id));
    }

    // ---- the confirm before a game end (B12 #114) ----

    /// <summary>The refusal of Next Phase and schedule rows while a game end waits for its confirm.</summary>
    public const string EndPendingText = "The game end is waiting: end the game or cancel it first.";

    /// <summary>The refusal of a confirm or cancel when no game end is waiting.</summary>
    public const string NoEndPendingText = "No game end is waiting.";

    /// <summary>The refusal of a cancel that undo cannot reach (a turn already sent, or no history).</summary>
    public const string EndCancelBlockedText = "The game end can't be cancelled: the step that ended it can no longer be undone.";

    /// <summary>The refusal of a confirm or cancel from an online viewer that holds no side.</summary>
    public const string EndSpectatorText = "Only a player can end the game or cancel the end.";

    /// <summary>The phase strip notice while a game end waits: <c>Game end pending: {text}</c>.</summary>
    public static string EndPendingNotice(string text) => "Game end pending: " + text;

    /// <summary>The confirm of a pending end (<see cref="GameState.EndPending"/>): its condition named from the pack.</summary>
    public static EndAsk EndAskOf(RulesPack pack, GameOverState pending) =>
        new(pending.Text, pending.VictoryId,
            pending.VictoryId == null ? null : pack.Victory?.FirstOrDefault(v => v != null && v.Id == pending.VictoryId)?.Condition);

    /// <summary>
    /// Ends the game with the pending result (one action, <c>End the game</c>; the reveal happens now), then raises <see cref="PhaseBoundary"/>
    /// (the final autosave). Host, solo or hot-seat only (a guest's answer reaches the host as an intent).
    /// </summary>
    /// <returns>Null when ended; else <see cref="NoEndPendingText"/> or <see cref="ModuleSession.GuestUndoText"/>-like refusals.</returns>
    public string? ConfirmEnd()
    {
        if (s.Game is not { } g || g.State.EndPending is not { } p || g.State.GameOver != null) return NoEndPendingText;
        if (!Decides) return IntentExecutor.HostOnlyText;
        using (g.BeginAction("End the game"))
            Exec(new EndGame(p.Text, p.Winners, p.VictoryId));
        SetNotice(null);
        PhaseBoundary?.Invoke();
        return null;
    }

    /// <summary>
    /// Cancels a pending end by undoing actions until it is gone (normally one: the press that proposed it); the record that met the
    /// condition stays (Undo takes it back). <paramref name="canUndo"/> and <paramref name="undo"/> are the history's (the host's
    /// <see cref="HistoryController"/>), so the log and guests see an ordinary undo.
    /// </summary>
    /// <returns>Null when cancelled; else <see cref="NoEndPendingText"/> or <see cref="EndCancelBlockedText"/>.</returns>
    public string? CancelEnd(Func<bool> canUndo, Action undo)
    {
        if (s.Game is not { State: { EndPending: not null, GameOver: null } } g) return NoEndPendingText;
        if (!Decides) return IntentExecutor.HostOnlyText;
        // Only the action that proposed the end is undone: with later steps on top (the end answered Later), refuse rather than throw
        // away a player's work or dice.
        if (g.Actions.Count == 0 || !g.Log.Skip(g.Actions[^1].Start).Any(x => x is ProposeEnd)) return EndCancelLaterStepsText;
        if (!canUndo()) return EndCancelBlockedText;
        undo();
        return g.State.EndPending == null ? null : EndCancelBlockedText;
    }

    /// <summary>The refusal of a Cancel when steps were made after the end was proposed.</summary>
    public const string EndCancelLaterStepsText = "Steps were made after the game end was proposed: undo them first, then cancel the end.";

    private static readonly System.Text.RegularExpressions.Regex VictoryNumber = new(@"^Victory condition (\d+) ");

    /// <summary>A victory condition that failed: one diagnostics warning per condition (its number) per session.</summary>
    private void WarnVictory(string text)
    {
        var m = VictoryNumber.Match(text);
        s.Log.AddOnce("victory:" + (m.Success ? m.Groups[1].Value : text), DiagnosticSeverity.Warning, "rules", text);
    }

    private void ResetAtEntry(PhaseDef phase)
    {
        if (s.Rules is not { } pack || s.IsGuest || s.IsViewerCopy || s.IsReplaying) return;   // host only
        // B15: reset values (#98) and a line naming only what was reset (#101), worked out on the state before the reset
        if (s.Game is not { } g || ResetPlan.Build(g.State, pack, s.Model, phase, s.Log) is not { } reset) return;
        Exec(reset);
        s.SeedLedgers();   // sheet and starting value properties start again from their starting value
    }

    /// <summary>B6: drops the keys of past turns of the turn-keyed properties (one command, inside the Next Phase action); host only, as
    /// <see cref="ResetAtEntry"/>. Nothing is executed when no such property has a key below the current turn.</summary>
    private void DropPastTurnsAtEntry()
    {
        if (s.Rules is not { } pack || s.Game is not { } g || s.IsGuest || s.IsViewerCopy || s.IsReplaying) return;   // host only
        if (KeyedValues.DropCommand(g.State, pack, g.State.Turn.Turn) is { } drop) Exec(drop);
    }

    /// <returns>The runs queued (the caller raises <see cref="RunsQueued"/> once its action has closed).</returns>
    private List<PendingRun> OnEnter(PhaseDef phase) => AsTrigger(phase, () => RunEntries(phase, phase.OnStart, "start"));

    /// <summary>Runs the phase's end entries (tag "end") and records that they ran this pass (<see cref="EndPhase"/>).</summary>
    /// <returns>The runs queued (the caller raises <see cref="RunsQueued"/> once its action has closed).</returns>
    private List<PendingRun> OnLeave(PhaseDef phase, PhasePosition at)
    {
        var queued = AsTrigger(phase, () => RunEntries(phase, phase.OnEnd, "end"));
        Exec(new EndPhase(at));
        return queued;
    }

    /// <summary>
    /// OnStart / OnEnd entries from index <paramref name="from"/>: once, or for each unit of the phase's side. Start entries run strictly in
    /// order (spec #32): after the first entry that queued a run the rest wait and <see cref="GameState.StartCursor"/> records where; once
    /// every entry has run a set cursor is cleared. OnEnd entries all run at once.
    /// </summary>
    private List<PendingRun> RunEntries(PhaseDef phase, List<StartEntry>? entries, string trigger, int from = 0)
    {
        var queued = new List<PendingRun>();
        if (s.Game == null || s.Rules is not { } pack) return queued;
        var list = entries ?? new();
        var start = trigger == "start";
        for (var i = Math.Max(0, from); i < list.Count; i++)
        {
            var e = list[i];
            if (e == null) continue;
            var f = FindFormula(phase, e.FormulaId);
            if (f == null) continue;
            if (BadFilter(phase, f, e.UnitFilter)) continue;
            if (start && e.Sealed)
            {
                // B7 #53: every side answers in secret; the entry counts as one, done once every run of its group is resolved.
                if (ApplySealed(f, queued) && i + 1 < list.Count)
                {
                    Exec(new SetStartCursor(StartCursors.At(s.Game.State.Position!, list, i + 1)));
                    return queued;
                }
                continue;
            }
            if (e.AskOwner && e.ForEach == ForEachMode.Units && Sequencer.ActingSide(pack, phase) == null)
            {
                // B20 #79: one run per owning side of the units, in side order, each asked of that side; units of no side run unasked.
                if (ApplyByOwner(pack, phase, f, e, trigger, queued) && start && i + 1 < list.Count)
                {
                    Exec(new SetStartCursor(StartCursors.At(s.Game.State.Position!, list, i + 1)));
                    return queued;
                }
                continue;
            }
            var units = e.ForEach == ForEachMode.Once
                ? new List<Unit> { new(null, f.Name, null) }
                : Sequencer.UnitsFor(pack, s.Game.State, phase, f, e.UnitFilter, s.Model).Select(p => new Unit(p.Id, PieceInfo.Name(p), null)).ToList();
            var ask = e.AskSideId;
            var asked = false;
            if (!string.IsNullOrEmpty(e.AskSideFrom))
            {
                // B20 #78: the side a global numbers, read now on the host; a value naming no side still queues (asked of nobody).
                asked = true;
                ask = AskedSides.Numbered(s.Game.State, pack, s.Model, e.AskSideFrom);
            }
            var before = queued.Count;
            var waits = Apply(f, trigger, units, queued, ask, queue: asked);
            // B20 #78: a value naming no side is said only when a run was queued (asked of nobody); nothing queued says nothing.
            if (asked && ask == null && queued.Count > before)
                Calc(AskedSides.NoSideText(f.Name, pack.ById<PropertyDef>(e.AskSideFrom!) is { } g && !string.IsNullOrWhiteSpace(g.Name) ? g.Name : e.AskSideFrom!), formulaId: LogKind.NoWorking);
            if (waits && start && i + 1 < list.Count)
            {
                Exec(new SetStartCursor(StartCursors.At(s.Game.State.Position!, list, i + 1)));
                return queued;
            }
        }
        if (start && s.Game.State.StartCursor != null) Exec(new SetStartCursor(null));
        return queued;
    }

    /// <summary>
    /// B20 #79: the entry's units grouped by owning side (<see cref="Ownership.PieceSides"/>, first matching side filter), one
    /// <see cref="Apply"/> per side in pack order with that side asked; the units of no side last, unasked (as without the option).
    /// </summary>
    /// <returns>True when any run was queued.</returns>
    private bool ApplyByOwner(RulesPack pack, PhaseDef phase, FormulaDef f, StartEntry e, string trigger, List<PendingRun> queued)
    {
        var pieces = Sequencer.UnitsFor(pack, s.Game!.State, phase, f, e.UnitFilter, s.Model);
        if (pieces.Count == 0) return false;
        var owner = Ownership.PieceSides(s.Game.State, pack);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var k = 0; k < pack.Sides.Count; k++)
            if (pack.Sides[k]?.Id is { Length: > 0 } id) order.TryAdd(id, k);
        var any = false;
        foreach (var group in pieces.GroupBy(p => owner(p)).OrderBy(g => g.Key != null && order.TryGetValue(g.Key, out var k) ? k : int.MaxValue).ToList())
            any |= Apply(f, trigger, group.Select(p => new Unit(p.Id, PieceInfo.Name(p), null)).ToList(), queued, group.Key);
        return any;
    }

    /// <summary>Executes one move gesture (any number of pieces), then fires the current phase's OnMove entries for the moved pieces.</summary>
    public void ExecuteMove(IReadOnlyList<MovePieces> moves)
    {
        if (s.Game is not { } g) return;
        List<PendingRun> queued;
        using (g.BeginAction()) queued = MoveAndTrigger(g, moves);
        RaiseQueued(queued);
    }

    /// <summary>The moves plus their OnMove triggers (one action, opened by <see cref="ExecuteMove"/>).</summary>
    private List<PendingRun> MoveAndTrigger(GameSession g, IReadOnlyList<MovePieces> moves)
    {
        var queued = new List<PendingRun>();
        var records = new Dictionary<string, MoveRecord>();
        foreach (var m in moves)
            foreach (var id in m.PieceIds ?? Array.Empty<string>())
                if (g.State.Pieces.TryGetValue(id, out var p)) records.TryAdd(id, new MoveRecord(id, p.MapId, p.Pos));
        foreach (var m in moves) Exec(m);

        if (s.Rules is not { } pack || s.Runner == null || CurrentPhase() is not { } phase || phase.OnMove is not { Count: > 0 }) return queued;
        return AsTrigger(phase, () => OnMoveCore(g, pack, phase, records, queued));
    }

    private List<PendingRun> OnMoveCore(GameSession g, RulesPack pack, PhaseDef phase, Dictionary<string, MoveRecord> records, List<PendingRun> queued)
    {
        var distances = new Dictionary<string, double>();
        var bySide = Sequencer.ActingSide(pack, phase) != null;
        // Built once per call: before the loop when the phase side has allies (B10: every entry's selection shares it), else only when an
        // Other / Any entry groups its runs by owner.
        var allied = SideFacts.Allies(pack, phase.SideId) != null;
        Func<PieceInstance, string?>? owner = allied ? Ownership.PieceSides(g.State, pack) : null;
        foreach (var e in phase.OnMove)
        {
            if (e == null) continue;
            var f = FindFormula(phase, e.FormulaId);
            if (f == null) continue;
            if (BadFilter(phase, f, e.UnitFilter)) continue;
            var moved = Sequencer.MovedUnitsFor(pack, g.State, phase, f, e, s.Model, owner)
                .Where(p => records.ContainsKey(p.Id)).ToList();
            if (!bySide || e.FiresFor == MoveSide.Acting)
            {
                Apply(f, "move", MovedUnits(moved, records, distances), queued);
                continue;
            }
            // Other / Any: each owner's pieces are a run made for that owner (its stamp, its own queued run), as if that player ran it.
            owner ??= Ownership.PieceSides(g.State, pack);
            foreach (var group in moved.GroupBy(p => owner(p)))
                AsOwner(group.Key, () => Apply(f, "move", MovedUnits(group, records, distances), queued));
        }
        return queued;
    }

    /// <summary>The moved pieces as units with their moved distance (measured once per piece; a problem is logged and counts as 0).</summary>
    private List<Unit> MovedUnits(IEnumerable<PieceInstance> pieces, Dictionary<string, MoveRecord> records, Dictionary<string, double> distances)
    {
        var units = new List<Unit>();
        foreach (var p in pieces)
        {
            var rec = records[p.Id];
            if (!distances.TryGetValue(p.Id, out var d))
            {
                var (cells, problem) = MoveMeasure.Cells(s.Model, rec.FromMap, rec.From, p.MapId, p.Pos);
                d = cells;
                distances[p.Id] = d;
                if (problem != null) Calc($"{PieceInfo.Name(p)}: moved distance counted as 0 ({problem})", p.Id, LogKind.NoWorking);
            }
            units.Add(new Unit(p.Id, PieceInfo.Name(p), d));
        }
        return units;
    }

    /// <summary>
    /// Inside a trigger, runs <paramref name="run"/> stamped for <paramref name="side"/> (a piece's owner) when a hot-seat stamp is in use;
    /// a piece of no side keeps the phase's stamp.
    /// </summary>
    private void AsOwner(string? side, Action run)
    {
        var outer = _triggerSide;
        if (side != null && ActorSides != null) _triggerSide = side;
        try { run(); }
        finally { _triggerSide = outer; }
    }

    private FormulaDef? FindFormula(PhaseDef phase, string id) => FindFormula(phase.Name, id);

    private FormulaDef? FindFormula(string where, string id)
    {
        var f = s.Rules!.ById<FormulaDef>(id);
        if (f == null) Calc($"{where}: formula \"{id}\" not found — skipped", formulaId: LogKind.NoWorking, error: true);
        return f;
    }

    private bool BadFilter(PhaseDef phase, FormulaDef f, string? entryFilter)
    {
        var side = Sequencer.ActingSide(s.Rules!, phase);
        foreach (var src in new[] { entryFilter, f.AppliesTo, side?.UnitFilter })
        {
            if (string.IsNullOrWhiteSpace(src)) continue;
            try { Parser.Parse(src); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Calc($"{phase.Name}: filter \"{src}\" is not valid — skipped", formulaId: LogKind.NoWorking, error: true);
                return true;
            }
        }
        return false;
    }

    /// <summary>A roll attempted while a start unit's precondition is checked (<see cref="Applicable"/>): the unit is kept.</summary>
    private sealed class NoRollsHere() : Exception("Rolls are not made here");

    /// <summary>
    /// Semi-automatic and Hardcore start entries (spec #32) and schedule formula runs (spec #62): leaves out the units whose precondition is decided false, logging the refusal
    /// as Fully automatic does, so a unit that can never be applied does not hold the later entries. The check uses no inputs and no auto
    /// values and never rolls; a unit whose precondition is undecided (or whose run fails for another reason) stays in the run.
    /// </summary>
    private List<Unit> Applicable(FormulaDef f, List<Unit> units)
    {
        if (s.Runner is not { } runner || s.Game is not { } g || string.IsNullOrWhiteSpace(f.Precondition)) return units;
        var none = new Dictionary<string, string>();
        var noRolls = new Dictionary<string, IReadOnlyList<int>>();
        Func<string, int, int, IReadOnlyList<int>> dice = (_, _, _) => throw new NoRollsHere();
        var kept = new List<Unit>();
        using (runner.BeginPass(g.State))
            foreach (var u in units)
            {
                var trace = runner.Run(g.State, new RunRequest(f.Id, u.PieceId, none, none, noRolls, u.Moved, false, dice));
                if (trace.Refused) Calc($"{f.Name}: {u.Label}: {trace.Error}", u.PieceId, f.Id, error: true);   // as Fully automatic logs it
                else kept.Add(u);
            }
        return kept;
    }

    /// <summary>
    /// B16 review I1: true when a Fully automatic unit with a result must still be queued because whether it needs an Input depends on an
    /// "Only when" over data some side cannot see: the run as that side is shown it (<see cref="FormulaMasking.Guarded"/>: guard boxes asked,
    /// guarded bindings undecided) has no result. Re-runs on the real run's dice and never rolls; false (no extra run) when nothing is guarded.
    /// </summary>
    private bool NeedsInputOnAnyView(FormulaDef f, Unit u, FormulaTrace real)
    {
        if (s.Runner is not { } runner || s.Game?.State is not { } st) return false;
        var none = new Dictionary<string, string>();
        var req = new RunRequest(f.Id, u.PieceId, none, none, real.RollsByKey, u.Moved, true, (_, n, _) => Enumerable.Repeat(1, n).ToList());
        if (FormulaMasking.Guarded(f, FormulaMasking.HiddenFromAnySide(s, f, u.PieceId), req) is not { } shown) return false;
        return runner.Run(st, shown).Result == null;
    }

    /// <summary>Each unit's roll group (<see cref="RollGroups.Assign"/>) for a <see cref="FormulaDef.GroupRoll"/> formula; null otherwise.</summary>
    private IReadOnlyList<string?>? Groups(FormulaDef f, List<Unit> units) =>
        f.GroupRoll && s.Game is { } g && s.Rules is { } pack ? RollGroups.Assign(g.State, pack, s.Model, units.Select(u => u.PieceId).ToList()) : null;

    /// <summary>
    /// A sealed start entry (B7 #53): in one <see cref="QueueRuns"/>, one ask run per side of the pack (pack order), each with
    /// <see cref="PendingRun.Seal"/> = the first run's id, in every difficulty. In the manual modes a precondition decided false leaves the
    /// entry out, as for any start entry. It runs once (the validator refuses another For each).
    /// </summary>
    /// <returns>True when the runs were queued.</returns>
    private bool ApplySealed(FormulaDef f, List<PendingRun> queued)
    {
        if (s.Game == null || s.Rules is not { } pack) return false;
        var units = new List<Unit> { new(null, f.Name, null) };
        if (s.Game.State.Difficulty != Difficulty.FullyAuto) units = Applicable(f, units);
        if (units.Count == 0) return false;
        var sides = pack.Sides.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Id)).Select(x => x.Id).Distinct(StringComparer.Ordinal).ToList();
        if (sides.Count == 0) return false;
        var seal = Guid.NewGuid().ToString("N");
        var runs = sides.Select((side, i) => new PendingRun(i == 0 ? seal : Guid.NewGuid().ToString("N"), f.Id, f.Name, "start",
            new[] { new PendingUnit(null, f.Name, null, false) }, false) { AskSideId = side, Seal = seal }).ToList();
        Exec(new QueueRuns(runs));
        queued.AddRange(runs);
        return true;
    }

    /// <param name="askSideId">An entry that asks a side (spec #72): its run is always queued, for that side, in every difficulty.</param>
    /// <returns>True when a run was queued.</returns>
    /// <param name="then">B18 #111: the formulas still to run after this one (set on a queued run as <see cref="PendingRun.Then"/>).</param>
    /// <param name="applied">B18 #111: receives the units applied here and now (Fully automatic).</param>
    /// <param name="rowId">B18 review I1: the schedule row of a chained run (set as <see cref="PendingRun.RowId"/> with <paramref name="then"/>).</param>
    private bool Apply(FormulaDef f, string trigger, List<Unit> units, List<PendingRun> queued, string? askSideId = null,
        IReadOnlyList<string>? then = null, List<Unit>? applied = null, string? rowId = null, bool queue = false)
    {
        if (units.Count == 0 || s.Game == null) return false;
        var mode = s.Game.State.Difficulty;
        var ask = string.IsNullOrWhiteSpace(askSideId) ? null : askSideId;
        // An asked entry always queues; so does one whose asked side was to be found and was not (B20 #78: queue).
        if (mode != Difficulty.FullyAuto || s.Runner == null || ask != null || queue)
        {
            if (mode != Difficulty.FullyAuto && trigger is "start" or "schedule") units = Applicable(f, units);   // a schedule formula runs as a start entry (spec #62)
            if (units.Count == 0) return false;   // every unit refused: the entry counts as done
            var groups = Groups(f, units);
            var run = new PendingRun(Guid.NewGuid().ToString("N"), f.Id, f.Name, trigger,
                units.Select((u, i) => new PendingUnit(u.PieceId, u.Label, u.Moved, false) { Group = groups?[i] }).ToList(), false) { AskSideId = ask, Then = then, RowId = then == null ? null : rowId };
            Exec(new QueueRuns(new[] { run }));
            queued.Add(run);
            return true;
        }

        var none = new Dictionary<string, string>();
        var noRolls = new Dictionary<string, IReadOnlyList<int>>();
        var appliedCount = 0;
        var removed = 0;
        var needInput = new List<(Unit U, string? Group)>();
        var g = s.Game;
        var state = g.State;
        // Roll groups (B4): one roll per hex and side; the group's first applied unit draws it and the others reuse it (logged once).
        var groupOf = Groups(f, units);
        var groupDice = new Dictionary<string, Dictionary<string, IReadOnlyList<int>>>(StringComparer.Ordinal);
        // One pass (spec #31): the units share one side map and one aggregate state, and the entry raises Changed once; each unit reads the
        // writes of the units before it. A unit whose commands add, remove or move a piece or change a trait state drops the pass's side map
        // and aggregate state (AfterApply), so the next unit sees the change. A placed piece never joins this entry's units (the list is fixed).
        using (g.DeferChanged())
        {
            using (s.Runner.BeginPass(state))
                for (var i = 0; i < units.Count; i++)
                {
                    var u = units[i];
                    var group = groupOf?[i];
                    if (u.PieceId != null && !g.State.Pieces.ContainsKey(u.PieceId)) { removed++; continue; }   // removed by an earlier unit: skipped, no line
                    var shared = group != null && groupDice.TryGetValue(group, out var drawn) ? drawn : null;
                    var trace = s.Runner.Run(state, new RunRequest(f.Id, u.PieceId, none, none, noRolls, u.Moved, true) { SharedRolls = shared });
                    if (trace.Error != null) { Calc($"{f.Name}: {u.Label}: {trace.Error}", u.PieceId, f.Id, error: true); continue; }   // hidden like its working
                    if (trace.Result == null || NeedsInputOnAnyView(f, u, trace)) { needInput.Add((u, group)); continue; }
                    var executed = FormulaApply.Execute(s, s.Runner.Commands(trace, null, "auto", u.Label, Stamp()), Exec);
                    LogWorking(trace, u.Label, "auto");
                    s.Runner.AfterApply(executed);
                    appliedCount++;
                    applied?.Add(u);
                    // Only dice that were logged (an applied unit's) become the group's; per key the first wins.
                    if (group != null && Drawn(trace) is { } own)
                    {
                        if (!groupDice.TryGetValue(group, out var keep)) groupDice[group] = keep = new(StringComparer.Ordinal);
                        foreach (var (key, dice) in own) keep.TryAdd(key, dice);
                    }
                }
            if (units.Count > 1)
                Calc(removed > 0 ? $"{f.Name}: {units.Count} units, {appliedCount} applied, {removed} removed" : $"{f.Name}: {units.Count} units, {appliedCount} applied",
                    formulaId: LogKind.NoWorking);
        }
        if (needInput.Count > 0)
        {
            // The units left waiting keep their groups and the dice their groups already drew here.
            var kept = needInput.Where(x => x.Group != null && groupDice.ContainsKey(x.Group)).Select(x => x.Group!).Distinct()
                .ToDictionary(k => k, k => (IReadOnlyDictionary<string, IReadOnlyList<int>>)groupDice[k], StringComparer.Ordinal);
            var run = new PendingRun(Guid.NewGuid().ToString("N"), f.Id, f.Name, trigger,
                needInput.Select(x => new PendingUnit(x.U.PieceId, x.U.Label, x.U.Moved, false) { Group = x.Group }).ToList(), true)
                { GroupRolls = kept.Count == 0 ? null : kept, Then = then, RowId = then == null ? null : rowId };
            Exec(new QueueRuns(new[] { run }));
            queued.Add(run);
            return true;
        }
        return false;
    }
}
