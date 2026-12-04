using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Rules.Tables;
using Quartermaster.Vassal;
using AstExpr = Quartermaster.Rules.Expr.Expr;

namespace Quartermaster.Core;

public sealed record TableCell(string TableId, int Row, int Col);

/// <param name="Skipped">The binding's "Only when" condition is false: it is not used in this run.</param>
/// <param name="Waiting">Neither filled, missing nor skipped: its "Only when" condition (or the precondition, for a roll) is not decided yet.</param>
public sealed record VariableState(string Variable, Value? Value, bool Auto, bool Overridden, string? MissingReason,
    string? Source = null, TableCell? Cell = null, bool Skipped = false, bool Waiting = false);

public sealed record OutputPreview(string Key, string PropertyId, string PropertyName, double Before, double After)
{
    /// <summary>The output's target (Unit, Global, Holder or Piece).</summary>
    public OutputTarget Target { get; init; }
    /// <summary>Target Piece: the target piece's side (side map of the run's state; null = a piece of no side). Null otherwise.</summary>
    public string? SideId { get; init; }
    /// <summary>This output's working part ("Strength 7 − 2 = 5"); a Piece output's log line is "{formula}: {part}".</summary>
    public string? Part { get; init; }
    /// <summary>Target Piece: the target's name as its binding names it for the requester ("Unknown piece" for a masked pick).</summary>
    public string? Subject { get; init; }
    /// <summary>Target Piece: the target's real name (the subject of its log line, which only the target's side reads in full).</summary>
    internal string? TargetName { get; init; }
    /// <summary>The value key a keyed property's write goes to (B6: the output's key, normalised); null for an unkeyed property.</summary>
    public string? ValueKey { get; init; }
    /// <summary>B9 #55: the Draw variable whose drawn counter this output acts on (one preview per drawn counter); null otherwise.</summary>
    public string? Draw { get; init; }
}

/// <summary>
/// B9 #55: what a Draw binding drew in a run: the counters with at least one member drawn, in pool order (piece id), and how many of each.
/// Never shown before Apply; the commands log one line per counter, stamped with its side.
/// </summary>
public sealed record DrawPreview(string Variable, IReadOnlyList<(string PieceId, int Count)> Drawn)
{
    /// <summary>The drawn counters' real names and sides (same order as <see cref="Drawn"/>), for their log lines.</summary>
    internal IReadOnlyList<(string Name, string? SideId)> Lines { get; init; } = Array.Empty<(string, string?)>();
}

/// <summary>
/// B7 #47: what a Reveal output shows once its run is applied. Never shown before Apply: no box, verdict or working carries it; the commands
/// log it (<see cref="FormulaRunner.Commands"/>), drawing the window then.
/// </summary>
/// <param name="Subject">The run piece's name (Unit), the picked piece's name as the requester sees it (Piece; a masked pick reads
/// "Unknown piece"), the holder's name (Holder) or "Global" (Global).</param>
/// <param name="PropertyId">The revealed property.</param>
/// <param name="Value">The value read at the run, after the run's earlier writes to the same ledger key and property; null when unknown (a
/// player view lacking it, or a computed value that cannot be worked out), so no line is logged.</param>
/// <param name="Margin">The width of the revealed range, 0 to 1000; 0 shows the exact value.</param>
public sealed record RevealPreview(string Subject, string PropertyId, double? Value, int Margin)
{
    /// <summary>B22 #112: the value the owner stated (checked at the run): the line shows it, or with <see cref="StatedTo"/> the stated
    /// window, and no die is drawn. Null = the engine's random window.</summary>
    public double? Stated { get; init; }
    /// <summary>B22 #112: the high end of the stated window (null: a stated value).</summary>
    public double? StatedTo { get; init; }
}

/// <summary>B19 #104: a Roll binding of a formula with PrivateRolls that its "Only when" skipped: logged as a die not rolled at
/// <paramref name="Position"/> (the number of the run's rolled dice before it), so another side's redacted view reads as if it were rolled.</summary>
/// <param name="Count">The binding's fixed dice count; 0 when it has a count expression (never evaluated for a skipped die).</param>
/// <param name="Key">The binding's variable (its group key, <see cref="RollGroups.GroupKey"/>).</param>
/// <param name="ForGroup">A die of a formula rolled once per group (<see cref="FormulaDef.GroupRoll"/>) with a fixed count: the run draws it
/// for its group all the same (<see cref="Results"/>), so the group logs one line for the key whichever way each unit goes.</param>
/// <param name="Results">The dice drawn for the group (<paramref name="ForGroup"/>, once the run has a result); null otherwise.</param>
public sealed record SkippedRoll(int Position, string Purpose, int Count, int Sides, string? Key = null, bool ForGroup = false,
    IReadOnlyList<int>? Results = null);

public sealed record FormulaTrace(FormulaDef Formula, IReadOnlyList<VariableState> Variables, Value? Result, string Working,
    IReadOnlyList<OutputPreview> Outputs, string? Error, IReadOnlyList<DiceEntry> Rolls,
    IReadOnlyDictionary<string, IReadOnlyList<int>> RollsByKey, string? PieceId = null, bool Refused = false)
{
    /// <summary>The working before the output parts ("{text} = {result}"), so the acting side's lines can leave out Piece parts. Null = a
    /// trace not made by the runner (its <see cref="Working"/> is used as it is).</summary>
    internal string? Calc { get; init; }

    /// <summary>The run's effects (place, remove, layer and mask changes) in command order: Place, layer/mask changes in output order, then
    /// removals in output order. Empty for a run with none.</summary>
    public IReadOnlyList<PieceEffect> Effects { get; init; } = Array.Empty<PieceEffect>();

    /// <summary>The keys this run took from <see cref="RunRequest.SharedRolls"/> (B4), in the order read: in <see cref="RollsByKey"/> but not in
    /// <see cref="Rolls"/>, so the run logs no dice for them (the group's first run did). Empty when none.</summary>
    public IReadOnlyList<string> SharedRollKeys { get; init; } = Array.Empty<string>();

    /// <summary>The sides of every key in <see cref="RollsByKey"/> (rolled, pinned, typed or shared), so a group's dice can be matched on
    /// sides as well as count (<see cref="RollGroups.GroupKey"/>). Empty for a trace not made by the runner.</summary>
    public IReadOnlyDictionary<string, int> RollSides { get; init; } = new Dictionary<string, int>();

    /// <summary>B7 #47: the run's Reveal outputs in output order. Their values are logged only by <see cref="FormulaRunner.Commands"/>, never
    /// previewed (a Reveal adds no <see cref="OutputPreview"/>; its working part is "reveal {Prop}"). Empty for a run with none.</summary>
    public IReadOnlyList<RevealPreview> Reveals { get; init; } = Array.Empty<RevealPreview>();

    /// <summary>B9 #55: the draw dice of this run (key "draw:{Var}#{i}" → one die): drawn, pinned or given by <see cref="RunRequest.Dice"/>.
    /// Not in <see cref="Rolls"/>, <see cref="RollsByKey"/> or <see cref="RollSides"/>, so count(), dice() and the dice log never see them.
    /// Kept on a failed or waiting run too, so pinning them draws the same counters again. Empty when none.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> DrawRolls { get; init; } = new Dictionary<string, IReadOnlyList<int>>();

    /// <summary>B9 #55: what each Draw binding of the run drew (binding order). Empty for a run with none.</summary>
    public IReadOnlyList<DrawPreview> Draws { get; init; } = Array.Empty<DrawPreview>();

    /// <summary>B11: the sides (pack order) whose alliance sees every piece aggregate of the formula on the run's state
    /// (<see cref="AggregateVisibility.SeenBy"/>), worked out at the end of a run with a result on a full state. Null on a player view, for
    /// a run that failed or waits, and when no side qualifies or none needs it (no aggregate hidden today, solo, every player sees
    /// everything). <see cref="FormulaRunner.Commands"/> copies it as <c>SeenBy</c> onto the run's own ledger lines and its working line.</summary>
    public IReadOnlyList<string>? AggregateSeenBy { get; init; }

    /// <summary>B21 #96: the run's key (<c>FormulaDef.RunKey</c> worked out on the run, as <c>runs()</c> compares it); null when the formula has
    /// none, or on a player view that may not work it out. <see cref="FormulaRunner.Commands"/> stamps it with the applied run.</summary>
    public string? RunKey { get; init; }

    /// <summary>B21 fix I1: the run's stamp records its phase id and segment (the pack reads them, <see cref="RunPeriods.UsesPhaseStamps"/>).</summary>
    public bool StampPhase { get; init; }

    /// <summary>B17 #82: the working parts of the effects whose own condition was false (<c>{action} {target}: skipped</c>, output order),
    /// at the end of the acting side's working. Empty when none.</summary>
    public IReadOnlyList<string> SkippedParts { get; init; } = Array.Empty<string>();

    /// <summary>B19 #104: the dice of a secret roll (the formula has PrivateRolls) that their "Only when" skipped, each at its place among
    /// <see cref="Rolls"/>; <see cref="FormulaRunner.Commands"/> logs each as a die not rolled. Empty when none.</summary>
    public IReadOnlyList<SkippedRoll> SkippedRolls { get; init; } = Array.Empty<SkippedRoll>();
}

/// <param name="Dice">Rolls a key's dice when no matching pin is in <paramref name="FixedRolls"/> (key, count, sides); null = the runner's
/// roller. The online host uses it so every die of a guest's run is pinned per dice configuration.</param>
/// <param name="PickSides">The chooser's sides: a Piece binding's typed label is resolved among the candidates of their view
/// (<see cref="PieceChoices"/>) and an Input's choices filter is judged on that view (B7), so the accepted values are exactly the chooser's
/// listed ones. A holder picker's typed label (B9 #13b, <see cref="HolderChoices"/>) is resolved among the listed holders whose current
/// owner is no side or one of these sides (no view is built for it). The requesting guest's held set on the host, the viewer's in hot-seat;
/// null = the run's own state (solo, hook runs, the host's own full-state runs, a run on a player view state, whose own sides choose a
/// holder). The view is built at most once per run, and only when it is needed.</param>
public sealed record RunRequest(string FormulaId, string? PieceId, IReadOnlyDictionary<string, string> Typed,
    IReadOnlyDictionary<string, string> Overrides, IReadOnlyDictionary<string, IReadOnlyList<int>> FixedRolls, double? Moved = null, bool UseAutoValues = false,
    Func<string, int, int, IReadOnlyList<int>>? Dice = null, IReadOnlySet<string>? PickSides = null)
{
    /// <summary>A group's dice already drawn (group key → dice, <see cref="RollGroups.GroupKey"/>: an inline key carries its sides; B4
    /// <see cref="FormulaDef.GroupRoll"/>): a key whose sides and dice count match and whose dice are within the sides is used before pins and the roller, and is not logged by this run (<see cref="FormulaTrace.SharedRollKeys"/>).
    /// A typed roll still wins. Null = none.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>>? SharedRolls { get; init; }

    /// <summary>B7: Input variables that take their auto value when nothing is typed, even without <see cref="UseAutoValues"/> (an Input
    /// whose value is hidden from the viewer: the viewer cannot type it, so the engine reads it). Null = none.</summary>
    public IReadOnlySet<string>? AutoInputs { get; init; }

    /// <summary>B7: a run for what a masked viewer is shown, never applied: a false precondition does not refuse it (a precondition over
    /// data hidden from the viewer is the host's to decide at Apply).</summary>
    public bool IgnorePrecondition { get; init; }

    /// <summary>B7: variables resolved as if their "Only when" held (host guards over hidden data: their typed value is validated the same
    /// way whatever the guard says). For a shown run only, never applied. Null = none.</summary>
    public IReadOnlySet<string>? ForceWhen { get; init; }

    /// <summary>B16 #100: bindings whose "Only when" reads data hidden from the viewer of this run: when skipped they never make an Input they
    /// read "not used" (the Input stays asked), so whether a box is asked never tells whether a hidden condition holds. Null = none.</summary>
    public IReadOnlySet<string>? UndecidedWhen { get; init; }

    /// <summary>B9 #55: a run for what a viewer is shown before Apply, never applied: the Draw bindings draw as usual (their dice are kept in
    /// <see cref="FormulaTrace.DrawRolls"/>), but no output on the drawn counters is evaluated, so nothing of the run (its values, errors,
    /// Apply state) follows which counters were drawn.</summary>
    public bool SkipDrawOutputs { get; init; }

    /// <summary>B7: the side answering this run (an ask run's or a sealed run's <see cref="PendingRun.AskSideId"/>): <c>askside()</c> reads
    /// its name (the id when the name is blank). Null = no side answers (<c>askside()</c> is <c>""</c>).</summary>
    public string? AskSideId { get; init; }

    /// <summary>B22 #106: a player view of the run's state for <see cref="PickSides"/> that the caller already built (the formula dialog's
    /// cached list view): used as the chooser's view instead of building one. It must be <see cref="PlayerView.For"/> of the same state for
    /// the same sides; ignored without PickSides or on a player view. Never saved or sent.</summary>
    public GameState? ChooserState { get; init; }
}

/// <summary>Binds a formula's variables to game data, evaluates it and previews/produces the ledger commands. Run never throws.</summary>
public sealed class FormulaRunner(RulesPack pack, ModuleModel model, Func<int, int, IReadOnlyList<int>> roller)
{
    private const string NeedsUnit = "This formula needs a unit";
    private const string HiddenText = "Hidden from this player";
    private readonly RulesPack _pack = pack;
    public RulesPack Pack => _pack;
    private readonly ModuleModel _model = model;
    public ModuleModel Model => _model;
    private readonly Func<int, int, IReadOnlyList<int>> _roller = roller;

    /// <summary>A variable that cannot be filled yet (not an error).</summary>
    private sealed class Missing(string reason) : Exception(reason);

    /// <summary>A roll attempted while evaluating the precondition.</summary>
    private sealed class RollsForbidden() : Exception("Rolls are not allowed here");

    /// <summary>A variable that waits on another (an "Only when" not yet known, or a roll held until the precondition is decided).</summary>
    private sealed class Waits() : Exception("Waiting");

    /// <summary>
    /// The parsed expressions of each formula record (text, precondition, output sources, binding expressions), keyed by source text: a value
    /// is an <see cref="AstExpr"/> or the <see cref="ParseError"/> it gave. Records are replaced on edit, so an edited formula parses again.
    /// </summary>
    private static readonly ConditionalWeakTable<FormulaDef, ConcurrentDictionary<string, object>> ParseCache = new();

    /// <summary>How many expressions the runner parsed on this thread (cache misses; tests read it).</summary>
    [ThreadStatic] internal static int Parses;

    /// <summary>The parsed <paramref name="text"/> of <paramref name="f"/>, parsed once per record; throws the <see cref="ParseError"/> it gives.</summary>
    private static AstExpr Parse(FormulaDef f, string text)
    {
        var map = ParseCache.GetValue(f, _ => new ConcurrentDictionary<string, object>(StringComparer.Ordinal));
        if (!map.TryGetValue(text, out var hit))
        {
            Parses++;
            try { hit = Parser.Parse(text); }
            catch (ParseError pe) { hit = pe; }
            hit = map.GetOrAdd(text, hit);
        }
        return hit is ParseError err ? throw new ParseError(err.Position, err.Detail) : (AstExpr)hit;
    }

    private Pass? _pass;

    /// <summary>Makes the id of a piece a Place output adds, when the trace is made (so previews and the placed piece's ledger keys agree).</summary>
    public Func<string> NewPieceId { get; set; } = () => "p:" + Guid.NewGuid().ToString("N");

    /// <summary>How many times an open pass dropped its side map and aggregate state after piece commands (tests read it).</summary>
    [ThreadStatic] internal static int PassRefreshes;


    /// <summary>The pass open on this thread for <paramref name="s"/> (<see cref="BeginPass"/>), else null.</summary>
    private Pass? PassFor(GameState s) =>
        _pass is { } p && ReferenceEquals(p.State, s) && p.Thread == Environment.CurrentManagedThreadId ? p : null;

    /// <summary>
    /// Opens a pass over <paramref name="s"/> (spec #31): until disposed, runs on that same state instance, on this thread, share one side map
    /// and one aggregate state (compiled filters, hex and map indexes) instead of building them per run. Values are always read live, so a
    /// unit sees the ledger writes of the units before it. Invariant: the commands of a run executed while a pass is open must be followed by
    /// <see cref="AfterApply(IReadOnlyList{GameCommand})"/>, which drops the side map and aggregate state when any of them adds, removes or
    /// moves a piece or changes a trait state (a Place, Remove, SetLayer or SetMask output), so later units see the change. Ledger writes,
    /// rolls and log lines keep them. A nested call on the same state joins the open pass; on another state, or another thread, it opens nothing.
    /// B9: the aggregate state's <c>AggregateFilters.HolderSides</c> is a memo of the holders' owners for that one state, kept across ledger
    /// writes; it is read only on a player view, and every pass today is opened on the full state.
    /// </summary>
    public IDisposable BeginPass(GameState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (_pass is { } open)
        {
            if (!ReferenceEquals(open.State, s) || open.Thread != Environment.CurrentManagedThreadId) return new PassScope(this, null);
            open.Depth++;
            return new PassScope(this, open);
        }
        var pass = new Pass(this, s);
        _pass = pass;
        return new PassScope(this, pass);
    }

    /// <summary>Called after a unit's commands were executed inside a pass: drops any value the pass memoised. No value is memoised today
    /// (filters, the side map and aggregates read the state live), so it keeps the contract for later caches.</summary>
    public void AfterApply()
    {
        if (_pass is { } p && p.Thread == Environment.CurrentManagedThreadId) p.AfterApply();
    }

    /// <summary>
    /// Called after a unit's commands were executed inside a pass, with those commands. When any adds, removes or moves a piece or changes a
    /// trait state (<see cref="AddPiece"/>, <see cref="RemovePiece"/>, <see cref="MovePieces"/>, <see cref="SetTraitState"/>), the open pass
    /// drops its side map and aggregate state (hex and map indexes, compiled filters); the next run rebuilds them. Ledger-only commands keep them.
    /// </summary>
    public void AfterApply(IReadOnlyList<GameCommand> executed)
    {
        if (_pass is not { } p || p.Thread != Environment.CurrentManagedThreadId) return;
        p.AfterApply();
        if (executed != null && executed.Any(c => c is AddPiece or RemovePiece or MovePieces or SetTraitState)) p.Refresh();
    }

    private sealed class Pass(FormulaRunner owner, GameState state)
    {
        public GameState State => state;
        public int Thread { get; } = Environment.CurrentManagedThreadId;
        public int Depth = 1;
        public Lazy<Func<PieceInstance, string?>> Sides { get; private set; } = PieceFilter.SideMap(state, owner._pack);
        private AggregateFilters? _filters;
        public AggregateFilters Filters => _filters ??= new(state, owner._pack, owner._model) { SharedSides = Sides };
        public void AfterApply() { }

        /// <summary>Drops the side map and the aggregate state (a piece was added, removed, moved or changed its trait states).</summary>
        public void Refresh()
        {
            Sides = PieceFilter.SideMap(state, owner._pack);
            _filters = null;
            PassRefreshes++;
        }
    }

    private sealed class PassScope(FormulaRunner owner, Pass? pass) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            if (_done || pass == null) return;
            _done = true;
            if (--pass.Depth == 0 && ReferenceEquals(owner._pass, pass)) owner._pass = null;
        }
    }

    public FormulaTrace Run(GameState s, RunRequest r)
    {
        var formula = _pack.ById<FormulaDef>(r.FormulaId);
        if (formula == null) return Fail(new FormulaDef { Id = r.FormulaId }, "Formula not found");
        var produced = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        var shared = new List<string>();
        var sides = new Dictionary<string, int>(StringComparer.Ordinal);
        var drawn = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        var skipped = new List<SkippedRoll>();
        FormulaTrace t;
        try
        {
            t = RunCore(s, r, formula, produced, shared, sides, drawn, skipped);
            if (r.PieceId != null && s.Pieces.ContainsKey(r.PieceId)) t = t with { PieceId = r.PieceId };
        }
        catch (Exception ex)
        {
            t = Fail(formula, ex is EvalError or ParseError ? ex.Message : "Could not run formula: " + ex.Message, produced);
        }
        if (sides.Count > 0) t = t with { RollSides = new Dictionary<string, int>(sides, StringComparer.Ordinal) };
        if (drawn.Count > 0) t = t with { DrawRolls = new Dictionary<string, IReadOnlyList<int>>(drawn, StringComparer.Ordinal) };
        if (skipped.Count > 0) t = t with { SkippedRolls = skipped.Select(x => GroupDraw(x, r, t)).ToArray() };
        if (!s.IsPlayerView && t.Result != null && t.Error == null && SeenBy(s, formula, t.PieceId) is { } seenBy) t = t with { AggregateSeenBy = seenBy };
        return shared.Count == 0 ? t : t with { SharedRollKeys = shared.ToArray() };
    }

    /// <summary>B19 #104 fix: draws the dice of a skipped group die (<see cref="SkippedRoll.ForGroup"/>) once the run has a result: its pin
    /// when it matches, else the request's dice source, else the roller (as <c>RollKey</c> would).</summary>
    private SkippedRoll GroupDraw(SkippedRoll x, RunRequest r, FormulaTrace t)
    {
        if (!x.ForGroup || x.Key == null || t.Result == null || t.Error != null) return x;
        var n = x.Count;
        IReadOnlyList<int> dice = r.FixedRolls.TryGetValue(x.Key, out var pin) && pin != null && pin.Count == n && pin.All(d => d >= 1 && d <= x.Sides)
            ? pin
            : r.Dice?.Invoke(x.Key, n, x.Sides) ?? _roller(n, x.Sides);
        return x with { Results = dice.ToArray() };
    }

    /// <summary>B11: <see cref="FormulaTrace.AggregateSeenBy"/> of a run on a full state, one verdict cache per run (sharing a pass's
    /// indexes, <see cref="BeginPass"/>). Fails closed: any error gives null (the working stays hidden as before B11).</summary>
    private IReadOnlyList<string>? SeenBy(GameState s, FormulaDef formula, string? pieceId)
    {
        try
        {
            if (s.Players is not { Count: > 0 }) return null;   // solo: nothing is hidden, no aggregate is parsed
            if (FormulaVariables.AggregateReads(formula).Count == 0) return null;   // no aggregate: no cache is built (T2 review M3)
            var self = pieceId != null && s.Pieces.TryGetValue(pieceId, out var p) ? p : null;
            // B19 #88: outside a pass, the state's shared cache, so the runs of a dialog on an unchanged state share their passes
            var cache = PassFor(s) is { } pass ? new AggregateVisibility.Cache(pass.Filters) : AggregateVisibility.Shared(s, _pack, _model);
            return AggregateVisibility.SeenBy(s, _pack, _model, formula, self, cache);
        }
        catch (Exception) { return null; }
    }

    private static FormulaTrace Fail(FormulaDef f, string error, IReadOnlyDictionary<string, IReadOnlyList<int>>? produced = null) =>
        new(f, Array.Empty<VariableState>(), null, "", Array.Empty<OutputPreview>(), error, Array.Empty<DiceEntry>(),
            produced == null ? new Dictionary<string, IReadOnlyList<int>>() : new Dictionary<string, IReadOnlyList<int>>(produced));

    private FormulaTrace RunCore(GameState s, RunRequest r, FormulaDef formula, Dictionary<string, IReadOnlyList<int>> produced, List<string> shared,
        Dictionary<string, int> sides, Dictionary<string, IReadOnlyList<int>> drawRolls, List<SkippedRoll> skippedRolls)
    {
        AstExpr expr;
        try { expr = Parse(formula, formula.Text ?? ""); }
        catch (ParseError pe) { return Fail(formula, pe.Message, produced); }

        var piece = r.PieceId != null && s.Pieces.TryGetValue(r.PieceId, out var pi) ? pi : null;
        var run = new RunScope(this, s, r, formula, piece, produced, shared, sides, drawRolls, skippedRolls);

        // A Piece-target output names the Piece binding whose pick it acts on (or, B9 #55, the Draw binding whose drawn counters it acts on
        // one by one); without one it can never run.
        var pieceVars = new List<string>();
        var drawVars = new List<string>();
        for (var oi = 0; oi < formula.Outputs.Count; oi++)
        {
            var o = formula.Outputs[oi];
            if (o.Target != OutputTarget.Piece) continue;
            var pb = string.IsNullOrWhiteSpace(o.PieceVariable) ? null : formula.Bindings.FirstOrDefault(x => x.Variable == o.PieceVariable);
            if (pb is not { Kind: BindingKind.Piece or BindingKind.Draw }) throw new EvalError("An output refers to a deleted Piece variable");
            if (pb.Kind == BindingKind.Draw)
            {
                // an old pack edited by hand (the validator not run): the validator's text
                if (o.Action is OutputAction.Place or OutputAction.Reveal)
                    throw new EvalError($"Formula \"{formula.Name}\": output {oi + 1}: {o.Action} cannot act on the counters of draw \"{pb.Variable}\"");
                if (!drawVars.Contains(pb.Variable)) drawVars.Add(pb.Variable);
            }
            else if (!pieceVars.Contains(pb.Variable)) pieceVars.Add(pb.Variable);
        }
        // B9 #13b: a Holder output may name the holder picker whose chosen holder it writes (or reveals), in place of a fixed holder.
        var holderVars = new List<string>();
        foreach (var o in formula.Outputs)
        {
            if (string.IsNullOrWhiteSpace(o.HolderVariable)) continue;
            if (o.Target != OutputTarget.Holder || !HolderChoices.IsPicker(formula.Bindings.FirstOrDefault(x => x.Variable == o.HolderVariable)))
                throw new EvalError("An output refers to a deleted Holder variable");
            if (!holderVars.Contains(o.HolderVariable)) holderVars.Add(o.HolderVariable);
        }

        AstExpr? pre = string.IsNullOrWhiteSpace(formula.Precondition) ? null : Parse(formula, formula.Precondition);

        // Variables of the text, then of the precondition, then of the outputs' value and pick-by expressions, then any used only inside
        // Table binding row/column expressions, "Only when" conditions or Roll binding dice count expressions.
        var names = new List<string>(Parser.Variables(expr));
        if (pre != null) foreach (var v in Parser.Variables(pre)) if (!names.Contains(v)) names.Add(v);
        foreach (var src in FormulaVariables.OutputSources(formula))
            foreach (var v in Parser.Variables(Parse(formula, src))) if (!names.Contains(v)) names.Add(v);
        foreach (var v in pieceVars) if (!names.Contains(v)) names.Add(v);   // an output's target is asked even when nothing reads its value
        foreach (var v in drawVars) if (!names.Contains(v)) names.Add(v);    // a draw an output acts on is drawn even when nothing reads k
        foreach (var v in holderVars) if (!names.Contains(v)) names.Add(v);
        var direct = names.Count;   // B16 #100: the names read directly (text, precondition, outputs); the rest feed other bindings
        // B16 #100: for each name fed by other bindings, the bindings reading it other than through an "Only when" (null: read by a condition)
        var readers = new Dictionary<string, List<string>?>(StringComparer.Ordinal);
        for (var i = 0; i < names.Count; i++)
        {
            var b = formula.Bindings.FirstOrDefault(x => x.Variable == names[i]);
            if (b == null) continue;
            var srcs = b.Kind switch
            {
                BindingKind.Table => new[] { (b.RowExpr, false), (b.ColExpr, false), (b.When, true) },
                BindingKind.Roll => new[] { (b.When, true), (b.DiceCountExpr, false) },
                BindingKind.Draw => new[] { (b.When, true), (b.DrawCount, false) },
                _ => new[] { (b.When, true) },
            };
            foreach (var (src, viaWhen) in srcs)
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                foreach (var v in Parser.Variables(Parse(formula, src)))
                {
                    if (v == b.Variable) continue;
                    if (!names.Contains(v)) names.Add(v);
                    if (viaWhen) readers[v] = null;
                    else if (!readers.TryGetValue(v, out var list)) readers[v] = new List<string> { b.Variable };
                    else list?.Add(b.Variable);
                }
            }
            // B16 #80: a binding reading another's pick: that pick is asked
            if (FormulaVariables.SharedPickSource(b) is { } pick && pick != b.Variable && !names.Contains(pick)) names.Add(pick);
        }

        // The precondition runs before the text's variables are resolved and never rolls; unknown (an input not filled) waits.
        var prePending = false;
        if (pre != null)
        {
            bool? ok;
            try { ok = run.Condition(pre, rolls: false); }
            catch (RollsForbidden) { throw new EvalError($"The precondition of {formula.Name} cannot roll dice"); }
            if (ok == false && !r.IgnorePrecondition)
            {
                var seen = names.Select(run.Cached).OfType<VariableState>().ToList();
                return new(formula, seen, null, "", Array.Empty<OutputPreview>(), formula.RefusalMessage ?? $"{formula.Name} cannot be run now",
                    run.Rolls, run.RollsByKey, Refused: true);
            }
            prePending = ok == null;
            if (prePending) run.HoldRolls();   // nothing is rolled for the text until the precondition is decided
        }

        // B16 #100: an Input fed only by other bindings' row, column or count expressions is resolved last, and is "not used" (skipped)
        // when every one of those readers is skipped (and none is a guard the viewer cannot decide, RunRequest.UndecidedWhen).
        var deferred = new List<(string Name, List<string> By)>();
        for (var i = direct; i < names.Count; i++)
            if (readers.GetValueOrDefault(names[i]) is { Count: > 0 } by
                && formula.Bindings.FirstOrDefault(x => x.Variable == names[i]) is { Kind: BindingKind.Input })
                deferred.Add((names[i], by));
        foreach (var n in names)
            if (!deferred.Exists(d => d.Name == n)) run.Resolve(n);
        // First every deferred Input that is still needed (its auto value may read another deferred Input), then the rest are "not used".
        bool Unused((string Name, List<string> By) d) => d.By.All(x => run.Cached(x) is { Skipped: true } && r.UndecidedWhen?.Contains(x) != true);
        foreach (var d in deferred)
            if (run.Cached(d.Name) == null && !Unused(d)) run.Resolve(d.Name);
        foreach (var d in deferred)
            if (run.Cached(d.Name) == null) run.NotUsed(d.Name);   // not read by anything resolved (an auto value, a lookup) either
        var states = names.Select(run.Resolve).ToList();
        var rolls = run.Rolls;

        var needsUnit = formula.Bindings.Any(b => b.Kind == BindingKind.Unit)
            || formula.Outputs.Any(o => o.Target == OutputTarget.Unit);
        if (needsUnit && piece == null)
            return new(formula, states, null, "", Array.Empty<OutputPreview>(), NeedsUnit, rolls, run.RollsByKey);

        if (prePending || run.Waiting || states.Any(x => x.MissingReason != null))
            return new(formula, states, null, "", Array.Empty<OutputPreview>(), null, rolls, run.RollsByKey);

        // The pieces the Piece outputs act on. A target that cannot be resolved, or (on a player view) is a masked placeholder, leaves its
        // binding missing: the run waits, as for the binding itself.
        FormulaTrace Unresolved(string variable, string reason) =>
            new(formula, states.Select(x => x.Variable == variable ? x with { Value = null, MissingReason = reason } : x).ToList(), null, "",
                Array.Empty<OutputPreview>(), null, rolls, run.RollsByKey);
        var targets = new Dictionary<string, (PieceInstance Piece, string Name)>(StringComparer.Ordinal);
        foreach (var v in pieceVars)
        {
            if (states.First(x => x.Variable == v).Skipped) continue;   // "Only when" false: not asked; the outputs naming it do nothing
            try { targets[v] = run.Pick(formula.Bindings.First(x => x.Variable == v)); }
            catch (Missing m) { return Unresolved(v, m.Message); }
            if (s.IsPlayerView && PlayerView.IsPlaceholder(targets[v].Piece)) return Unresolved(v, HiddenText);
        }
        // The holders the Holder-variable outputs act on (the picker's own pick, shared with its binding: one list per run).
        var holderTargets = new Dictionary<string, HolderChoice>(StringComparer.Ordinal);
        foreach (var v in holderVars)
        {
            if (states.First(x => x.Variable == v).Skipped) continue;   // "Only when" false: the outputs naming it do nothing
            try { holderTargets[v] = run.PickHolder(formula.Bindings.First(x => x.Variable == v)); }
            catch (Missing m) { return Unresolved(v, m.Message); }
        }
        // B9 #55: the counters each Draw binding drew (pool order), each with its share; a skipped draw's outputs do nothing.
        var drawTargets = new Dictionary<string, IReadOnlyList<(PieceInstance Piece, int Count)>>(StringComparer.Ordinal);
        foreach (var v in drawVars)
            if (!states.First(x => x.Variable == v).Skipped && run.DrawnOf(v) is { } dl) drawTargets[v] = dl;
        bool IsDraw(FormulaOutput o) => o.Target == OutputTarget.Piece && o.PieceVariable != null && drawVars.Contains(o.PieceVariable);

        var result = Evaluator.Evaluate(expr, new RunContext(run));
        var working = WorkingLine.Render(expr, formula.Text ?? "", n => run.Cached(n)?.Value, run.Label, n => run.Cached(n)?.Skipped == true)
            + " = " + result.Display();

        var outputs = new List<OutputPreview>();
        var parts = new List<string>();
        var calc = working;
        string OutputError(int oi, string detail) => $"Formula \"{formula.Name}\": output {oi + 1}{detail}";

        // An output acting on a Piece binding skipped by its "Only when" condition does nothing (no write, no effect, no part); so do the
        // Placed outputs of a Place skipped that way.
        var placeSkipped = false;
        // B17 #82: an effect output's own condition, over the variables and result(); false skips the effect. The skipped parts go to the
        // end of the acting side's working (no line of their own, for no side), and a skipped effect's value is never worked out.
        var skippedParts = new List<string>();
        bool Skips(FormulaOutput o)
        {
            if (o.Action == OutputAction.Write || string.IsNullOrWhiteSpace(o.When)) return false;
            run.OutputResult = result;
            try { return !Evaluator.Evaluate(Parse(formula, o.When!), new RunContext(run)).IsTruthy; }
            finally { run.OutputResult = null; }
        }
        bool SkippedTarget(FormulaOutput o) => (o.Target == OutputTarget.Piece && o.PieceVariable != null && !targets.ContainsKey(o.PieceVariable) && !IsDraw(o))
            || (o.Target == OutputTarget.Holder && !string.IsNullOrWhiteSpace(o.HolderVariable) && !holderTargets.ContainsKey(o.HolderVariable))
            || (o.Target == OutputTarget.Placed && placeSkipped);

        // The placed piece first, so a Placed output listed before its Place still acts on it. At most one Place per formula.
        Placed? placed = null;
        PieceEffect? place = null;
        for (var oi = 0; oi < formula.Outputs.Count; oi++)
        {
            var o = formula.Outputs[oi];
            if (o.Action != OutputAction.Place) continue;
            if (SkippedTarget(o)) { placeSkipped = true; continue; }
            if (Skips(o))
            {
                placeSkipped = true;   // the outputs on the placed counter do nothing either
                var st = (o.Slot ?? "").Trim();
                var entry = st.Length == 0 ? null : _model.SlotByPath(st) ?? _model.SlotByGpid(st);
                skippedParts.Add($"place {entry?.EntryName ?? st}: skipped");
                continue;
            }
            if (placed != null) throw new EvalError(OutputError(oi, " places a second piece; only one output may place a piece"));
            var anchor = o.Target switch
            {
                OutputTarget.Unit => piece!,
                OutputTarget.Piece => targets[o.PieceVariable!].Piece,
                _ => throw new EvalError(OutputError(oi, $": {o.Action} cannot target {o.Target}")),
            };
            var slotText = (o.Slot ?? "").Trim();
            var slot = (slotText.Length == 0 ? null : _model.SlotByPath(slotText) ?? _model.SlotByGpid(slotText))
                ?? throw new EvalError($"Palette entry \"{slotText}\" was not found in the module");
            var (type, state) = PieceFactory.FromSlot(_model, slot, anchor.MapId, anchor.Pos);
            var id = NewPieceId();
            var inst = new PieceInstance { Id = id, TypeString = type, MapId = anchor.MapId, Pos = anchor.Pos, TraitStates = GameState.DecodeState(type, state) };
            var name = PieceInfo.Name(inst)?.Trim() is { Length: > 0 } n ? n : slot.EntryName;
            placed = new Placed(inst, name, run.Sides.Value(inst));
            place = new PieceEffect(PieceEffectKind.Place, id, $"placed {name}")
            {
                LogText = $"{formula.Name}: placed {name}", Name = name, TypeString = type, StateString = state, MapId = anchor.MapId,
                Pos = anchor.Pos, StackOnto = anchor.StackId, SideId = placed.Side,
            };
        }

        // The piece an effect acts on: its instance (the placed piece's is not in the state yet), its real name, the name the requester sees.
        (PieceInstance Piece, string Real, string Shown, string? Side, string? Draw) EffectTarget(FormulaOutput o, int oi)
        {
            if (run.Share is { } share) { var dp = share.Piece; var dr = RealName(dp); return (dp, dr, dr, run.Sides.Value(dp), share.Var); }
            switch (o.Target)
            {
                case OutputTarget.Unit: { var real = RealName(piece!); return (piece!, real, real, run.Sides.Value(piece!), null); }
                case OutputTarget.Piece: { var tp = targets[o.PieceVariable!]; return (tp.Piece, RealName(tp.Piece), tp.Name, run.Sides.Value(tp.Piece), null); }
                case OutputTarget.Placed when o.Action is OutputAction.SetLayer or OutputAction.SetMask:
                    return placed is { } pl ? (pl.Piece, pl.Name, pl.Name, pl.Side, null) : throw new EvalError(NothingPlaced);
                default: throw new EvalError(OutputError(oi, $": {o.Action} cannot target {o.Target}"));
            }
        }
        Value EffectValue(FormulaOutput o) => string.IsNullOrWhiteSpace(o.Expr) ? result : Evaluator.Evaluate(Parse(formula, o.Expr), new RunContext(run));

        var traitEffects = new List<PieceEffect>();
        var removals = new List<PieceEffect>();
        var reveals = new List<RevealPreview>();
        var pending = new Dictionary<(string, int), string>();   // trait states this run already set (a second change reads the first)
        // Every output is computed (value and property) before the trace is returned, so a failing output writes nothing. An output on a
        // Draw variable acts once per drawn counter (pool order), its value expression reading that counter's share of the draw.
        var steps = new List<(int Index, (string Var, PieceInstance Piece, int Count)? Share)>();
        for (var oi = 0; oi < formula.Outputs.Count; oi++)
        {
            if (!IsDraw(formula.Outputs[oi])) { steps.Add((oi, null)); continue; }
            if (r.SkipDrawOutputs) continue;   // B9 #55: a shown run never acts on the drawn counters
            var dv = formula.Outputs[oi].PieceVariable!;
            if (drawTargets.TryGetValue(dv, out var dl)) foreach (var (dp, n) in dl) steps.Add((oi, (dv, dp, n)));
        }
        foreach (var (oi, share) in steps)
        {
            var o = formula.Outputs[oi];
            run.Share = share;
            if (share == null && SkippedTarget(o)) continue;
            bool skip;
            // review M1: a drawn counter's condition reads its share, so its error is the neutral text too (B9 final review I1)
            try { skip = o.Action != OutputAction.Place && Skips(o); }
            catch (EvalError ex) when (share != null)
            {
                throw new EvalError(OutputError(oi, " cannot act on one of the drawn counters")) { HiddenData = ex.HiddenData, MissingValue = ex.MissingValue };
            }
            if (skip)
            {
                if (share != null) continue;   // a drawn counter's part is never shown (B9 #55)
                skippedParts.Add(o.Action switch
                {
                    OutputAction.Remove => $"remove {EffectTarget(o, oi).Shown}: skipped",
                    OutputAction.SetLayer => $"{(o.Layer ?? "").Trim()} of {EffectTarget(o, oi).Shown}: skipped",
                    OutputAction.SetMask => $"mask {EffectTarget(o, oi).Shown}: skipped",
                    _ => $"reveal {_pack.ById<PropertyDef>(o.Property)?.Name ?? o.Property}: skipped",
                });
                continue;
            }
            // B9 final review I1: an error while acting on one drawn counter would name it (an automatic or ask run logs the error as is),
            // so it becomes the neutral text: which counter failed is part of the split, never shown.
            try
            {
                switch (o.Action)
                {
                    case OutputAction.Write: break;
                    case OutputAction.Place: continue;
                    case OutputAction.Reveal:
                    {
                        // B7 #47: read now, in output order (after this run's earlier writes); shown only when the commands are built.
                        var (rv, rp) = RevealOf(s, o, oi, run, piece, targets, holderTargets, outputs, OutputError);
                        reveals.Add(rv);
                        parts.Add($"reveal {rp.Name}");
                        continue;
                    }
                    case OutputAction.Remove:
                    {
                        if (o.Target == OutputTarget.Placed) throw new EvalError(OutputError(oi, $": {o.Action} cannot target {o.Target}"));
                        var tg = EffectTarget(o, oi);
                        if (string.IsNullOrWhiteSpace(o.ToMapId))
                        {
                            removals.Add(new PieceEffect(PieceEffectKind.Remove, tg.Piece.Id, $"removed {tg.Shown}")
                                { LogText = $"{formula.Name}: removed {tg.Real}", Name = tg.Real, SideId = tg.Side, Draw = tg.Draw });
                            continue;
                        }
                        // the one resolver of a To map, as the validator's (B6): trimmed, id then name
                        var map = MapRefs.Find(_model.Maps, o.ToMapId) ?? throw new EvalError($"Map \"{o.ToMapId.Trim()}\" was not found in the module");
                        if (map.Boards.Count == 0) throw new EvalError($"Map \"{map.Name}\" has no board");
                        var board = map.Boards[0];
                        var centre = new PointD(board.Offset.X + board.Width / 2.0, board.Offset.Y + board.Height / 2.0);
                        removals.Add(new PieceEffect(PieceEffectKind.Remove, tg.Piece.Id, $"moved {tg.Shown} to {map.Name}")
                        {
                            LogText = $"{formula.Name}: moved {tg.Real} to {map.Name}", Name = tg.Real, ToMapId = map.Id, Pos = centre, SideId = tg.Side,
                            Draw = tg.Draw,
                        });
                        continue;
                    }
                    case OutputAction.SetLayer:
                    case OutputAction.SetMask:
                    {
                        var tg = EffectTarget(o, oi);
                        var traits = PieceInfo.TypeOf(tg.Piece).Traits;
                        string Current(int i) => pending.TryGetValue((tg.Piece.Id, i), out var st) ? st
                            : i < tg.Piece.TraitStates.Count ? tg.Piece.TraitStates[i] ?? "" : "";
                        var setTo = EffectValue(o);
                        var whole = setTo.Kind == ValueKind.Number && double.IsFinite(setTo.Number) && setTo.Number == Math.Floor(setTo.Number);
                        int index;
                        string newState, shown, logged;
                        if (o.Action == OutputAction.SetLayer)
                        {
                            var (li, def) = PieceInfo.FindLayer(PieceInfo.TypeOf(tg.Piece), o.Layer ?? "")
                                ?? throw new EvalError($"{tg.Shown} has no layer \"{(o.Layer ?? "").Trim()}\"");
                            var layer = LayerRefs.Label(PieceInfo.TypeOf(tg.Piece), li);   // B17 #81: its name, else description, else #N
                            if (def.FollowProperty) throw new EvalError($"Layer \"{layer}\" follows a property, so it cannot be set");
                            var levels = Math.Max(Math.Max(def.Images.Count, def.LevelNames.Count), 1);
                            if (!whole || setTo.Number < (def.AlwaysActive ? 1 : 0) || setTo.Number > levels)
                                throw new EvalError($"Layer \"{layer}\" has no level {setTo.Display()}");
                            var n = (int)setTo.Number;
                            var cur = Current(li);
                            newState = n > 0 ? TraitState.LayerSetLevel(def, cur, n, true)
                                : TraitState.LayerSetLevel(def, cur, TraitState.LayerLevel(def, cur).Level, false);   // 0: off, the level kept
                            var level = n >= 1 && n <= def.LevelNames.Count && def.LevelNames[n - 1]?.Trim() is { Length: > 0 } ln
                                ? ln : n.ToString(CultureInfo.InvariantCulture);
                            index = li;
                            // A piece the requester sees masked (its name differs from the real one) shows the level as its number: a level's
                            // name would tell what the piece is.
                            var maskedToViewer = !string.Equals(tg.Shown, tg.Real, StringComparison.Ordinal);
                            shown = $"{layer} of {tg.Shown} = {(maskedToViewer ? n.ToString(CultureInfo.InvariantCulture) : level)}";
                            logged = $"{layer} of {tg.Real} = {level}";
                        }
                        else
                        {
                            index = -1;
                            for (var i = 0; i < traits.Count && index < 0; i++) if (traits[i] is ObscurableDef) index = i;
                            if (index < 0) throw new EvalError($"{tg.Shown} has no mask");
                            if (!whole || setTo.Number is not (0 or 1)) throw new EvalError("The mask value must be 0 or 1");
                            var on = setTo.Number == 1;
                            newState = TraitState.ObscuredSet((ObscurableDef)traits[index], Current(index), on, MaskObscurer);
                            var verb = on ? "masked" : "unmasked";
                            shown = $"{tg.Shown} {verb}";
                            logged = $"{tg.Real} {verb}";
                        }
                        pending[(tg.Piece.Id, index)] = newState;
                        traitEffects.Add(new PieceEffect(o.Action == OutputAction.SetLayer ? PieceEffectKind.SetLayer : PieceEffectKind.SetMask, tg.Piece.Id, shown)
                            { LogText = $"{formula.Name}: {logged}", Name = tg.Real, TraitIndex = index, NewState = newState, SideId = tg.Side, Draw = tg.Draw });
                        continue;
                    }
                    default:
                        throw new EvalError(OutputError(oi, $": {o.Action} cannot target {o.Target}"));
                }
                if (o.Target == OutputTarget.Placed && placed == null) throw new EvalError(NothingPlaced);
                var prop = OutputProperty(o, run);
                // an old pack edited by hand (the validator not run): a computed value is never written
                if (PropertyFacts.IsComputed(prop))
                    throw new EvalError($"Formula \"{formula.Name}\": output {oi + 1} writes computed property \"{prop.Name}\"");
                string key;
                (string Real, string Shown, string? Side)? target = null;
                string? chosen = null;   // a Holder-variable output: the chosen holder's name
                double? before = null;
                switch (o.Target)
                {
                    case OutputTarget.Unit: key = LedgerKey.Piece(piece!.Id); break;
                    case OutputTarget.Global: key = LedgerKey.Holder(HolderDef.GlobalId); EnsureKept(_pack, HolderDef.GlobalId, prop); break;
                    case OutputTarget.Piece:
                    case OutputTarget.Placed:
                    {
                        // the scope rule of a Unit output (the validator's text): a holder-only property is never written to a piece
                        if (prop.Scope == PropertyScope.Holders)
                            throw new EvalError($"Formula \"{formula.Name}\": output property \"{prop.Name}\" cannot be written to a piece (its scope is {prop.Scope})");
                        if (o.Target == OutputTarget.Placed)
                        {
                            // the new piece has no ledger yet: Before is the property's Default (its seeds run after it is added, before this write)
                            target = (placed!.Name, placed.Name, placed.Side);
                            key = LedgerKey.Piece(placed.Piece.Id);
                            before = prop.Default;
                            break;
                        }
                        var tp = share is { } sp ? (Piece: sp.Piece, Name: RealName(sp.Piece)) : targets[o.PieceVariable!];
                        // on a player view, a non-Public value of a side the view was not made for is hidden (as the binding reads it)
                        if (s.IsPlayerView && HiddenValues.PieceValueHidden(_pack, prop, tp.Piece, run.Sides, HiddenValues.HeldBy(s)))
                            return Unresolved(o.PieceVariable!, HiddenText);
                        target = (RealName(tp.Piece), tp.Name, run.Sides.Value(tp.Piece));
                        key = LedgerKey.Piece(tp.Piece.Id);
                        break;
                    }
                    case OutputTarget.Holder when !string.IsNullOrWhiteSpace(o.HolderVariable):
                    {
                        // B9 #13b: the holder the picker chose (always the chooser's or no side's, so never hidden from it)
                        var hid = holderTargets[o.HolderVariable!].HolderId;
                        EnsureKept(_pack, hid, prop);
                        key = LedgerKey.Holder(hid);
                        chosen = HolderText(_pack, hid);
                        break;
                    }
                    case OutputTarget.Holder:
                    default:
                        if (o.HolderId == null || (o.HolderId != HolderDef.GlobalId && _pack.ById<HolderDef>(o.HolderId) == null))
                            throw new EvalError("An output refers to a deleted holder");
                        EnsureKept(_pack, o.HolderId, prop);
                        key = LedgerKey.Holder(o.HolderId);
                        break;
                }
                Value value;
                if (string.IsNullOrWhiteSpace(o.Expr))
                {
                    if (result.Kind != ValueKind.Number) throw new EvalError("The result is not a number, so it cannot change " + prop.Name);
                    value = result;
                }
                else
                {
                    value = Evaluator.Evaluate(Parse(formula, o.Expr), new RunContext(run));
                    if (value.Kind != ValueKind.Number) throw new EvalError($"The value for {prop.Name} is not a number");
                }
                // A keyed property (B6) writes one key: the output's key, evaluated after its value and normalised. Unkeyed and keyed never mix.
                string? valueKey = null;
                if (KeyedFacts.IsKeyed(prop))
                {
                    if (string.IsNullOrWhiteSpace(o.Key)) throw new EvalError(OutputError(oi, $" writes keyed property \"{prop.Name}\" but has no key"));
                    if (KeyedFacts.IsPlace(prop) && key != LedgerKey.Holder(HolderDef.GlobalId))
                        throw new EvalError(OutputError(oi, $" writes place property \"{prop.Name}\" to a holder other than Global"));
                    // B21 #89: a key of two parts takes the output's second key too
                    bool pair = KeyedFacts.IsPair(prop);
                    if (pair && string.IsNullOrWhiteSpace(o.Key2))
                        throw new EvalError(OutputError(oi, $" writes property \"{prop.Name}\", whose key has two parts, but has no second key"));
                    if (!pair && !string.IsNullOrWhiteSpace(o.Key2))
                        throw new EvalError(OutputError(oi, $" has a second key but writes property \"{prop.Name}\", whose key has one part"));
                    var keyValue = Evaluator.Evaluate(Parse(formula, o.Key), new RunContext(run));
                    var key2Value = pair ? Evaluator.Evaluate(Parse(formula, o.Key2!), new RunContext(run)) : (Value?)null;
                    try { valueKey = key2Value is { } k2 ? KeyedValues.NormaliseKeys(_pack, _model, prop, keyValue, k2) : KeyedValues.NormaliseKey(_pack, _model, prop, keyValue); }
                    catch (EvalError ex) { throw new EvalError($"The key for {prop.Name}: {ex.Message}"); }
                    // a player view lacks a hidden place's values (B19: unless it holds the owner): a change of one is not previewed (the host decides), as a hidden binding waits
                    if (s.IsPlayerView && o.Op != OutputOp.Set && KeyedFacts.IsPlace(prop) && HiddenValues.PlaceHidden(_pack, prop, HiddenValues.HeldBy(s)))
                        return new(formula, states, null, "", Array.Empty<OutputPreview>(), null, rolls, run.RollsByKey);
                }
                else if (!string.IsNullOrWhiteSpace(o.Key))
                    throw new EvalError(OutputError(oi, $" has a key but writes property \"{prop.Name}\", which is not keyed"));
                var x = value.Number;
                var was = before ?? (valueKey != null ? KeyedValues.GetOrDefault(s, key, prop, valueKey) : Ledger.GetOrDefault(s, key, prop));
                var after = o.Op switch { OutputOp.Subtract => was - x, OutputOp.Add => was + x, _ => x };
                if (double.IsNaN(after) || double.IsInfinity(after)) throw new EvalError("Result is not a finite number");
                var b = Value.Of(was).Display();
                var xs = value.Display();
                var a = Value.Of(after).Display();
                string Part(string what) => o.Op switch
                {
                    OutputOp.Subtract => $"{what} {b} − {xs} = {a}",
                    OutputOp.Add => $"{what} {b} + {xs} = {a}",
                    _ => $"{what} = {PropertyLabels.Text(_pack, prop, after)}",
                };
                var shownName = valueKey == null ? prop.Name : $"{prop.Name}[{KeyedValues.ShowKey(valueKey)}]";   // a keyed write names its key: "Ford depth[0412] = 3"
                // a chosen holder is named in its own part, the acting side's line ("Stores of Ford Dump 10 - 3 = 7")
                var part = chosen == null ? Part(shownName) : Part($"{shownName} of {chosen}");
                outputs.Add(new OutputPreview(key, prop.Id, prop.Name, was, after)
                {
                    Target = o.Target,
                    Part = part,
                    SideId = target?.Side,
                    Subject = target?.Shown ?? chosen,
                    TargetName = target?.Real,
                    ValueKey = valueKey,
                    Draw = share?.Var,
                });
                // the dialog's working names the target as its binding does ("Fuel of Blue Barge 4 + 2 = 6"); a drawn counter is never named
                if (share == null) parts.Add(target is { } named ? Part($"{shownName} of {named.Shown}") : part);
            }
            catch (EvalError ex) when (share != null)
            {
                throw new EvalError(OutputError(oi, " cannot act on one of the drawn counters")) { HiddenData = ex.HiddenData, MissingValue = ex.MissingValue };
            }
        }
        run.Share = null;
        // B9 #55: what each Draw binding drew (binding order); its working part is "{Var} = {k}" (the split goes only to the log).
        var draws = new List<DrawPreview>();
        foreach (var db in formula.Bindings)
        {
            if (db.Kind != BindingKind.Draw || run.DrawnOf(db.Variable) is not { } got) continue;
            draws.Add(new DrawPreview(db.Variable, got.Select(x => (x.Piece.Id, x.Count)).ToArray())
                { Lines = got.Select(x => (RealName(x.Piece), run.Sides.Value(x.Piece))).ToArray() });
        }
        parts.AddRange(draws.Select(DrawPart));
        // Effects in command order: the Place, the layer and mask changes (output order), then the removals (output order).
        var effects = new List<PieceEffect>();
        if (place != null) effects.Add(place);
        effects.AddRange(traitEffects);
        effects.AddRange(removals);
        parts.AddRange(effects.Where(e => e.Draw == null).Select(e => e.Text));
        parts.AddRange(skippedParts);
        if (parts.Count > 0) working += " → " + string.Join("; ", parts);
        // B21 #96: the key runs() counts this run under
        string? runKey = null;
        if (!string.IsNullOrWhiteSpace(formula.RunKey))
        {
            try { runKey = RunPeriods.KeyText(Evaluator.Evaluate(Parse(formula, formula.RunKey), new RunContext(run))); }
            catch (EvalError ex) when (s.IsPlayerView && ex.HiddenData) { }   // the host works it out
            catch (EvalError ex) { throw new EvalError("Run key: " + ex.Message); }
        }
        return new(formula, states, result, working, outputs, null, rolls, run.RollsByKey)
            { Calc = calc, Effects = effects, Reveals = reveals, Draws = draws, SkippedParts = skippedParts, RunKey = runKey, StampPhase = RunPeriods.UsesPhaseStamps(_pack) };
    }

    /// <summary>B9 #55: a draw's part of the acting side's working: "{Var} = {k}".</summary>
    private static string DrawPart(DrawPreview d) => $"{d.Variable} = {Value.Of(d.Drawn.Sum(x => x.Count)).Display()}";

    /// <summary>
    /// A Reveal output's subject, value and margin (B7 #47), with its property. The value is the property's as a binding of the target reads
    /// it (stored, else Default, a computed property evaluated), or the After of this run's last earlier write to the same ledger key and
    /// property. On a player view a value the view may not see (<see cref="HiddenValues"/>) is unknown (null), never an error: the host reads
    /// the full state. The margin (blank = 0) must be a whole number from 0 to 1000, else the run fails.
    /// </summary>
    private (RevealPreview Reveal, PropertyDef Property) RevealOf(GameState s, FormulaOutput o, int oi, RunScope run, PieceInstance? piece,
        Dictionary<string, (PieceInstance Piece, string Name)> targets, Dictionary<string, HolderChoice> holderTargets, List<OutputPreview> earlier,
        Func<int, string, string> outputError)
    {
        var prop = OutputProperty(o, run);
        if (KeyedFacts.IsKeyed(prop)) throw new EvalError(outputError(oi, $" reveals keyed property \"{prop.Name}\"; a reveal shows one value"));
        var margin = 0;
        // B22 review I2: a statement by a player who may not see everything (a view, or a chooser on the full state) is checked only against
        // a margin over what that player surely sees, else a preview's verdict would tell the margin bit by bit. Refused before it is read.
        // The run's counter's own values count only when the stater sees them (its side held, not masked from it, the value not hidden).
        Func<string, bool>? stater = s.IsPlayerView ? HiddenValues.HeldBy(s) : run.Request.PickSides is { } pick ? side => pick.Contains(side) : null;
        bool UnitSeen(PropertyDef? p)
        {
            if (piece == null || p == null || stater == null) return false;
            var side = run.Sides.Value(piece);
            if (PieceAccess.Masking(piece) is not { Hidden: false, Mask: null } && (side == null || !stater(side))) return false;
            try { return !HiddenValues.PieceValueHidden(_pack, p, side, stater); }
            catch (Exception) { return false; }   // fail closed
        }
        if (!string.IsNullOrWhiteSpace(o.Stated) && stater != null && !FormulaVariables.StatedMarginSafe(_pack, run.Formula, o.Margin, UnitSeen))
            throw new EvalError($"The margin for {prop.Name} cannot be used with a stated value");
        if (!string.IsNullOrWhiteSpace(o.Margin))
        {
            var m = Evaluator.Evaluate(Parse(run.Formula, o.Margin), new RunContext(run));
            if (m.Kind != ValueKind.Number || m.Number != Math.Floor(m.Number) || m.Number < 0 || m.Number > 1000)
                throw new EvalError($"The margin for {prop.Name} must be a whole number from 0 to 1000");
            margin = (int)m.Number;
        }
        var view = s.IsPlayerView;
        var held = view ? HiddenValues.HeldBy(s) : null;
        string key, subject;
        bool hidden;
        Func<Func<string, bool>, bool> hiddenFrom;   // B22 #112: whether the value is hidden from a holder of the given sides
        PieceInstance? onPiece = null;               // B22 #112: the counter revealed (a masked one is not stated by another side)
        switch (o.Target)
        {
            case OutputTarget.Unit:
                key = LedgerKey.Piece(piece!.Id);
                subject = RealName(piece);
                onPiece = piece;
                hiddenFrom = holds => HiddenValues.PieceValueHidden(_pack, prop, piece, run.Sides, holds);
                hidden = view && (PlayerView.IsPlaceholder(piece) || hiddenFrom(held!));
                break;
            case OutputTarget.Piece:
            {
                var tp = targets[o.PieceVariable!];
                key = LedgerKey.Piece(tp.Piece.Id);
                subject = tp.Name;
                onPiece = tp.Piece;
                hiddenFrom = holds => HiddenValues.PieceValueHidden(_pack, prop, tp.Piece, run.Sides, holds);
                hidden = view && (PlayerView.IsPlaceholder(tp.Piece) || hiddenFrom(held!));
                break;
            }
            case OutputTarget.Global:
                EnsureKept(_pack, HolderDef.GlobalId, prop);
                key = LedgerKey.Holder(HolderDef.GlobalId);
                subject = "Global";
                hiddenFrom = holds => HiddenValues.HolderValueHidden(s, _pack, HolderDef.GlobalId, prop, holds);
                hidden = view && hiddenFrom(held!);
                break;
            case OutputTarget.Holder when !string.IsNullOrWhiteSpace(o.HolderVariable):
            {
                // B9 #13b: the holder the picker chose; hidden as any holder's value on a view (its current owner, B9 #13a)
                var hid = holderTargets[o.HolderVariable!].HolderId;
                EnsureKept(_pack, hid, prop);
                key = LedgerKey.Holder(hid);
                subject = HolderText(_pack, hid);
                hiddenFrom = holds => HiddenValues.HolderValueHidden(s, _pack, hid, prop, holds);
                hidden = view && hiddenFrom(held!);
                break;
            }
            case OutputTarget.Holder:
            {
                if (o.HolderId == null || (o.HolderId != HolderDef.GlobalId && _pack.ById<HolderDef>(o.HolderId) == null))
                    throw new EvalError("An output refers to a deleted holder");
                var hid = o.HolderId;
                EnsureKept(_pack, hid, prop);
                key = LedgerKey.Holder(hid);
                subject = HolderText(_pack, hid);
                hiddenFrom = holds => HiddenValues.HolderValueHidden(s, _pack, hid, prop, holds);
                hidden = view && hiddenFrom(held!);
                break;
            }
            default:
                throw new EvalError(outputError(oi, $": {o.Action} cannot target {o.Target}"));
        }
        double? value = null;
        if (!hidden)
            value = earlier.LastOrDefault(w => w.Key == key && w.PropertyId == prop.Id && w.ValueKey == null) is { } write ? write.After : run.ReadKnown(key, prop);
        // B22 review I3, B23 every reveal: a masked (or hidden) counter is named as the players it is masked from see it, so the line reaches
        // them (PlayerView drops a line naming a counter whose name is hidden). Its owner reads the same line. The refusals below never name it.
        var masked = onPiece != null && PieceAccess.Masking(onPiece) is not { Hidden: false, Mask: null };
        if (string.IsNullOrWhiteSpace(o.Stated)) return (new RevealPreview(masked ? PieceChoices.UnknownName : subject, prop.Id, value, margin), prop);

        // B22 #112: only a player who sees the value states it (on a view: the viewer; on the full state: the chooser's sides; solo and hook
        // runs: anyone). The check never says how far off a refused statement is.
        bool MaskedFrom(Func<string, bool> holds)
        {
            if (onPiece == null || PieceAccess.Masking(onPiece) is { Hidden: false, Mask: null }) return false;
            return run.Sides.Value(onPiece) is not { } side || !holds(side);   // a masked counter of no side: fail closed
        }
        if (hidden || (!view && run.Request.PickSides is { } chooser
                && (hiddenFrom(side => chooser.Contains(side)) || MaskedFrom(side => chooser.Contains(side)))))
            throw new EvalError($"Only a player who sees this {prop.Name} can state it");   // no subject: a masked counter's name stays hidden
        var notAllowed = $"The stated {prop.Name} is not allowed";
        double Stated(string src)
        {
            var sv = Evaluator.Evaluate(Parse(run.Formula, src), new RunContext(run));
            return sv.Kind == ValueKind.Number && double.IsFinite(sv.Number) ? sv.Number : throw new EvalError(notAllowed);
        }
        var lo = Stated(o.Stated!);
        double? hi = string.IsNullOrWhiteSpace(o.StatedTo) ? null : Stated(o.StatedTo!);
        if (value is not { } v) throw new EvalError(notAllowed);
        var ok = hi is { } top ? lo <= v && v <= top && top - lo <= margin : Math.Abs(lo - v) <= margin;
        if (!ok) throw new EvalError(notAllowed);
        if (masked) subject = PieceChoices.UnknownName;
        return (new RevealPreview(subject, prop.Id, value, margin) { Stated = lo, StatedTo = hi }, prop);
    }

    /// <summary>
    /// The log line of a reveal, or null for an unknown value. Margin 0: "{subject}: {Prop} {value}" (labels as the Ledger shows them).
    /// Otherwise a window of margin + 1 values holding the value, drawn with the runner's roller (one die of margin + 1 faces, never logged):
    /// k = roll − 1, lo = value − k, hi = lo + margin; a value of 0 or more never gets a window starting below 0 (then 0 to margin).
    /// </summary>
    private string? RevealText(RevealPreview r)
    {
        if (r.Value is not { } v) return null;
        var prop = _pack.ById<PropertyDef>(r.PropertyId);
        var name = prop?.Name ?? r.PropertyId;
        // B22 #112: a stated reveal shows only what the owner stated (checked at the run); no die is drawn
        if (r.Stated is { } said)
            return r.StatedTo is { } to
                ? $"{r.Subject}: {name} between {said.ToString("0.##", CultureInfo.InvariantCulture)} and {to.ToString("0.##", CultureInfo.InvariantCulture)}"
                : $"{r.Subject}: {name} {(prop == null ? Value.Of(said).Display() : PropertyLabels.Text(_pack, prop, said))}";
        if (r.Margin <= 0) return $"{r.Subject}: {name} {(prop == null ? Value.Of(v).Display() : PropertyLabels.Text(_pack, prop, v))}";
        var die = _roller(1, r.Margin + 1) is { Count: > 0 } d ? d[0] : 1;
        var k = Math.Clamp(die - 1, 0, r.Margin);
        var lo = v - k;
        var hi = lo + r.Margin;
        if (v >= 0 && lo < 0) { lo = 0; hi = r.Margin; }
        return $"{r.Subject}: {name} between {lo.ToString("0.##", CultureInfo.InvariantCulture)} and {hi.ToString("0.##", CultureInfo.InvariantCulture)}";
    }

    private const string NothingPlaced = "An output writes the placed piece, but nothing was placed";
    /// <summary>The obscurer a SetMask output writes (as the Mask menu does; <see cref="PieceAccess.Masking"/> ignores it).</summary>
    private const string MaskObscurer = "local";

    /// <summary>The piece a Place output adds (not in the state until its AddPiece executes), its name and its side.</summary>
    private sealed record Placed(PieceInstance Piece, string Name, string? Side);

    /// <summary>A piece's name on its own log lines: its real name, else "Unknown piece".</summary>
    private static string RealName(PieceInstance p) => PieceInfo.Name(p)?.Trim() is { Length: > 0 } real ? real : PieceChoices.UnknownName;

    /// <summary>The name a run failure gives a holder: "Global" for the global holder, else the holder's name (its id when deleted).</summary>
    private static string HolderText(RulesPack pack, string holderId) =>
        holderId == HolderDef.GlobalId ? "Global" : pack.ById<HolderDef>(holderId)?.Name ?? holderId;

    /// <summary>Fails the run with "{holder} does not keep {property}" when the property lists holders and this one is not among them.</summary>
    internal static void EnsureKept(RulesPack pack, string holderId, PropertyDef prop)
    {
        if (!PropertyFacts.KeptBy(prop, holderId)) throw new EvalError($"{HolderText(pack, holderId)} does not keep {prop.Name}");
    }

    /// <summary>The output's fixed property, or with a property list the one its pick-by expression names: a whole number N is the Nth listed
    /// property, a text the listed property whose name equals it (trimmed, case-insensitive).</summary>
    private PropertyDef OutputProperty(FormulaOutput o, RunScope run)
    {
        PropertyDef Def(string id) => _pack.ById<PropertyDef>(id) ?? throw new EvalError("An output refers to a deleted property");
        if (o.PropertyChoice is not { Count: > 0 } list) return Def(o.Property);
        var pick = Evaluator.Evaluate(Parse(run.Formula, o.PropertySelect ?? ""), new RunContext(run));
        var props = list.Select(Def).ToList();
        PropertyDef? hit = pick.Kind switch
        {
            ValueKind.Number when pick.Number == Math.Floor(pick.Number) && pick.Number >= 1 && pick.Number <= props.Count => props[(int)pick.Number - 1],
            ValueKind.Text => props.FirstOrDefault(p => string.Equals(p.Name.Trim(), (pick.Text ?? "").Trim(), StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };
        return hit ?? throw new EvalError($"{pick.Display()} is not one of the output's properties");
    }

    /// <summary>
    /// The commands applying a trace. Each carries the unit the formula ran on (<see cref="FormulaTrace.PieceId"/>) and, when given, the side
    /// it was run for, so PlayerView can attribute rolls and working explicitly. Whatever the listed output order, the order is fixed: rolls;
    /// the Place (<see cref="AddPiece"/>); own writes (Unit, Global, Holder); Piece writes (one per drawn counter for a draw); Placed writes;
    /// one System line per drawn counter (B9 #55, stamped with its side); each layer or mask change with its
    /// System line (output order); one System line per reveal with a known value (output order, B7 #47; a window is drawn now with the
    /// runner's roller, no dice line); the working line when no own write carries it; then removals and moves (output order), so every line
    /// before a removal is logged against a piece that still exists. The caller seeds the placed piece right after its AddPiece executes.
    /// B11: the own writes and the working line carry <see cref="FormulaTrace.AggregateSeenBy"/> as <c>SeenBy</c> (Piece and Placed target
    /// lines, draw, effect and reveal lines do not: they show no aggregate's working).
    /// </summary>
    public IReadOnlyList<GameCommand> Commands(FormulaTrace t, string? note, string? tag = null, string? subject = null, string? sideId = null)
    {
        var list = new List<GameCommand>();
        if (t.Result == null || t.Error != null) return list;
        // B19 #104: a skipped die of a secret roll goes where it would have been rolled
        var skips = t.SkippedRolls ?? Array.Empty<SkippedRoll>();
        var si = 0;
        void Skips(int upTo)
        {
            for (; si < skips.Count && skips[si].Position <= upTo; si++)
                list.Add(new RollDice(skips[si].Purpose, skips[si].Count, skips[si].Sides, skips[si].Results ?? Array.Empty<int>(), PieceId: t.PieceId, SideId: sideId)
                    { FormulaId = t.Formula.Id, Skipped = true });
        }
        for (var di = 0; di < t.Rolls.Count; di++)
        {
            Skips(di);
            var d = t.Rolls[di];
            list.Add(new RollDice(d.Purpose, d.Count, d.Sides, d.Results, PieceId: t.PieceId, SideId: sideId) { FormulaId = t.Formula.Id });
        }
        Skips(int.MaxValue);
        var own = t.Outputs.Where(o => o.Target is not (OutputTarget.Piece or OutputTarget.Placed)).ToList();
        var onPieces = t.Outputs.Where(o => o.Target == OutputTarget.Piece).ToList();
        var onPlaced = t.Outputs.Where(o => o.Target == OutputTarget.Placed).ToList();
        var effects = t.Effects ?? Array.Empty<PieceEffect>();
        // The acting side's working leaves out the Piece and Placed parts (those go on the targets' own lines, which the target's side reads)
        // and lists the effects by the names the acting player sees.
        var reveals = t.Reveals ?? Array.Empty<RevealPreview>();
        var revealParts = reveals.Select(r => $"reveal {_pack.ById<PropertyDef>(r.PropertyId)?.Name ?? r.PropertyId}");
        // B9 #55: a draw shows the acting side k ("{Var} = {k}"), never which counters gave how many (those go on the counters' own lines).
        var draws = t.Draws ?? Array.Empty<DrawPreview>();
        var shownEffects = effects.Where(e => e.Draw == null).ToList();
        var skipped = t.SkippedParts ?? Array.Empty<string>();   // B17 #82: effects whose condition was false
        var working = t.Calc == null ? t.Working
            : t.Calc + (own.Count + shownEffects.Count + reveals.Count + draws.Count + skipped.Count == 0 ? ""
                : " → " + string.Join("; ", own.Select(o => o.Part).Concat(draws.Select(DrawPart)).Concat(revealParts).Concat(shownEffects.Select(e => e.Text)).Concat(skipped)));
        foreach (var e in effects.Where(e => e.Kind == PieceEffectKind.Place))
            list.Add(new AddPiece(e.PieceId, e.TypeString!, e.StateString ?? "", e.MapId!, e.Pos, e.StackOnto, e.LogText));
        var first = true;
        foreach (var o in own)
        {
            // The first own line records the applied run (runs(), spec #71): exactly one stamped line per run.
            list.Add(new LedgerDelta(o.Key, o.PropertyId, o.Before, o.After, "formula", t.Formula.Id, t.Formula.RuleRefId, note, working, Tag: tag,
                Subject: subject, PieceId: t.PieceId, SideId: sideId) { AppliedRun = first ? t.Formula.Id : null, RunKey = first ? t.RunKey : null, StampPhase = first && t.StampPhase, ValueKey = o.ValueKey, SeenBy = t.AggregateSeenBy });
            first = false;
        }
        // A Piece (or Placed) write is the target's line: keyed on it, stamped with its side, subject its real name, working "{formula}: {part}".
        foreach (var o in onPieces.Concat(onPlaced))
        {
            LedgerKey.TryParse(o.Key, out _, out var targetId);
            list.Add(new LedgerDelta(o.Key, o.PropertyId, o.Before, o.After, "formula", t.Formula.Id, t.Formula.RuleRefId, note,
                $"{t.Formula.Name}: {o.Part}", Tag: tag, Subject: o.TargetName ?? o.Subject, PieceId: targetId, SideId: o.SideId) { ValueKey = o.ValueKey });
        }
        // B9 #55: one System line per drawn counter, "{formula}: {Var}: {n} on {name}", on the counter and stamped with its side (no side: public);
        // its formula id marks it as the counter's side's own line (PlayerView drops it for other sides).
        // A preview without the counters' names and sides (not made by the runner) logs no line: an unstamped line would be public (fail closed).
        foreach (var d in draws)
            for (var i = 0; i < d.Drawn.Count && d.Lines.Count == d.Drawn.Count; i++)
            {
                var (name, side) = d.Lines[i];
                list.Add(new AddLogLine(LogKind.System, $"{t.Formula.Name}: {d.Variable}: {d.Drawn[i].Count} on {name}", d.Drawn[i].PieceId, SideId: side,
                    FormulaId: t.Formula.Id));
            }
        // A layer or mask change: the trait state, then a System line by the piece's real name, stamped with its side.
        foreach (var e in effects.Where(e => e.Kind is PieceEffectKind.SetLayer or PieceEffectKind.SetMask))
        {
            list.Add(new SetTraitState(e.PieceId, e.TraitIndex, e.NewState ?? ""));
            list.Add(new AddLogLine(LogKind.System, e.LogText, e.PieceId, SideId: e.SideId));
        }
        // B7 #47: one public System line per reveal with a known value (no piece, no side: every player who can see the subject keeps it;
        // PlayerView drops a line naming a counter the viewer cannot see). A window is drawn here; its die is never logged.
        foreach (var r in reveals)
            if (RevealText(r) is { } text) list.Add(new AddLogLine(LogKind.System, text));
        // With no own line, the run's working (and its run stamp) goes on a line of its own, on the run piece, for the acting side.
        if (own.Count == 0 && (onPieces.Count + onPlaced.Count > 0 || effects.Count > 0))
            list.Add(new AddLogLine(LogKind.Calc, $"{subject ?? t.Formula.Name}: {working}" + (tag == null ? "" : $" ({tag})"), t.PieceId,
                SideId: sideId, FormulaId: t.Formula.Id) { AppliedRun = t.Formula.Id, RunKey = t.RunKey, StampPhase = t.StampPhase, SeenBy = t.AggregateSeenBy });
        // Removals last: a delete line is stamped with the removed piece's side (its owner keeps it, other sides drop it).
        foreach (var e in effects.Where(e => e.Kind == PieceEffectKind.Remove))
            list.Add(e.ToMapId == null
                ? new RemovePiece(e.PieceId, e.LogText) { SideId = e.SideId }
                : new MovePieces(new[] { e.PieceId }, e.ToMapId, e.Pos, null, e.LogText));
        return list;
    }

    /// <summary>Per-run resolution of bindings to values.</summary>
    private sealed class RunScope(FormulaRunner owner, GameState s, RunRequest r, FormulaDef formula, PieceInstance? piece, Dictionary<string, IReadOnlyList<int>> byKey,
        List<string> sharedKeys, Dictionary<string, int> rollSides, Dictionary<string, IReadOnlyList<int>> drawRolls, List<SkippedRoll> skippedRolls)
    {
        private readonly Dictionary<string, VariableState> _done = new(StringComparer.Ordinal);
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private readonly List<DiceEntry> _rolls = new();
        public IReadOnlyList<DiceEntry> Rolls => _rolls;
        public PieceInstance? Piece => piece;
        public FormulaDef Formula => formula;
        /// <summary>The run's request (B22 #112: the chooser's sides decide who may state a reveal).</summary>
        public RunRequest Request => r;
        private readonly Pass? _pass = owner.PassFor(s);
        public GameState State => s;
        public RulesPack Pack => owner._pack;
        /// <summary>The side map, compiled once per run (or per pass, <see cref="BeginPass"/>) on the first side() call.</summary>
        public Lazy<Func<PieceInstance, string?>> Sides => _sides ??= _pass?.Sides ?? PieceFilter.SideMap(s, owner._pack);
        private Lazy<Func<PieceInstance, string?>>? _sides;
        public ModuleModel Model => owner._model;
        /// <summary>The side answering this run (<see cref="RunRequest.AskSideId"/>); null = none.</summary>
        public string? AskSideId => r.AskSideId;
        /// <summary>The compiled filters of this run's aggregate calls, each filter text compiled once per run (or per pass), sharing <see cref="Sides"/>.</summary>
        public AggregateFilters Filters => _filters ??= _pass?.Filters ?? new(s, owner._pack, owner._model) { SharedSides = Sides };
        private AggregateFilters? _filters;

        /// <summary>
        /// B7: the chooser's view (<see cref="PlayerView.For"/> of this run's state for <see cref="RunRequest.PickSides"/>), on which an
        /// Input's choices filter and a Piece binding's candidates are judged; built on first use, at most once per run, and only for a run
        /// with PickSides on a full state. Null otherwise: the run's own state is the chooser's (solo, a hook run, a run on a player view).
        /// </summary>
        public Chooser? ChooserView
        {
            get
            {
                if (_chooserDone) return _chooser;
                _chooserDone = true;
                if (r.PickSides == null || s.IsPlayerView) return null;
                if (r.ChooserState is { IsPlayerView: true } given)
                {
                    // B22 review M4: the caller's view is trusted to be this state's view for these sides; its sides at least must match.
                    System.Diagnostics.Debug.Assert(given.ViewSides != null && given.ViewSides.ToHashSet(StringComparer.Ordinal).SetEquals(r.PickSides),
                        "RunRequest.ChooserState is not a view for the run's PickSides");
                    return _chooser = new Chooser(owner, given);   // B22 #106: the caller's view
                }
                PieceChoices.ViewBuilds++;
                var view = PlayerView.For(s, owner._pack, owner._model, r.PickSides);
                return _chooser = new Chooser(owner, view);
            }
        }
        private Chooser? _chooser;
        private bool _chooserDone;

        /// <summary>The chooser's view with its own side map and aggregate filters (a filter on the view reads only the view).</summary>
        public sealed class Chooser(FormulaRunner owner, GameState view)
        {
            public GameState State => view;
            public Lazy<Func<PieceInstance, string?>> Sides { get; } = PieceFilter.SideMap(view, owner._pack);
            private AggregateFilters? _filters;
            public AggregateFilters Filters => _filters ??= new(view, owner._pack, owner._model) { SharedSides = Sides };
        }

        private readonly Dictionary<string, IReadOnlyList<int>> _byKey = byKey;
        private int _inlineDice;
        public IReadOnlyDictionary<string, IReadOnlyList<int>> RollsByKey => _byKey;

        /// <summary>Rolls (or reuses the pinned roll for) a key: a Roll binding's variable name, or "dice#i" for the i-th inline dice() call of this run.
        /// A pin whose count or sides do not match is ignored. Inline call order follows evaluation order, so an `if` that changes branch can renumber keys.</summary>
        public IReadOnlyList<int> RollKey(string key, int n, int sides)
        {
            if (_noRolls) throw new RollsForbidden();
            // A group's dice (B4): kept for count(), dice() and the working, but not logged here (the group's first run logged them).
            // Matched on count and sides: an inline key is looked up with its sides (RollGroups.GroupKey), so a branch rolling other dice
            // under the same dice#i rolls its own.
            if (r.SharedRolls != null && r.SharedRolls.TryGetValue(RollGroups.GroupKey(key, sides), out var group) && group != null && group.Count == n
                && group.All(x => x >= 1 && x <= sides))
            {
                _byKey[key] = group;
                rollSides[key] = sides;
                if (!sharedKeys.Contains(key)) sharedKeys.Add(key);
                return group;
            }
            IReadOnlyList<int> res;
            if (r.FixedRolls.TryGetValue(key, out var pin) && pin != null && pin.Count == n && pin.All(x => x >= 1 && x <= sides)) res = pin;
            else res = r.Dice?.Invoke(key, n, sides) ?? owner._roller(n, sides);
            Record(key, n, sides, res);
            return res;
        }

        /// <summary>Logs a key's dice (rolled, pinned or typed one by one) and keeps them for count().</summary>
        private void Record(string key, int n, int sides, IReadOnlyList<int> dice)
        {
            _rolls.Add(new DiceEntry(0, $"{formula.Name}: {key}", n, sides, dice));
            _byKey[key] = dice;
            rollSides[key] = sides;
        }

        public IReadOnlyList<int> Roll(int n, int sides) => RollKey("dice#" + _inlineDice++, n, sides);

        public VariableState? Cached(string name) => _done.TryGetValue(name, out var v) ? v : null;

        /// <summary>B16 #100: records an Input every reader of which is skipped as "not used" (skipped), as a false "Only when" would.</summary>
        public void NotUsed(string name) => _done.TryAdd(name, new(name, null, false, false, null, Skipped: true));

        /// <summary>
        /// The label of a variable's value in the working (<see cref="PropertyLabels"/>): only for a Unit, Global, Holder or Piece binding of a
        /// property with a labels table, and only from the value this run already holds (so it shows nothing the working does not).
        /// </summary>
        public string? Label(string name, Value value)
        {
            if (value.Kind != ValueKind.Number) return null;
            if (formula.Bindings.FirstOrDefault(x => x.Variable == name) is not { Kind: BindingKind.Unit or BindingKind.Global or BindingKind.Holder or BindingKind.Piece } b)
                return null;
            if (b.Property == null || owner._pack.ById<PropertyDef>(b.Property) is not { Labels: { Length: > 0 } } prop) return null;
            return PropertyLabels.Label(owner._pack, prop, value.Number);
        }

        private bool _noRolls;
        private bool _holdRolls;

        /// <summary>From now on a variable that would roll waits instead (the precondition is not decided yet).</summary>
        public void HoldRolls() { _noRolls = true; _holdRolls = true; }

        /// <summary>True when a binding's "Only when" condition could not be evaluated yet (it reads a variable not filled).</summary>
        public bool Waiting { get; private set; }

        /// <summary>
        /// A condition's truth (numbers count as an <c>if</c> condition does; text is the evaluator's <c>if</c> error), or null when it reads a
        /// variable that cannot be filled yet. With <paramref name="rolls"/> false any roll throws <see cref="RollsForbidden"/>.
        /// </summary>
        /// <param name="partial">B22 #105: decided as soon as the known parts decide it (a binding's "Only when"): <c>a and b</c> is false
        /// when either side is known false, <c>a or b</c> true when either is known true, <c>not</c> follows; a side that waits, is missing
        /// or hidden is unknown. With both sides known the answer (and any error, left first) is exactly the plain one; an error on the
        /// other side of an unknown one leaves the condition undecided, as before.</param>
        public bool? Condition(AstExpr cond, bool rolls = true, bool partial = false)
        {
            var before = _noRolls;
            _noRolls = before || !rolls;
            try { return partial ? Decide(cond) : Plain(cond); }
            finally { _noRolls = before; }
        }

        private bool? Plain(AstExpr cond)
        {
            var test = new Call("if", new AstExpr[] { cond, new BoolLit(true, cond.Start, 0), new BoolLit(false, cond.Start, 0) }, cond.Start, cond.Length);
            try { return Evaluator.Evaluate(test, new RunContext(this)).Bool; }
            catch (Exception ex) when (ex is Missing or Waits or EvalError { HiddenData: true }) { return null; }   // hidden in this view: undecided
        }

        /// <summary>B22 #105: the three-valued reading of <see cref="Condition"/> (partial).</summary>
        private bool? Decide(AstExpr e) => e switch
        {
            Binary { Op: "and" } b => Join(b, false),
            Binary { Op: "or" } b => Join(b, true),
            Unary { Op: "not" } u => Operand(u.Operand, "not") is { } v ? !v : null,
            _ => Plain(e),
        };

        /// <summary>and (<paramref name="stop"/> false) / or (true): the left side first, as the evaluator; an unknown left side lets a
        /// right side equal to <paramref name="stop"/> decide.</summary>
        private bool? Join(Binary b, bool stop)
        {
            var l = Operand(b.Left, b.Op);
            if (l == stop) return stop;
            if (l != null) return Operand(b.Right, b.Op);
            bool? r;
            try { r = Operand(b.Right, b.Op); }
            catch (EvalError) { r = null; }   // the plain reading never got here: undecided, as before
            return r == stop ? stop : null;
        }

        /// <summary>One side of and/or/not: nested and/or/not read three-valued; anything else evaluated with the evaluator's own truth
        /// rule for that operator (text is an error), unknown when it waits, is missing or hidden.</summary>
        private bool? Operand(AstExpr e, string op)
        {
            if (e is Binary { Op: "and" or "or" } or Unary { Op: "not" }) return Decide(e);
            Value v;
            try { v = Evaluator.Evaluate(e, new RunContext(this)); }
            catch (Exception ex) when (ex is Missing or Waits or EvalError { HiddenData: true }) { return null; }
            if (v.Kind == ValueKind.Text) throw new EvalError($"'{op}' needs true/false or a number, got text", e);
            return v.IsTruthy;
        }

        /// <summary>The value, or throws <see cref="Missing"/> when it cannot be filled (or waits on another variable), or
        /// <see cref="EvalError"/> when its "Only when" condition is false.</summary>
        public Value ValueOf(string name)
        {
            if (Share is { } sh && sh.Var == name) return Value.Of(sh.Count);   // B9 #55: a drawn counter's own output reads its share
            var st = Resolve(name);
            if (st.Skipped) throw new EvalError($"{name} is not used here: its \"Only when\" condition is false");
            if (st.Waiting) throw new Waits();
            return st.Value ?? throw new Missing(st.MissingReason ?? "Missing value");
        }

        /// <summary>The dice a Roll binding drew in this run. Reading it resolves the binding first, so a skipped, waiting or missing
        /// binding behaves as for any read.</summary>
        public IReadOnlyList<int> DiceOf(string name, string function = "count")
        {
            var value = ValueOf(name);
            if (formula.Bindings.FirstOrDefault(x => x.Variable == name) is not { Kind: BindingKind.Roll } rb)
                throw new EvalError($"{function}() needs a roll binding, not {name}");
            if (_byKey.TryGetValue(name, out var dice)) return dice;
            // A single typed number is not recorded; for a one-die roll it is that die.
            if (DiceCount(rb) == 1 && value.Kind == ValueKind.Number && value.Number == Math.Floor(value.Number) && value.Number >= 1 && value.Number <= (rb.DiceSides ?? 6))
                return new[] { (int)value.Number };
            throw new EvalError($"{function}() needs each die of {name}: type them separated by spaces");
        }

        public VariableState Resolve(string name)
        {
            if (_done.TryGetValue(name, out var done)) return done;
            if (!_active.Add(name)) throw new EvalError($"Variable {name} depends on itself");
            VariableState st;
            try
            {
                var b = formula.Bindings.FirstOrDefault(x => x.Variable == name);
                var auto = b != null && b.Kind != BindingKind.Input && !FormulaVariables.PicksPiece(b) && !HolderChoices.IsPicker(b);   // a pick is always asked
                try
                {
                    var use = b == null || string.IsNullOrWhiteSpace(b.When) || r.ForceWhen?.Contains(name) == true ? true : Condition(Parse(formula, b.When), partial: true);
                    if (use == false && b is { Kind: BindingKind.Roll }) SkipRoll(b);
                    st = use == false ? new(name, null, auto, false, null, Skipped: true)
                        : use == null ? throw new Waits()
                        : b == null ? new(name, null, false, false, "No binding for " + name) : Bind(b);
                }
                catch (Missing m) { st = new(name, null, auto, false, m.Message); }
                catch (Exception ex) when (ex is Waits || (ex is RollsForbidden && _holdRolls))
                {
                    st = new(name, null, auto, false, null, Waiting: true);   // not missing, not skipped
                    Waiting = true;
                }
            }
            finally { _active.Remove(name); }
            _done[name] = st;
            return st;
        }

        /// <summary>B19 #104: records a Roll binding of a secret roll (PrivateRolls) skipped by its "Only when" at its place among the rolled
        /// dice, unless its group already holds dice the rolled die would have used (B4: same count, faces in range; the rolled die would log
        /// nothing either). Its count expression is never evaluated (it could read the branch not taken, roll or ask): the fixed count, else
        /// 0. With a fixed count in a formula rolled once per group, the die is drawn for the group all the same (<see cref="SkippedRoll.ForGroup"/>),
        /// so later units of the group share it whichever way they go and the group logs one line per key.</summary>
        private void SkipRoll(VariableBinding b)
        {
            if (!formula.PrivateRolls) return;
            var sides = b.DiceSides ?? 6;
            var fixedCount = string.IsNullOrWhiteSpace(b.DiceCountExpr);
            var count = fixedCount ? b.DiceCount ?? 1 : 0;
            // the same match as RollKey: a group die of another count or out of range is not used, so the taken branch would roll and log
            if (fixedCount && r.SharedRolls != null && r.SharedRolls.TryGetValue(RollGroups.GroupKey(b.Variable, sides), out var group) && group != null
                && group.Count == count && group.All(x => x >= 1 && x <= sides)) return;
            skippedRolls.Add(new SkippedRoll(_rolls.Count, $"{formula.Name}: {b.Variable}", count, sides, b.Variable, formula.GroupRoll && fixedCount && count > 0));
        }

        private static bool Numeric(VariableBinding b) =>
            b.Kind is BindingKind.Unit or BindingKind.Global or BindingKind.Holder or BindingKind.Roll or BindingKind.Moved or BindingKind.Piece
            || (b.Kind == BindingKind.Input && (b.Choices is { Count: > 0 } ? b.Choices.All(c => TryNum(c, out _)) : b.Min != null || b.Max != null));

        private static bool TryNum(string s, out double d) =>
            double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d);

        private VariableState Bind(VariableBinding b)
        {
            var name = b.Variable;
            var auto = b.Kind != BindingKind.Input && !FormulaVariables.PicksPiece(b) && !HolderChoices.IsPicker(b);
            // B16 #80: a binding reading another's pick is always read from that pick (never typed, never an override)
            if (FormulaVariables.SharedPickSource(b) != null) return SharedPick(b);
            // B9 #13b: a holder picker's value is always read from its pick (never an override, never filled automatically)
            if (HolderChoices.IsPicker(b)) return PickedHolder(b);
            // B9 #55: a draw is always made by the engine (never typed, never an override, also with physical dice)
            if (b.Kind == BindingKind.Draw) return Drawn(b);
            if (r.Overrides.TryGetValue(name, out var ov) && ov != null)
            {
                if (b.Kind == BindingKind.Roll) return TypedRoll(b, ov);
                if (Numeric(b))
                    return TryNum(ov, out var n)
                        ? new(name, Value.Of(n), auto, true, null)
                        : new(name, null, auto, true, "Not a number");
                return new(name, TryNum(ov, out var n2) && b.Kind != BindingKind.Location ? Value.Of(n2) : Value.Of(ov), auto, true, null);
            }
            switch (b.Kind)
            {
                case BindingKind.Unit:
                {
                    if (piece == null) throw new Missing("Needs a unit");
                    var prop = Unkeyed(Prop(b));
                    return new(name, Value.Of(Read(LedgerKey.Piece(piece.Id), prop)), true, false, null,
                        $"{prop.Name} of {PieceInfo.Name(piece)}");
                }
                case BindingKind.Global:
                {
                    var prop = Unkeyed(Prop(b));
                    EnsureKept(owner._pack, HolderDef.GlobalId, prop);
                    return new(name, Value.Of(Read(LedgerKey.Holder(HolderDef.GlobalId), prop)), true, false, null,
                        $"{prop.Name} (global)");
                }
                case BindingKind.Holder:
                {
                    var hid = b.HolderId;
                    if (hid == null || (hid != HolderDef.GlobalId && owner._pack.ById<HolderDef>(hid) == null)) throw new Missing("Unknown holder");
                    var prop = Unkeyed(Prop(b));
                    EnsureKept(owner._pack, hid, prop);
                    var hname = hid == HolderDef.GlobalId ? "global" : owner._pack.ById<HolderDef>(hid)!.Name;
                    return new(name, Value.Of(Read(LedgerKey.Holder(hid), prop)), true, false, null,
                        $"{prop.Name} of {hname}");
                }
                case BindingKind.Table:
                {
                    var table = (b.TableId == null ? null : owner._pack.ById<TableDef>(b.TableId))
                        ?? throw new EvalError($"The table for {name} was deleted");
                    var ctx = new RunContext(this);
                    var row = Evaluator.Evaluate(Parse(formula, b.RowExpr ?? ""), ctx);
                    Value? col = string.IsNullOrWhiteSpace(b.ColExpr) ? null : Evaluator.Evaluate(Parse(formula, b.ColExpr), ctx);
                    var (ri, ci) = TableLookup.Locate(table, row, col);
                    var src = $"{table.Name}, row {TableLookup.Normalise(table.RowKeys[ri])}"
                        + (table.Kind == TableKind.TwoD ? $", column {TableLookup.Normalise(table.ColumnKeys[ci])}" : "");
                    (Value Value, PropertyDef? By, Value Printed) read;
                    try { read = CellOverrides.Read(table, ri, ci, piece, s, owner._pack, owner._model, Filters, Sides); }
                    catch (EvalError ex) when (ex.MissingValue || ex.HiddenData) { throw new Missing(ex.Message); }
                    if (read.By != null) src += $": {read.By.Name} of {PieceInfo.Name(piece!)} (printed {read.Printed.Display()})";
                    return new(name, read.Value, true, false, null, src, new TableCell(table.Id, ri, ci));
                }
                case BindingKind.Location:
                {
                    if (piece == null) throw new Missing("Needs a unit");
                    var loc = PieceInfo.Location(piece, owner._model) ?? throw new Missing("No grid location");
                    return new(name, Value.Of(loc), true, false, null, $"location of {PieceInfo.Name(piece)}");
                }
                case BindingKind.Roll:
                {
                    var res = RollKey(name, DiceCount(b), b.DiceSides ?? 6);
                    return new(name, Value.Of(res.Sum()), true, false, null);
                }
                case BindingKind.Moved:
                    if (r.Moved is not { } m || !double.IsFinite(m)) throw new Missing("Only known when a unit is moved");
                    return new(name, Value.Of(m), true, false, null, "distance moved");
                case BindingKind.Piece:
                    return PickedPiece(b);
                default:
                    return Input(b);
            }
        }

        /// <summary>
        /// A Roll binding typed in (physical dice). Several numbers (separated by spaces and/or commas) are the dice themselves: exactly the dice
        /// count of them, each 1 to the sides, else missing. A single number is the sum as before (a one-die roll's count() reads it as the die, see DiceOf).
        /// Typed dice are logged and seen by count() like rolled ones; a typed single number is neither logged nor pinned.
        /// </summary>
        private VariableState TypedRoll(VariableBinding b, string typed)
        {
            var name = b.Variable;
            var parts = typed.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 && !TryNum(typed, out _)) return new(name, null, true, true, "Not a number");
            int n = DiceCount(b), sides = b.DiceSides ?? 6;
            var dice = new List<int>();
            foreach (var p in parts)
            {
                if (!TryNum(p, out var d) || d != Math.Floor(d) || d < 1 || d > sides) break;
                dice.Add((int)d);
            }
            if (parts.Length < 2)
            {
                TryNum(typed, out var sum);
                return new(name, Value.Of(sum), true, true, null);
            }
            if (dice.Count != parts.Length || dice.Count != n) return new(name, null, true, true, $"{name} needs {n} dice from 1 to {sides}");
            Record(name, n, sides, dice);
            return new(name, Value.Of(dice.Sum()), true, true, null);
        }

        /// <summary>A Roll binding's number of dice: the fixed count, or its dice count expression evaluated in this run (a whole number
        /// 1-100, the limits and wording of dice()).</summary>
        private int DiceCount(VariableBinding b)
        {
            if (string.IsNullOrWhiteSpace(b.DiceCountExpr)) return b.DiceCount ?? 1;
            var v = Evaluator.Evaluate(Parse(formula, b.DiceCountExpr!), new RunContext(this));
            if (v.Kind != ValueKind.Number || v.Number != Math.Floor(v.Number) || v.Number < 1 || v.Number > 100)
                throw new EvalError($"'{b.Variable}' dice count must be a whole number from 1 to 100");
            return (int)v.Number;
        }

        /// <summary>
        /// A Unit, Global or Holder binding's value (<see cref="PropertyValues"/>); a computed value that is missing, or that reads data this
        /// player view cannot see (<see cref="EvalError.HiddenData"/>), leaves the binding missing (the host fills it in).
        /// </summary>
        private double Read(string key, PropertyDef prop)
        {
            try { return PropertyValues.GetOrDefault(s, owner._pack, owner._model, key, prop, PropertyFacts.IsComputed(prop) ? Filters : null); }
            catch (EvalError ex) when (ex.MissingValue || ex.HiddenData) { throw new Missing(ex.Message); }
        }

        /// <summary>B7 #47: a Reveal's value as <see cref="Read"/> reads it, or null when it cannot be worked out (never an error).</summary>
        public double? ReadKnown(string key, PropertyDef prop)
        {
            try { return Read(key, prop); }
            catch (Missing) { return null; }
        }

        /// <summary>
        /// A Piece binding: the typed label (trimmed, case-insensitive) resolved among the candidates on the chooser's view
        /// (<see cref="ChooserView"/>, <see cref="PieceChoices"/>), then that piece's property as a Unit binding reads it. Never filled automatically. On a player view
        /// state the placeholder of a masked piece, and a non-Public value of a side the view was not made for, are hidden (missing), not Default.
        /// </summary>
        private VariableState PickedPiece(VariableBinding b)
        {
            var name = b.Variable;
            var prop = Unkeyed(Prop(b));
            var (picked, shown) = Pick(b);
            if (s.IsPlayerView && (PlayerView.IsPlaceholder(picked)
                    || HiddenValues.PieceValueHidden(owner._pack, prop, picked, Sides, HiddenValues.HeldBy(s))))
                throw new Missing(HiddenText);
            return new(name, Value.Of(Read(LedgerKey.Piece(picked.Id), prop)), false, false, null, $"{prop.Name} of {shown}");
        }

        /// <summary>
        /// B16 #80: a Piece binding reading another Piece binding's pick ("same pick as"): skipped when that binding is skipped, waiting when it
        /// waits, missing ("Waiting for {source}") until it is picked; then its own property of the picked counter, hidden on a player view
        /// exactly as a direct pick of that property. Filled automatically.
        /// </summary>
        private VariableState SharedPick(VariableBinding b)
        {
            var source = SharedSource(b);
            var st = Resolve(source.Variable);
            if (st.Skipped) return new(b.Variable, null, true, false, null, Skipped: true);
            if (st.Waiting) throw new Waits();
            return PickedPiece(b) with { Auto = true };
        }

        /// <summary>B16 #80: the picking Piece binding a "same pick as" names; an error when there is none (an old pack edited by hand).</summary>
        private VariableBinding SharedSource(VariableBinding b)
        {
            var name = FormulaVariables.SharedPickSource(b)!;
            return formula.Bindings.FirstOrDefault(x => x != null && x.Variable == name && FormulaVariables.PicksPiece(x))
                ?? throw new EvalError($"{b.Variable} reads the pick of {name}, which is not a Piece binding that picks");
        }

        /// <summary>
        /// The piece a Piece binding's typed label picks among the candidates of <see cref="RunRequest.PickSides"/> (the run piece's hex first;
        /// "same hex" only that hex), with its name as the requester sees it; throws <see cref="Missing"/> when it cannot be picked yet.
        /// </summary>
        public (PieceInstance Piece, string Name) Pick(VariableBinding b)
        {
            // Once per variable per run: a Piece binding and the Piece outputs acting on it share one pick (one viewer state on the host).
            if (_picks.TryGetValue(b.Variable, out var known)) return known;
            if (FormulaVariables.SharedPickSource(b) != null)
            {
                // B16 #80: the source's one pick (its typed label, its list); never a label typed for this binding
                var source = SharedSource(b);
                try { return Pick(source); }
                catch (Missing) { throw new Missing($"Waiting for {source.Variable}"); }
            }
            return _picks[b.Variable] = PickOnce(b);
        }

        private readonly Dictionary<string, (PieceInstance Piece, string Name)> _picks = new(StringComparer.Ordinal);

        private (PieceInstance Piece, string Name) PickOnce(VariableBinding b)
        {
            if (b.SameHex && piece == null) throw new Missing("Needs a unit");
            // The candidates on the chooser's view, shared with the choices of this run's Inputs (one view per run).
            var list = PieceChoices.Named(ChooserView?.State ?? s, owner._pack, owner._model, b, piece?.Id);
            if (list.Count == 0)
                throw new Missing(b.SameHex ? PieceChoices.NoPieceInHex
                    : string.IsNullOrWhiteSpace(b.PieceFilter) ? PieceChoices.NoPiece : $"No piece matches \"{b.PieceFilter.Trim()}\"");
            if (!r.Typed.TryGetValue(b.Variable, out var raw) || string.IsNullOrWhiteSpace(raw)) throw new Missing("Waiting for input");
            var typed = raw.Trim();
            var hit = list.FirstOrDefault(c => string.Equals(c.Label, typed, StringComparison.OrdinalIgnoreCase));
            if (hit.PieceId == null || !s.Pieces.TryGetValue(hit.PieceId, out var picked) || picked == null) throw new Missing(PieceChoices.Unknown);
            return (picked, hit.Name.Length > 0 ? hit.Name : hit.Label);
        }

        /// <summary>
        /// B9 #13b: a holder picker (<see cref="HolderChoices"/>): the typed label (trimmed, case-insensitive) resolved among the listed holders
        /// the chooser may act on (<see cref="RunRequest.PickSides"/>), then the binding's property on that holder as a fixed Holder binding
        /// reads it (Default when unset). Working: "{Prop} of {holder name}". Never filled automatically.
        /// </summary>
        private VariableState PickedHolder(VariableBinding b)
        {
            var prop = Unkeyed(Prop(b));
            var hid = PickHolder(b).HolderId;
            EnsureKept(owner._pack, hid, prop);
            return new(b.Variable, Value.Of(Read(LedgerKey.Holder(hid), prop)), false, false, null, $"{prop.Name} of {HolderText(owner._pack, hid)}");
        }

        /// <summary>
        /// The holder a picker's typed label picks among <see cref="HolderChoices.For"/> of this run's state for <see cref="RunRequest.PickSides"/>;
        /// throws <see cref="Missing"/> ("No holder to choose", "Waiting for input", "Choose one of the listed holders") when it cannot be picked.
        /// Once per variable per run: the binding and the outputs naming it share one list.
        /// </summary>
        public HolderChoice PickHolder(VariableBinding b)
        {
            if (_holderPicks.TryGetValue(b.Variable, out var known)) return known ?? throw new Missing(_holderMissing[b.Variable]);
            try { return _holderPicks[b.Variable] = PickHolderOnce(b); }
            catch (Missing m)
            {
                _holderPicks[b.Variable] = null;
                _holderMissing[b.Variable] = m.Message;
                throw;
            }
        }

        private readonly Dictionary<string, HolderChoice?> _holderPicks = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _holderMissing = new(StringComparer.Ordinal);

        private HolderChoice PickHolderOnce(VariableBinding b)
        {
            var list = HolderChoices.For(s, owner._pack, b, r.PickSides);
            if (list.Count == 0) throw new Missing(HolderChoices.None);
            if (!r.Typed.TryGetValue(b.Variable, out var raw) || string.IsNullOrWhiteSpace(raw)) throw new Missing("Waiting for input");
            return HolderChoices.Find(list, raw) ?? throw new Missing(HolderChoices.Unknown);
        }

        /// <summary>B9 #55: while an output acts on one drawn counter, the Draw variable and that counter's share (its value expression reads
        /// the share); null otherwise (the variable reads k).</summary>
        public (string Var, PieceInstance Piece, int Count)? Share { get; set; }
        /// <summary>B17 #82: the formula's result while an effect output's condition is worked out (what <c>result()</c> reads); null otherwise.</summary>
        public Value? OutputResult { get; set; }

        private readonly Dictionary<string, IReadOnlyList<(PieceInstance Piece, int Count)>> _draws = new(StringComparer.Ordinal);

        /// <summary>B9 #55: the counters a resolved Draw binding drew (count ≥ 1, pool order), or null when it was not drawn in this run.</summary>
        public IReadOnlyList<(PieceInstance Piece, int Count)>? DrawnOf(string name) => _draws.TryGetValue(name, out var d) ? d : null;

        private const string DrawCountText = "The draw count for {0} must be a whole number from 0 to 1000";

        /// <summary>
        /// B9 #55: a Draw binding. The pool is every counter of this run's state matching the binding's filter (with "same hex", only those in
        /// the run piece's hex, the run piece included), in piece id order, each with its weight (the property as a binding reads it, Default
        /// when unset, a computed property that does not apply 0; no property: 1), a whole number from 0 to 1000; B16 #83: or the
        /// weight expression worked out on the counter (0 or less, or a missing value: left out). k = min(count, members); for
        /// i = 1..k one die of the remaining members' number of faces under "draw:{Var}#{i}" (a pin in range, else <see cref="RunRequest.Dice"/>,
        /// else the roller) takes that member. On a player view a pool reading data the view lacks is missing (hidden).
        /// </summary>
        private VariableState Drawn(VariableBinding b)
        {
            var name = b.Variable;
            if (b.SameHex && piece == null) throw new Missing("Needs a unit");
            var weight = b.Property == null ? null : Unkeyed(Prop(b));
            // B16 #83: a weight expression worked out on each counter, in place of the weight property (never both)
            AstExpr? weightExpr = null;
            if (!string.IsNullOrWhiteSpace(b.WeightExpr))
            {
                if (weight != null) throw new EvalError($"{name} has both a weight property and a weight expression");
                weightExpr = Parse(formula, b.WeightExpr!);
            }
            var countText = string.Format(CultureInfo.InvariantCulture, DrawCountText, name);
            if (string.IsNullOrWhiteSpace(b.DrawCount)) throw new EvalError(countText);
            var cv = Evaluator.Evaluate(Parse(formula, b.DrawCount!), new RunContext(this));
            if (cv.Kind != ValueKind.Number || !double.IsFinite(cv.Number) || cv.Number != Math.Floor(cv.Number) || cv.Number < 0 || cv.Number > 1000)
                throw new EvalError(countText);
            var count = (int)cv.Number;

            var view = s.IsPlayerView;
            Func<string, bool>? held = view ? HiddenValues.HeldBy(s) : null;
            if (view && (PieceAccess.PiecesMayHide(owner._pack, owner._model, s.ViewSides?.ToHashSet(StringComparer.Ordinal)) || FormulaVariables.FilterMayHide(owner._pack, b.PieceFilter)
                    || FormulaVariables.FilterMayHide(owner._pack, b.WeightExpr)))
                throw new Missing(HiddenText);
            var pool = new List<(PieceInstance Piece, int Count)>();
            string? hexLoc = null;
            if (b.SameHex) hexLoc = PieceInfo.Location(piece!, owner._model);
            if (!b.SameHex || hexLoc != null)
            {
                var match = PieceFilter.Compile(b.PieceFilter, s, owner._pack, owner._model);
                foreach (var p in s.Pieces.Values.Where(p => p?.Id != null).OrderBy(p => p.Id, StringComparer.Ordinal))
                {
                    if (b.SameHex && (!string.Equals(p.MapId, piece!.MapId, StringComparison.Ordinal)
                            || !string.Equals(PieceInfo.Location(p, owner._model), hexLoc, StringComparison.Ordinal))) continue;
                    if (!match(p)) continue;
                    if (view && (PlayerView.IsPlaceholder(p) || (weight != null && HiddenValues.PieceValueHidden(owner._pack, weight, p, Sides, held!))))
                        throw new Missing(HiddenText);
                    if (weightExpr != null)
                    {
                        // B16 #83: 0 or less (or a missing value) leaves the counter out; above 0 a whole number up to 1000
                        var we = ExprWeight(p, weightExpr);
                        if (we is not { } wv) continue;
                        if (wv <= 0) continue;
                        if (!double.IsFinite(wv) || wv != Math.Floor(wv) || wv > 1000)
                            throw new EvalError($"The weight of {RealName(p)} must be a whole number from 0 to 1000 to draw from");
                        pool.Add((p, (int)wv));
                        continue;
                    }
                    var w = weight == null ? 1 : Weight(p, weight);
                    if (!double.IsFinite(w) || w != Math.Floor(w) || w < 0 || w > 1000)
                        throw new EvalError($"{weight!.Name} of {RealName(p)} must be a whole number from 0 to 1000 to draw from");
                    if (w > 0) pool.Add((p, (int)w));
                }
            }
            var total = pool.Sum(x => x.Count);
            var k = Math.Min(count, total);
            var left = pool.Select(x => x.Count).ToArray();
            var got = new int[pool.Count];
            for (var i = 1; i <= k; i++)
            {
                if (_noRolls) throw new RollsForbidden();
                var key = $"draw:{name}#{i.ToString(CultureInfo.InvariantCulture)}";
                var faces = total - (i - 1);
                var face = DrawDie(key, faces);
                drawRolls[key] = new[] { face };
                var j = 0;
                for (var seen = left[0]; seen < face; seen += left[++j]) { }
                left[j]--;
                got[j]++;
            }
            _draws[name] = pool.Select((x, j) => (x.Piece, got[j])).Where(x => x.Item2 > 0).ToArray();
            return new(name, Value.Of(k), true, false, null);
        }

        /// <summary>A draw die of <paramref name="faces"/> faces: the pin (one die, 1 to faces), else the Dice function's (the same check),
        /// else the roller's. Never logged, never in RollsByKey, never shared by a group.</summary>
        private int DrawDie(string key, int faces)
        {
            static bool Ok(IReadOnlyList<int>? d, int faces) => d is { Count: 1 } && d[0] >= 1 && d[0] <= faces;
            if (r.FixedRolls.TryGetValue(key, out var pin) && Ok(pin, faces)) return pin![0];
            var given = r.Dice?.Invoke(key, 1, faces);
            if (Ok(given, faces)) return given![0];
            var rolled = owner._roller(1, faces);
            return rolled is { Count: > 0 } ? Math.Clamp(rolled[0], 1, faces) : 1;
        }

        /// <summary>B16 #83: a pool member's weight from the binding's weight expression, worked out on the counter as a unit filter reads it;
        /// null for a missing value (no member). A value that is not a number is NaN (refused by the caller); data hidden from this view is
        /// missing (hidden); any other error fails the run.</summary>
        private double? ExprWeight(PieceInstance p, AstExpr e)
        {
            Value v;
            try { v = PieceFilter.EvaluateOn(e, p, s, owner._pack, Filters); }
            catch (EvalError ex) when (ex.HiddenData) { throw new Missing(HiddenText); }
            catch (EvalError ex) when (ex.MissingValue) { return null; }
            return v.Kind == ValueKind.Number ? v.Number : double.NaN;
        }

        /// <summary>A pool member's weight: its stored value (Default when unset), or a computed value (0 when it does not apply to the counter).</summary>
        private double Weight(PieceInstance p, PropertyDef weight)
        {
            if (!PropertyFacts.IsComputed(weight)) return Ledger.GetOrDefault(s, LedgerKey.Piece(p.Id), weight);
            try { return PropertyValues.Get(s, owner._pack, owner._model, LedgerKey.Piece(p.Id), weight, Filters) ?? 0; }
            catch (EvalError ex) when (ex.HiddenData) { throw new Missing(HiddenText); }
            catch (EvalError ex) when (ex.MissingValue) { return 0; }
        }

        private PropertyDef Prop(VariableBinding b) =>
            (b.Property == null ? null : owner._pack.ById<PropertyDef>(b.Property)) ?? throw new Missing("Unknown property");

        /// <summary>A binding never reads a keyed property (B6: it has no single value); the run fails with the validator's advice.</summary>
        private static PropertyDef Unkeyed(PropertyDef prop) =>
            prop.KeyedBy != null && KeyedFacts.IsKeyed(prop) ? throw KeyedValues.BareRead(prop) : prop;

        /// <summary>
        /// An Input binding: the typed value (or its auto value), checked against its choices. Choices from a table are filtered for the run
        /// piece on the chooser's view (<see cref="ChooserView"/>, B7) when the run has one, else on the run's state, so
        /// <see cref="InputChoices.NotOneText"/> means "not in the chooser's list", never "excluded by a value the chooser cannot see".
        /// </summary>
        private VariableState Input(VariableBinding b)
        {
            var name = b.Variable;
            string? source = null;
            // Choices from a table (B4): this counter's keys; none left, or a filter error, leaves the box missing whatever is typed.
            List<string>? choices = null;
            var numeric = false;
            if (!string.IsNullOrWhiteSpace(b.ChoicesTable))
            {
                var keys = InputChoices.TableKeys(owner._pack, b.ChoicesTable) ?? throw new EvalError($"The choices table for {name} was deleted");
                numeric = InputChoices.AllNumeric(keys);
                try
                {
                    // B7: judged on the chooser's view (the chooser's own list: a row excluded only by a value hidden from the chooser is
                    // kept), with the run piece as that view has it; a run piece the chooser cannot see has no choice.
                    // B22 #106: a filter that reads nothing the chooser lacks gives the view's list on the full state (a missing value kept,
                    // as on the view), so no view is built.
                    if (piece != null && !string.IsNullOrWhiteSpace(b.ChoicesFilter) && r.PickSides != null && !s.IsPlayerView
                        && r.ChooserState == null && !ChooserViews.Needed(owner._pack, owner._model, b.ChoicesFilter, r.PickSides))
                        choices = InputChoices.Filter(s, owner._pack, b, keys, piece, Sides, Filters, strict: true, keepMissing: true);
                    else if (piece != null && !string.IsNullOrWhiteSpace(b.ChoicesFilter) && ChooserView is { } view)
                        choices = view.State.Pieces.TryGetValue(r.PieceId!, out var shown) && shown != null
                            ? InputChoices.Filter(view.State, owner._pack, b, keys, shown, view.Sides, view.Filters, strict: true)
                            : new List<string>();
                    else choices = InputChoices.Filter(s, owner._pack, b, keys, piece, Sides, Filters, strict: true);
                }
                catch (EvalError ex) { return new(name, null, false, false, ex.Message); }
                if (choices.Count == 0) return new(name, null, false, false, InputChoices.NoChoiceText);
            }
            if (!r.Typed.TryGetValue(name, out var raw) || string.IsNullOrWhiteSpace(raw))
            {
                var auto = r.UseAutoValues || r.AutoInputs?.Contains(name) == true;
                if (!auto || b.AlwaysAsk || string.IsNullOrWhiteSpace(b.AutoValue)) return new(name, null, false, false, "Waiting for input");
                try { raw = Evaluator.Evaluate(Parse(formula, b.AutoValue), new RunContext(this)).Display(); }
                catch (Exception ex) when (ex is EvalError or ParseError) { return new(name, null, false, false, ex.Message); }
                source = "default";
            }
            raw = raw.Trim();
            if (choices != null)
            {
                var hit = choices.FirstOrDefault(c => string.Equals(c, raw, StringComparison.OrdinalIgnoreCase));
                if (hit == null) return new(name, null, false, false, InputChoices.NotOneText);
                return numeric && TryNum(hit, out var kn) ? new(name, Value.Of(kn), false, false, null, source)
                    : new(name, Value.Of(hit), false, false, null, source);
            }
            if (b.Choices is { Count: > 0 })
            {
                var hit = b.Choices.FirstOrDefault(c => string.Equals(c.Trim(), raw, StringComparison.OrdinalIgnoreCase));
                if (hit == null) return new(name, null, false, false, "Choose one of " + string.Join(", ", b.Choices));
                return b.Choices.All(c => TryNum(c, out _)) && TryNum(hit, out var cn)
                    ? new(name, Value.Of(cn), false, false, null, source)
                    : new(name, Value.Of(hit.Trim()), false, false, null, source);
            }
            if (b.Min == null && b.Max == null)
                return TryNum(raw, out var free) ? new(name, Value.Of(free), false, false, null, source)
                    : new(name, Value.Of(raw), false, false, null, source);   // unbounded, no choices: text allowed
            if (!TryNum(raw, out var v)) return new(name, null, false, false, "Not a number");
            if ((b.Min != null && v < b.Min) || (b.Max != null && v > b.Max))
            {
                var msg = b.Min != null && b.Max != null ? $"Must be {Value.Of(b.Min.Value).Display()}–{Value.Of(b.Max.Value).Display()}"
                    : b.Min != null ? $"Must be at least {Value.Of(b.Min.Value).Display()}"
                    : $"Must be at most {Value.Of(b.Max!.Value).Display()}";
                return new(name, null, false, false, msg);
            }
            return new(name, Value.Of(v), false, false, null, source);
        }
    }

    /// <summary>The name of the side answering a run (the id when its name is blank, or when the pack has no such side); "" for none.</summary>
    internal static string AskSideName(RulesPack pack, string? sideId) =>
        string.IsNullOrWhiteSpace(sideId) ? ""
        : pack.Sides?.FirstOrDefault(x => x != null && x.Id == sideId) is { } side && !string.IsNullOrWhiteSpace(side.Name) ? side.Name : sideId;

    private sealed class RunContext(RunScope run) : IEvalContext
    {
        public Value GetVariable(string name) => run.ValueOf(name);
        public Value Lookup(string tableName, Value row, Value? col) =>
            PieceFilter.LookupTable(run.Pack, tableName, row, col, run.Piece, run.State, run.Model, run.Filters, run.Sides);
        public Value LookupRange(string table, Value row, Value value) => PieceFilter.LookupRangeTable(run.Pack, table, row, value);
        public IReadOnlyList<int> DiceOf(string variable) => run.DiceOf(variable);
        public IReadOnlyList<int> DiceOf(string variable, string function) => run.DiceOf(variable, function);
        public IReadOnlyList<int> RollDice(int n, int sides) => run.Roll(n, sides);
        public bool Has(string property) => PieceFilter.HasProperty(run.State, run.Pack, run.Piece, property, run.Model);
        public Value PieceName() => PieceFilter.NameValue(run.Piece);
        public Value Marker(string key) => PieceFilter.MarkerValue(run.Piece, key);
        public double Layer(string name) => PieceFilter.LayerValue(run.Piece, run.State, name);
        public double Turn() => run.State.Position?.Turn ?? run.State.Turn.Turn;
        public double Stage() => run.State.Position?.Repeat ?? 1;
        public double Segment() => run.State.Position?.Inner ?? 0;
        public Value Side() => PieceFilter.SideValue(run.Piece, run.Pack, run.Sides);
        public Value PhaseSide() => PieceFilter.PhaseSideValue(run.Pack, Sequencer.Current(run.Pack, run.State));
        public Value Alliance() => PieceFilter.AllianceValue(run.Piece, run.Pack, run.Sides);
        public Value PhaseAlliance() => PieceFilter.PhaseAllianceValue(run.Pack, Sequencer.Current(run.Pack, run.State));
        public Value AskSide() => Value.Of(AskSideName(run.Pack, run.AskSideId));
        public Value Result() => run.OutputResult ?? throw new EvalError(IEvalContext.ResultOutsideWhen);
        public Value MapName() => PieceFilter.MapValue(run.Piece);
        public Value HolderValue(string holder, string property)
        {
            // A holder that does not keep the property fails the run (filters and alerts read it as before).
            if (run.Pack.HolderByName(holder) is { } h && run.Pack.PropertyByName(property) is { Scope: not PropertyScope.Pieces } p)
                EnsureKept(run.Pack, h.Id, p);
            return PieceFilter.HolderRead(run.State, run.Pack, holder, property, run.Model, run.Filters);
        }
        public Value Aggregate(string fn, string? property, string? filter) =>
            PieceAggregates.Evaluate(fn, property, filter, run.Piece, run.Filters);
        public Value AggregateBy(string fn, string? property, string? filter, string relation) =>
            PieceAggregates.Evaluate(fn, property, filter, run.Piece, run.Filters, relation);
        /// <summary>The applied runs of a formula on this run's unit (none: its runs without a unit); the run itself is not counted yet.</summary>
        public double Runs(string formulaId, string period) => RunIndex.Count(run.State, run.Pack, formulaId, run.Piece?.Id, period, run.Sides);
        public double RunsBy(string formulaId, string period, string key) => RunIndex.CountBy(run.State, run.Pack, formulaId, period, key);
        // B6: places and keyed values
        public Value Hex() => KeyedValues.Hex(run.Piece, run.Model);
        public double Distance(string a, string b) => KeyedValues.Distance(run.Model, run.Piece, a, b);
        public double Keyed(string property, Value key, string? holder) =>
            KeyedValues.Read(run.State, run.Pack, run.Model, run.Piece, property, key, holder, run.Sides);
        public double Keyed2(string property, Value key1, Value key2, string? holder) =>
            KeyedValues.Read(run.State, run.Pack, run.Model, run.Piece, property, key1, holder, run.Sides, key2);
    }
}
