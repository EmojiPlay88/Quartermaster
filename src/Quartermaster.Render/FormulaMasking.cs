using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Render;

/// <summary>
/// Formula input masking (spec 8a.2): which inputs of a formula come from data the viewer may not see, and how the formula dialog, the
/// batch grid and the cheat sheet show them. The one source of truth for the host (<see cref="FormulaIntentRunner"/>) and the local
/// dialogs, so the boxes the host reports as hidden are exactly the boxes the dialog masks.
/// <para>A formula reads another side's data through its bindings: a Unit binding reads the subject piece, a Holder binding a holder's
/// value (Global is public, tables are pack data); and through holder(H, P) in its text, auto values and table row/column expressions,
/// marked by <see cref="HolderCallInput"/>; and through a piece aggregate (sum, countof, hexsum...) that reads every piece, marked by
/// <see cref="AggregateCallInput"/> when the one aggregate verdict, <see cref="AggregateVisibility.Hidden"/> (B11), says the call may count a
/// counter the viewer cannot see or read a value it cannot see, on this state with the run piece as the call's own piece (it gives the same
/// answer on the host's full state and on the guest's view, so host and guest agree, and follows the state on each recalc);
/// and through a table read (a Table binding, or lookup() in its expressions, marked by <see cref="TableCallInput"/>) of a table a non-Public
/// property overrides, which reads that property on the run piece and so hides exactly when a Private Unit binding would. Whether a value is
/// hidden is decided by the one visibility rule, <see cref="HiddenValues"/> (B7): a viewer who sees everything (solo, every side held, a game
/// that is over) has nothing hidden; else an input is hidden when it reads any value of a piece the viewer cannot see, a value of a piece of
/// a side not held unless its property is Public, a value of a holder owned by a side not held unless its property is Public (Holder
/// bindings, holder(H, P) and keyed() with a holder argument pass the property they read), a holder missing from the pack, or a place
/// value that is not Public. A binding (any kind but Piece) whose own expressions read a hidden variable is hidden too. The rule depends only on
/// the rules pack and the pieces, never on whether a value is set, so it gives the same answer on the host's full state and on a guest's
/// filtered snapshot. A table lookup counts as hidden when any other input is, since its keys may be computed from them. A computed property
/// built from hidden data (<see cref="FormulaVariables.ComputedFromHidden"/>) is hidden wherever it is read, even on the viewer's own unit
/// or the global holder.</para>
/// </summary>
public static class FormulaMasking
{
    /// <summary>A hidden box on the host's own screen (hot-seat, or the online host): the value is calculated here but never shown.</summary>
    public const string HiddenText = ModuleSession.HiddenText;

    /// <summary>A hidden box on a guest's screen: the guest does not have the value; the host fills it in.</summary>
    public const string HostCalculatesText = "hidden — the host calculates";

    /// <summary>The working line shown in place of one that would show a hidden input.</summary>
    public const string WorkingHiddenText = "calculated (inputs hidden)";

    /// <summary>The status shown in place of an evaluation error when an input is hidden (an error may quote a hidden value).</summary>
    public const string ErrorHiddenText = "The formula could not be calculated.";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when the formula's own expressions read a hidden holder through holder(H, P): no box is
    /// hidden by it (it is not a variable name), but the formula counts as masked, so its error and working are never shown.
    /// </summary>
    public const string HolderCallInput = "holder()";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when the formula's own expressions use a piece aggregate that may read hidden data (B11:
    /// <see cref="AggregateVisibility.Hidden"/> for any of <see cref="FormulaVariables.AggregateReads"/>): like <see cref="HolderCallInput"/>,
    /// it hides no box but masks the formula.
    /// </summary>
    public const string AggregateCallInput = "aggregate()";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when the formula's own expressions look up a table that a non-Public property overrides
    /// (<see cref="Quartermaster.Rules.Tables.CellOverrideFacts.HiddenOverride"/>) while it runs on a piece whose private values the viewer
    /// cannot see: like <see cref="HolderCallInput"/>, it hides no box but masks the formula.
    /// </summary>
    public const string TableCallInput = "lookup()";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when the formula acts on a picked piece (a <c>Target = Piece</c> output) that may hold data
    /// the viewer cannot see: an output writes a property that is not Public, or the viewer's view may lack pieces or values
    /// (<see cref="PieceAccess.PiecesMayHide"/>) and the formula has any Piece output (a write or an effect). Like <see cref="HolderCallInput"/>,
    /// it hides no box but masks the formula's working and errors (the target's values before and after, its name and layer levels).
    /// </summary>
    public const string PieceOutputInput = "piece output";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when the formula's own expressions read a keyed value through keyed() that the viewer may
    /// not see (B6): a place that is not Public, a named holder whose values are hidden, an unknown property or holder, or a non-Public value of
    /// a run piece the viewer cannot read. Like <see cref="HolderCallInput"/>, it hides no box but masks the formula.
    /// </summary>
    public const string KeyedCallInput = "keyed()";

    /// <summary>
    /// B15 #102: the entry <see cref="HiddenVariables"/> adds when the formula calls runs() and a player view would refuse the count
    /// (as runs() on a view does: no run piece, a run piece the viewer cannot see, or one of no side or of a side not held).
    /// Like <see cref="HolderCallInput"/>, it hides no box but masks the formula; a guard reaching a runs() call is the host's.
    /// </summary>
    public const string RunsCallInput = "runs()";

    /// <summary>
    /// The entry <see cref="HiddenVariables"/> adds when an output writes a place that is not Public (B6): its working shows the value before
    /// the change. Like <see cref="HolderCallInput"/>, it hides no box but masks the formula.
    /// </summary>
    public const string PlaceOutputInput = "place output";

    /// <summary>
    /// B22 review C2: the entry <see cref="HiddenVariables"/> adds when the run piece is masked from the viewer (an active Obscurable or
    /// Hideable of a side the viewer does not hold): the viewer's own view has only a nameless placeholder with no values, so every value of
    /// the counter (Public ones too), its name and anything read from it is hidden. Like <see cref="HolderCallInput"/>, it hides no box of its
    /// own but masks the formula (working, result, errors); with it, a binding whose expressions read the run piece (name(), marker(),
    /// layer(), has(), side(), alliance(), map(), hex(), distance(), runs(), keyed(), lookup() or a piece aggregate) is hidden too.
    /// </summary>
    public const string MaskedPieceInput = "masked counter";

    /// <summary>B22 review C2: the functions whose value may follow the run piece (its name, traits, side, place, ledger or runs).</summary>
    private static readonly string[] PieceFunctions =
        { "name", "marker", "layer", "has", "side", "alliance", "map", "hex", "distance", "runs", "keyed", "lookup", "lookuprange" };

    /// <summary>
    /// B9 #55: the entry <see cref="HiddenVariables"/> adds when a Draw binding's pool may hold data the viewer cannot see
    /// (<see cref="FormulaVariables.DrawBindingsHidden"/>: its weight is not Public, its pool filter may read hidden values by the B7 filter
    /// test, or the viewer's view may lack pieces or values). Like <see cref="PieceOutputInput"/> it is a marker: it hides no box of its own
    /// beyond the Draw box (the Draw variable is added too, so k and what reads it are masked), and masks the formula's working and errors.
    /// Static (pack and module), so the host and a guest agree.
    /// </summary>
    public const string DrawInput = "draw";

    /// <summary>B9 #55: the one line every output on drawn counters previews as before Apply, whoever views it ({0} = the property's name).</summary>
    public const string DrawnCountersText = "{0} of the drawn counters changes";

    /// <summary>
    /// B9 #55: true when any output acts on a draw's counters (any action): whether such an output fails, and its error, may follow which
    /// counters were drawn (a value expression reading a counter's count, a counter without the layer or mask). For such a formula the view
    /// before Apply comes from a shown run that does not act on the drawn counters (<see cref="RunRequest.SkipDrawOutputs"/>), so its boxes,
    /// result, working, status and Apply state never follow the split, and its errors are never shown to any viewer
    /// (<see cref="ErrorHiddenText"/>); the real run decides at Apply (<see cref="FormulaDialogModel.ApplyRefusal"/>). Static.
    /// </summary>
    public static bool DrawErrorsHidden(FormulaDef? f)
    {
        var draws = new HashSet<string>((f?.Bindings ?? new List<VariableBinding>()).Where(b => b is { Kind: BindingKind.Draw, Variable: not null })
            .Select(b => b.Variable), StringComparer.Ordinal);
        return draws.Count > 0 && (f!.Outputs ?? new List<FormulaOutput>())
            .Any(o => o is { Target: OutputTarget.Piece, PieceVariable: { } v } && draws.Contains(v));
    }

    /// <summary>B9 #55: true when the formula draws (has a Draw binding): in a batch chain every row after the first evaluated one is
    /// masked (<see cref="ChainHidden"/>), since it runs on a state that may carry an earlier row's split. Static, so host and guest agree.</summary>
    public static bool DrawsInChain(FormulaDef? f) => (f?.Bindings ?? new List<VariableBinding>()).Any(b => b is { Kind: BindingKind.Draw });

    /// <summary>
    /// B9 #55: the hidden set of a batch row after a row that draws: <paramref name="hidden"/> plus <see cref="DrawInput"/> and every Draw
    /// variable, and (the B7 fixpoint) every binding whose own expressions read a hidden one. Masked by the B7 one rule, the row then shows
    /// nothing that follows the earlier row's split; the host (or the live Apply) decides.
    /// </summary>
    public static HashSet<string> ChainHidden(FormulaDef f, IReadOnlySet<string> hidden)
    {
        var set = new HashSet<string>(hidden ?? new HashSet<string>(), StringComparer.Ordinal) { DrawInput };
        foreach (var b in f?.Bindings ?? new List<VariableBinding>())
            if (b is { Kind: BindingKind.Draw, Variable: not null }) set.Add(b.Variable);
        if (f != null) AddDerivedHidden(f, set);
        return set;
    }

    /// <summary>B9 #55: true for a draw key (<c>draw:{Var}#{i}</c>): pinned on the host or in the dialog, never sent, shown or re-rolled.</summary>
    public static bool IsDrawKey(string? key) => key != null && key.StartsWith("draw:", StringComparison.Ordinal);

    private static readonly IReadOnlySet<string> NoSides = new HashSet<string>();

    /// <summary>
    /// True when a viewer holding <paramref name="sides"/> may see this output's value (before and after): a viewer who sees everything
    /// (<see cref="HiddenValues.SeesEverything"/>: solo, every side held, the game is over) sees it; otherwise
    /// the viewer may edit its ledger value, and a keyed value is not hidden from it (<see cref="KeyedValues.HiddenFor"/>: a Private place,
    /// another side's keyed value). Decides the dialog's "(negative)" mark and the batch grids' ledger text.
    /// </summary>
    public static bool OutputShown(ModuleSession s, IReadOnlySet<string>? sides, OutputPreview o)
    {
        if (HiddenValues.SeesEverything(s.Game?.State, s.Rules, sides)) return true;
        if (o == null || !s.CanEditLedgerFor(o.Key, sides)) return false;
        if (o.ValueKey == null) return true;   // unkeyed: the ledger rule above
        if (s.Rules is not { } pack || s.Game?.State is not { } st) return false;
        var prop = (pack.Properties ?? new List<PropertyDef>()).FirstOrDefault(p => p != null && p.Id == o.PropertyId);
        return prop != null && !KeyedValues.HiddenFor(st, pack, sides, o.Key, prop);
    }

    /// <summary>
    /// The sides whose view the local dialogs mask for: null in solo (no masking); the viewer's sides in hot-seat and on the online host's
    /// screen; the guest's held sides (none before one is picked) for an online guest.
    /// </summary>
    public static IReadOnlySet<string>? ViewerSides(ModuleSession s) =>
        s.IsGuest ? s.GuestSides ?? NoSides : s.ViewSides;

    /// <summary>
    /// The sides a Piece binding's candidates are listed and resolved for (<see cref="RunRequest.PickSides"/>): the viewer's sides when the
    /// dialog runs on the full state (hot-seat, the online host's screen); null in solo and on an online guest, whose state is already its view.
    /// </summary>
    public static IReadOnlySet<string>? PickSides(ModuleSession s) => s.IsGuest ? null : s.ViewSides;

    /// <summary>The hidden inputs of a formula for the current viewer of <paramref name="s"/> (empty in solo). <paramref name="cache"/>: an
    /// aggregate verdict cache shared by the rows of one refresh (<see cref="NewCache"/>); one of another state is ignored; none: the state's shared cache (B19 #88).</summary>
    public static HashSet<string> HiddenFor(ModuleSession s, FormulaDef f, string? pieceId, AggregateVisibility.Cache? cache = null,
        bool staticAggregates = false) =>
        s.Rules is { } pack && s.Game?.State is { } st
            ? HiddenVariables(pack, s.Model, st, f, pieceId, ViewerSides(s), cache ?? AggregateVisibility.Shared(st, pack, s.Model), staticAggregates)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// B11 final review I1: true when the formula's outputs may change what a piece aggregate counts or reads: a Place or Remove output, or
    /// an output that writes a counter (Target Unit, Piece or Placed: a property write, SetLayer or SetMask; Reveal writes nothing). A batch
    /// row after the first of such a formula runs on the chain (the earlier rows' commands applied) but is masked on the state before the
    /// batch, so its aggregates are masked by the static rule instead (<see cref="FormulaDialogModel.StaticAggregates"/>): host and guest
    /// decide it from the pack and module alone.
    /// </summary>
    public static bool ChangesPieces(FormulaDef f) =>
        (f?.Outputs ?? new List<FormulaOutput>()).Any(o => o != null
            && (o.Action is OutputAction.Place or OutputAction.Remove
                || (o.Target is OutputTarget.Unit or OutputTarget.Piece or OutputTarget.Placed && o.Action != OutputAction.Reveal)));

    /// <summary>B11 final review I1: whether a batch row's aggregates are masked by the static rule: the formula changes pieces
    /// (<see cref="ChangesPieces"/>) and an earlier row of the chain was evaluated.</summary>
    public static bool StaticAggregatesInChain(FormulaDef f, bool earlierRowEvaluated) => earlierRowEvaluated && ChangesPieces(f);

    /// <summary>B11: one aggregate verdict cache for a refresh of many rows on the session's current state (null without a game); B19 #88: the state's shared cache, so refreshes on an unchanged state share their passes.</summary>
    public static AggregateVisibility.Cache? NewCache(ModuleSession s) =>
        s.Rules is { } pack && s.Game?.State is { } st ? AggregateVisibility.Shared(st, pack, s.Model) : null;   // B19 #88: shared across refreshes

    /// <summary>Masks a dialog model for the current viewer of <paramref name="s"/> on its current state: its hidden inputs, and whether the
    /// host calculates them (guest). The B11 aggregate verdict depends on the state, so every caller runs it again when the state may have
    /// changed: the single dialogs (FormulaWindow, the App's FormulaDialog, FormulaPreview) on each recalc, the batch grids
    /// (<see cref="BatchModel"/>, <see cref="MenuBatchModel"/>) on a viewer change, a state change (its object or
    /// <see cref="GameState.ChangeCount"/>) or an Invalidate, with one <see cref="NewCache"/> per refresh. The host masks a guest's intent
    /// afresh in <c>FormulaIntentRunner.Prepare</c> and a batch row again on the state it is applied to (<c>FormulaBatchRunner.LiveHidden</c>).</summary>
    public static void Configure(FormulaDialogModel m, ModuleSession s, AggregateVisibility.Cache? cache = null)
    {
        m.Hidden = HiddenFor(s, m.Formula, m.PieceId, cache, m.StaticAggregates);
        m.HostCalculates = s.IsGuest;
        m.PickSides = PickSides(s);
        var sides = ViewerSides(s);
        m.OutputVisible = sides == null ? null : o => OutputShown(s, sides, o);
    }

    /// <summary>
    /// The variables of <paramref name="f"/> whose value comes from data a viewer holding <paramref name="sides"/> may not see. Works on a
    /// full state and on a filtered one alike. Empty when the viewer sees everything (<see cref="HiddenValues.SeesEverything"/>: solo, every
    /// side held, or the game is over). Fails closed: a subject piece that is
    /// not in the state, or that the viewer cannot see, hides every Unit input. B11: a piece aggregate is hidden as
    /// <see cref="AggregateVisibility.Hidden"/> decides it for <paramref name="sides"/> on <paramref name="state"/>, with the run piece as
    /// its own piece (no run piece: a hex or attached call is hidden); <paramref name="cache"/> is an optional verdict cache of that state
    /// shared by a refresh or an intent. <paramref name="staticAggregates"/> (B11 final review I1: a batch row after the first of a formula
    /// that changes pieces): an aggregate is hidden by the static pre-B11 rule (<see cref="FormulaVariables.AggregateReadsHidden"/>) instead.
    /// </summary>
    public static HashSet<string> HiddenVariables(RulesPack pack, ModuleModel? model, GameState state, FormulaDef f, string? pieceId,
        IReadOnlySet<string>? sides, AggregateVisibility.Cache? cache = null, bool staticAggregates = false)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (pack == null || f == null || HiddenValues.SeesEverything(state, pack, sides)) return hidden;   // as PlayerView.For
        var holds = sides!.Contains;   // the viewer's held sides, as every HiddenValues caller takes them
        var access = new PieceAccess(state, pack, model, sides);
        var props = pack.Properties ?? new List<PropertyDef>();
        PropertyDef? PropById(string? id) => id == null ? null : props.FirstOrDefault(p => p != null && p.Id == id);
        bool PropPrivate(string? prop) => !PropertyFacts.IsPublic(pack, PropById(prop));   // computed from hidden data: Private
        // B22 review C2: a run piece masked from the viewer (as PlayerView masks it: an active mask or hide, a side not held) is a nameless
        // placeholder with no values in the viewer's view: every value of it is hidden, Public ones too. Before B22 a viewer never ran a
        // formula on such a counter (it may not act for it); a sealed question asks another side on it.
        var runPieceMasked = pieceId != null && RunPieceMasked(state, access, pieceId);
        // A value of the run piece (null property: any of its values) is hidden: the piece is not in the state, the viewer cannot see it, it
        // is masked from the viewer, or HiddenValues hides that value of a piece of its side.
        bool RunPieceValueHidden(PropertyDef? prop)
        {
            if (!state.Pieces.TryGetValue(pieceId!, out var p) || p == null || !access.CanSee(pieceId) || runPieceMasked) return true;
            try { return HiddenValues.PieceValueHidden(pack, prop, access.SideOf(p), holds); }
            catch (Exception) { return true; }   // fail closed
        }
        // The run piece's private values are hidden (no piece: a table read is the printed cell).
        bool RunPieceHidden() => pieceId != null && RunPieceValueHidden(null);
        // A table read of the run piece's own row may be a non-Public override: hidden as a Private Unit read is.
        bool TableHidden(string? tableId) => tableId != null && Quartermaster.Rules.Tables.CellOverrideFacts.HiddenOverride(pack, tableId) && RunPieceHidden();
        // A unit-less run has no unit values to read.
        bool UnitHidden(string? prop) => pieceId != null && RunPieceValueHidden(PropById(prop));
        // A holder's value of a property (null: the whole key) as HiddenValues decides it; no holder named reads the Global holder.
        bool HolderHidden(string? holderId, PropertyDef? prop) =>
            holderId != null && HiddenValues.HolderValueHidden(state, pack, holderId, prop, holds);   // the owner as the state has it (B9)
        foreach (var b in f.Bindings ?? new List<VariableBinding>())
        {
            if (b?.Variable == null) continue;
            var isHidden = b.Kind switch
            {
                BindingKind.Unit => UnitHidden(b.Property),
                // B9 #13b: a holder picker's candidates are the viewer's or no side's (its fixed holder, if any, is not used)
                BindingKind.Holder => !HolderChoices.IsPicker(b) && HolderHidden(b.HolderId, PropById(b.Property)),
                BindingKind.Table => TableHidden(b.TableId),   // otherwise decided below
                _ => false,   // Global is public; Input, Roll, Location and Moved are the player's own; Piece is decided below
            };
            if (isHidden) hidden.Add(b.Variable);
        }
        // holder(H, P) in the formula's own expressions reads the holder as a Holder binding would; an unresolvable call fails closed.
        if (FormulaVariables.HolderReads(f).Any(r => r.Holder == null || pack.HolderByName(r.Holder) is not { } h
                || HolderHidden(h.Id, r.Property == null ? null : pack.PropertyByName(r.Property))))
            hidden.Add(HolderCallInput);
        // Aggregates read every piece, hidden or not (B11): hidden when the one verdict says a call may count a counter this viewer cannot
        // see or read a value it cannot see (only from what the viewer sees and pack facts, so a guest's view gives the host's answer).
        // A batch row after the first of a formula that changes pieces runs on a state this one is not: the static rule (I1).
        var self = pieceId != null && state.Pieces.TryGetValue(pieceId, out var runPiece) ? runPiece : null;
        var mayHide = PieceAccess.PiecesMayHide(pack, model, sides);
        // B23: the formula's calls share one cache when the caller gave none (a call with the same filter reuses the pass)
        var aggReads = staticAggregates ? null : FormulaVariables.AggregateReads(f);
        if (aggReads is { Count: > 1 } && cache == null) cache = new AggregateVisibility.Cache(state, pack, model);
        if (staticAggregates
                ? FormulaVariables.AggregateReadsHidden(pack, f, mayHide)
                : aggReads!.Any(r =>
                    AggregateVisibility.Hidden(state, pack, model, sides, r.Function, r.Property, r.Filter, self, cache, r.Relation)))
            hidden.Add(AggregateCallInput);
        // B15 #102: runs() counts the run piece's applied runs, which a view keeps only for a visible piece of a held side (the view refuses
        // the count otherwise), so the count is the host's to decide as RunIndex decides it on a view.
        // B21 #96: a keyed runs() counts other counters' runs, so a player view never works it out
        if (FormulaVariables.CallsRuns(f) && (RunsHidden() || FormulaVariables.CallsKeyedRuns(f))) hidden.Add(RunsCallInput);
        bool RunsHidden()
        {
            if (pieceId == null || !state.Pieces.TryGetValue(pieceId, out var p) || p == null || !access.CanSee(pieceId)) return true;
            try { return access.SideOf(p) is not { } side || !holds(side); }
            catch (Exception) { return true; }   // fail closed
        }
        // lookup() of a table a non-Public property overrides reads the run piece's value, as a Table binding does.
        // Cheapest first: a pack with no hidden override (most packs) never parses the formula's expressions for lookup() calls.
        if (Quartermaster.Rules.Tables.CellOverrideFacts.AnyHidden(pack) && RunPieceHidden()
            && FormulaVariables.TablesRead(f).Any(t => FormulaVariables.LookupHidden(pack, t))) hidden.Add(TableCallInput);
        // B6: keyed(P, key[, H]) reads a keyed value as PlayerView and keyed() on a view decide; a place output's working shows its Before.
        // Packs without keyed properties (most packs) never parse the formula for keyed() calls.
        if (props.Any(KeyedFacts.IsKeyed))
            AddKeyedHidden(pack, f, hidden, pieceId, UnitHidden, HolderHidden, holds);
        // A computed property built from hidden data shows that data wherever it is read: through a binding of any kind (the viewer's own
        // unit and the global holder included) or a variable, which is hidden itself, and through holder(H, P), which hides like a hidden holder.
        hidden.UnionWith(FormulaVariables.ComputedHiddenVariables(pack, f));
        // A picked piece's non-Public property: the pick is the viewer's own, its value is the host's (the cheapest safe rule).
        // A masked pick (any property) once the viewer's view may lack pieces or values: the same static rule as the aggregates.
        hidden.UnionWith(FormulaVariables.PieceBindingsHidden(pack, f, mayHide));
        // B9 #55: a draw over a pool the viewer may not fully see masks its Draw box (k follows the hidden weights) and the formula.
        foreach (var v in FormulaVariables.DrawBindingsHidden(pack, f, mayHide)) { hidden.Add(v); hidden.Add(DrawInput); }
        if (FormulaVariables.ComputedHolderCallHidden(pack, f)) hidden.Add(HolderCallInput);
        // An output acting on a picked piece (B3): its working and errors show the target's values, name and layer levels. Hidden when an
        // output writes a non-Public property, or (the viewer's view may lack pieces or values) the formula has any Piece output, write or effect.
        var pieceOutputs = (f.Outputs ?? new List<FormulaOutput>()).Where(o => o is { Target: OutputTarget.Piece }).ToList();
        if (pieceOutputs.Count > 0 && (mayHide || pieceOutputs.Any(o => o.Action == OutputAction.Write && PropPrivate(o.Property))))
            hidden.Add(PieceOutputInput);
        if (runPieceMasked)
        {
            hidden.Add(MaskedPieceInput);
            // Every read that may follow the counter fails closed (its aggregate, table, keyed and runs entries, so guards over them are too).
            if (FormulaVariables.AggregateReads(f).Count > 0) hidden.Add(AggregateCallInput);
            if (FormulaVariables.TablesRead(f).Count > 0) hidden.Add(TableCallInput);
            if (FormulaVariables.KeyedReads(f).Count > 0) hidden.Add(KeyedCallInput);
            if (FormulaVariables.CallsRuns(f)) hidden.Add(RunsCallInput);
        }
        if (hidden.Count > 0)
            foreach (var b in f.Bindings ?? new List<VariableBinding>())
                if (b is { Kind: BindingKind.Table, Variable: not null }) hidden.Add(b.Variable);
        AddDerivedHidden(f, hidden);
        return hidden;
    }

    /// <summary>B22 review C2: true when <paramref name="pieceId"/> is masked from the viewer of <paramref name="access"/> as
    /// <see cref="PlayerView"/> masks it: an active Obscurable or Hideable on a piece of a side the viewer does not hold. Fails closed.</summary>
    private static bool RunPieceMasked(GameState state, PieceAccess access, string pieceId)
    {
        if (!state.Pieces.TryGetValue(pieceId, out var p) || p == null) return false;   // a missing piece hides every Unit value anyway
        try { return access.NotHeld(access.SideOf(p)) && PieceAccess.Masking(p) is not { Hidden: false, Mask: null }; }
        catch (Exception) { return true; }   // fail closed
    }

    /// <summary>
    /// B7, the last step of <see cref="HiddenVariables"/>: a fixpoint over the bindings. A binding of any kind but Piece whose own expressions
    /// (<see cref="FormulaVariables.Sources"/>: auto value, "Only when", dice count, row/column) read hidden data
    /// (<see cref="SourceReadsHidden"/>: a hidden variable, or a holder(), aggregate, lookup() or keyed() call once such a read is hidden) is
    /// hidden too, since its value would show that data. A Piece binding is the viewer's own pick and stays open. For an Input only its auto
    /// value counts: its value is typed by the viewer, and an "Only when" over hidden data makes it a host guard
    /// (<see cref="GuardsOnHidden"/>: always open, always filled, the engine decides whether it is used).
    /// </summary>
    private static void AddDerivedHidden(FormulaDef f, HashSet<string> hidden)
    {
        if (hidden.Count == 0) return;
        var reads = new List<(string Variable, List<Quartermaster.Rules.Expr.Expr> Sources)>();
        foreach (var b in f.Bindings ?? new List<VariableBinding>())
        {
            if (b?.Variable == null || FormulaVariables.PicksPiece(b) || HolderChoices.IsPicker(b) || hidden.Contains(b.Variable)) continue;   // a pick stays open
            var parsed = new List<Quartermaster.Rules.Expr.Expr>();
            foreach (var src in b.Kind == BindingKind.Input ? new[] { b.AutoValue } : FormulaVariables.Sources(b).ToArray<string?>())
                if (Parse(src) is { } e) parsed.Add(e);
            if (parsed.Count > 0) reads.Add((b.Variable, parsed));
        }
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (variable, sources) in reads)
                if (!hidden.Contains(variable) && sources.Any(e => ReadsHidden(e, hidden, variables: true))) changed |= hidden.Add(variable);
        }
    }

    /// <summary>
    /// The one test of whether an expression of a formula reads data hidden from the viewer, given the formula's hidden entries
    /// (<see cref="HiddenVariables"/>): it names a hidden variable (when <paramref name="variables"/>), or it makes a holder(H, P) call while
    /// <see cref="HolderCallInput"/> is hidden, a piece aggregate while <see cref="AggregateCallInput"/> is, a lookup() while
    /// <see cref="TableCallInput"/> is, a keyed() read while <see cref="KeyedCallInput"/> is, or (B15) a runs() call while <see cref="RunsCallInput"/> is. Conservative: any such call counts once its
    /// entry is hidden. Used by the derived-binding fixpoint and by <see cref="GuardsOnHidden"/>. An expression that does not parse never runs.
    /// </summary>
    public static bool SourceReadsHidden(string? src, IReadOnlySet<string> hidden, bool variables = true) =>
        hidden is { Count: > 0 } && Parse(src) is { } e && ReadsHidden(e, hidden, variables);

    private static bool ReadsHidden(Quartermaster.Rules.Expr.Expr e, IReadOnlySet<string> hidden, bool variables) =>
        (variables && Parser.Variables(e).Any(hidden.Contains))
        || (hidden.Contains(HolderCallInput) && ExprFacts.HolderReads(e).Count > 0)
        || (hidden.Contains(AggregateCallInput) && ExprFacts.AggregateReads(e).Count > 0)
        || (hidden.Contains(TableCallInput) && ExprFacts.LookupTables(e).Count > 0)
        || (hidden.Contains(KeyedCallInput) && ExprFacts.KeyedReads(e).Count > 0)
        || (hidden.Contains(RunsCallInput) && ExprFacts.CallsFunction(e, "runs"))
        || (hidden.Contains(MaskedPieceInput) && ReadsPiece(e));

    /// <summary>B22 review C2: the expression calls a function whose value may follow the run piece, or a piece aggregate.</summary>
    private static bool ReadsPiece(Quartermaster.Rules.Expr.Expr e) =>
        PieceFunctions.Any(fn => ExprFacts.CallsFunction(e, fn)) || ExprFacts.AggregateReads(e).Count > 0;

    private static Quartermaster.Rules.Expr.Expr? Parse(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try { return Parser.Parse(src); }
        catch (ParseError) { return null; }
    }

    /// <summary>
    /// B6: adds <see cref="KeyedCallInput"/> when any keyed() read of the formula may be hidden from the viewer, every binding whose own
    /// expressions (auto value, row/column, "Only when", dice count) make such a read (its value would show it), and
    /// <see cref="PlaceOutputInput"/> when an output writes a place the viewer may not see. The rule is the one of <see cref="PlayerView"/> and
    /// keyed() on a view (<see cref="HiddenValues.PlaceHidden"/>): a place that is not Public is hidden from every viewer not holding every
    /// side, except (B19) from the holders of its owning side; a named holder hides as a Holder
    /// binding does; a run piece's value hides as a Unit binding does; an unknown property or holder fails closed.
    /// </summary>
    private static void AddKeyedHidden(RulesPack pack, FormulaDef f, HashSet<string> hidden, string? pieceId,
        Func<string?, bool> unitHidden, Func<string?, PropertyDef?, bool> holderHidden, Func<string, bool> holds)
    {
        // B19 #91: a place the viewer may not see (not Public, and its owning side, if any, not held)
        bool PrivatePlace(PropertyDef? p) => KeyedFacts.IsPlace(p) && HiddenValues.PlaceHidden(pack, p, holds);
        bool ReadHidden((string Property, string? Holder, Quartermaster.Rules.Expr.Expr Key) r)
        {
            if (pack.PropertyByName(r.Property ?? "") is not { } def) return true;   // fail closed
            if (PrivatePlace(def)) return true;
            if (r.Holder != null) return pack.HolderByRef(r.Holder) is not { } h || holderHidden(h.Id, def);
            if (def.Scope == PropertyScope.Pieces || (def.Scope == PropertyScope.Both && pieceId != null)) return unitHidden(def.Id);   // the run piece's value
            return false;   // the Global holder's value of a Public or Private non-place property: public, as a Global binding
        }
        bool SourceHidden(string? src)
        {
            if (string.IsNullOrWhiteSpace(src)) return false;
            try { return ExprFacts.KeyedReads(Parser.Parse(src)).Any(ReadHidden); }
            catch (ParseError) { return false; }   // never runs
        }
        // A Piece binding's filter or an Input's choices filter reads each candidate (not the run piece): any keyed() read of a value that is
        // not Public or of a named holder may be hidden there (fails closed, as an aggregate's filter does).
        bool FilterHidden(string? src)
        {
            if (string.IsNullOrWhiteSpace(src)) return false;
            try
            {
                // a place is the Global holder's, the same for every candidate: hidden as the place rule says (B19: its owner sees it)
                return ExprFacts.KeyedReads(Parser.Parse(src)).Any(k => k.Holder != null
                    || pack.PropertyByName(k.Property ?? "") is not { } d || (KeyedFacts.IsPlace(d) ? PrivatePlace(d) : !PropertyFacts.IsPublic(pack, d)));
            }
            catch (ParseError) { return false; }   // never runs
        }
        if (FormulaVariables.KeyedReads(f).Any(ReadHidden)
            || (f.Bindings ?? new List<VariableBinding>()).Any(b => b != null && (FilterHidden(b.PieceFilter) || FilterHidden(b.ChoicesFilter))))
            hidden.Add(KeyedCallInput);
        if (hidden.Contains(KeyedCallInput))
            foreach (var b in f.Bindings ?? new List<VariableBinding>())
                if (b?.Variable != null && FormulaVariables.Sources(b).Any(SourceHidden))
                    hidden.Add(b.Variable);
        var props = pack.Properties ?? new List<PropertyDef>();
        if ((f.Outputs ?? new List<FormulaOutput>()).Any(o => o is { Action: OutputAction.Write, Property: not null }
                && PrivatePlace(props.FirstOrDefault(p => p != null && p.Id == o.Property))))
            hidden.Add(PlaceOutputInput);
    }

    /// <summary>
    /// B7: what a batch grid row shows as the writes of a run before Apply (<see cref="DialogView.ShownTrace"/>, never the real run). An
    /// output the viewer may not see, and every output of a masked run (<see cref="DialogView.Masked"/>: its values could show the hidden
    /// data, or change with it as the viewer retypes a value), shows only its name: <c>{Prop} changes (hidden)</c>.
    /// </summary>
    public static string LedgerPreview(ModuleSession s, DialogView dv)
    {
        var sides = ViewerSides(s);
        return string.Join("; ", OutputLines(dv.ShownTrace, dv.Masked, o => OutputShown(s, sides, o), s.Rules));
    }

    /// <summary>
    /// The writes of a run as a viewer is shown them before Apply (<see cref="LedgerPreview"/>, <see cref="DialogView.OutputLines"/>): each
    /// output the viewer may see (<paramref name="shown"/>) of an unmasked run as <c>{Prop} {before} → {after}</c>, any other as
    /// <c>{Prop} changes (hidden)</c>. B9 #55: the outputs on a draw's counters (<see cref="OutputPreview.Draw"/>), masked or not, become one
    /// line per Draw variable and property, <see cref="DrawnCountersText"/>, so nothing shows which counters were drawn. A shown run that does
    /// not act on the drawn counters (<see cref="RunRequest.SkipDrawOutputs"/>) gets the same line for each write output on a Draw variable
    /// that drew (k above 0), its property named from <paramref name="pack"/>. Empty for a run with an error or no result.
    /// </summary>
    public static IReadOnlyList<string> OutputLines(FormulaTrace t, bool masked, Func<OutputPreview, bool> shown, RulesPack? pack = null)
    {
        if (t == null || t.Error != null || t.Result == null) return Array.Empty<string>();
        var lines = new List<string>();
        var drawn = new HashSet<(string, string?)>();
        foreach (var o in t.Outputs)
        {
            if (o == null) continue;
            if (o.Draw != null)
            {
                if (drawn.Add((o.Draw, o.PropertyId))) lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, DrawnCountersText, o.PropertyName));
                continue;
            }
            lines.Add(!masked && shown(o)
                ? $"{o.PropertyName} {Num(o.Before)} → {Num(o.After)}"
                : $"{o.PropertyName} changes ({ModuleSession.HiddenText})");
        }
        foreach (var fo in t.Formula?.Outputs ?? new List<FormulaOutput>())
        {
            if (fo is not { Action: OutputAction.Write, Target: OutputTarget.Piece, PieceVariable: { } dv, Property: { } prop }) continue;
            if (t.Formula!.Bindings.FirstOrDefault(b => b?.Variable == dv)?.Kind != BindingKind.Draw) continue;
            var k = t.Variables.FirstOrDefault(v => v?.Variable == dv);
            if (k is not { Skipped: false, Value: { Kind: ValueKind.Number } kv } || kv.Number <= 0) continue;
            if (drawn.Add((dv, prop)))
                lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, DrawnCountersText, pack?.ById<PropertyDef>(prop)?.Name ?? prop));
        }
        return lines;
    }

    /// <summary>B7: whether a batch grid row says "goes negative" before Apply: only for an unmasked run whose visible write goes below zero
    /// (<see cref="DialogView.ShownTrace"/>; a masked run never previews it, as the dialog's "(negative)" mark).</summary>
    public static bool GoesNegativePreview(ModuleSession s, DialogView dv)
    {
        if (dv.Masked) return false;
        var t = dv.ShownTrace;
        var sides = ViewerSides(s);
        return t.Error == null && t.Outputs.Any(o => o.Draw == null && o.After < 0 && OutputShown(s, sides, o));   // B9 #55: never a drawn counter
    }

    /// <summary>B7: the run a batch chain applies to its clone for the rows after this one, and draws a roll group's dice from, before Apply:
    /// the run the viewer is shown (<see cref="DialogView.ShownTrace"/>; the engine's expected run in the manual modes), so a later row never
    /// shows whether an earlier row's hidden check passed. The live Apply re-runs every row on the real state.</summary>
    public static FormulaTrace? ChainPreview(FormulaDialogModel m, DialogView dv) =>
        dv.CanApply ? dv.ShownTrace : m.Checked ? m.LastExpected : null;

    /// <summary>B7: the dice a preview verdict sends a guest: none for a masked run (<paramref name="hidden"/> not empty); they stay pinned on the
    /// host, so the Apply uses them and asking again rolls nothing new.</summary>
    /// <remarks>B9 #55: never a draw key (<see cref="IsDrawKey"/>): the draw dice stay on the host, for every sender.</remarks>
    public static Dictionary<string, IReadOnlyList<int>>? PreviewRolls(FormulaDialogModel m, IReadOnlySet<string> hidden) =>
        hidden.Count > 0 ? null : m.PinnedRolls.Where(kv => !IsDrawKey(kv.Key))
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyList<int>)kv.Value.ToList(), StringComparer.Ordinal);

    /// <summary>
    /// B7: the values a preview verdict sends back, read from the run the sender is shown (<see cref="DialogView.ShownTrace"/>, or the
    /// expected run in the manual modes): every visible variable's value, never a hidden one, never a host guard's
    /// (<see cref="GuardsOnHidden"/>: whether it has a value says whether its hidden guard holds; the sender keeps what it typed), and for a
    /// masked run never a Roll variable's (its dice are not sent before Apply, <see cref="PreviewRolls"/>).
    /// </summary>
    public static Dictionary<string, string> PreviewValues(FormulaDef f, FormulaTrace source, IReadOnlySet<string> hidden)
    {
        var guards = GuardsOnHidden(f, hidden);
        var rolls = hidden.Count == 0 ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>((f.Bindings ?? new List<VariableBinding>()).Where(b => b is { Kind: BindingKind.Roll, Variable: not null })
                .Select(b => b.Variable), StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in source.Variables)
            if (v?.Variable != null && !hidden.Contains(v.Variable) && !guards.Contains(v.Variable) && !rolls.Contains(v.Variable) && v.Value is { } val)
                values[v.Variable] = FormulaDialogModel.ExactText(val);
        return values;
    }

    private static string Num(double d) => d.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The entry <see cref="GuardsOnHidden"/> adds when the formula's precondition depends on hidden data (not a variable name).</summary>
    public const string PreconditionGuard = "(precondition)";

    /// <summary>
    /// B7: <paramref name="req"/> as the player who cannot see <paramref name="hidden"/> is shown it, when the formula's precondition or a
    /// binding's "Only when" reads that data (<see cref="GuardsOnHidden"/>): the precondition ignored, each typed guard box (an Input or a
    /// pick that is not itself hidden) resolved as if its guard held, and (B16 #100) every guarded binding undecided for the Inputs it feeds.
    /// Null when nothing is guarded by hidden data in a way that changes the run.
    /// </summary>
    public static RunRequest? Guarded(FormulaDef f, IReadOnlySet<string> hidden, RunRequest req)
    {
        if (hidden.Count == 0) return null;
        var guards = GuardsOnHidden(f, hidden);
        if (guards.Count == 0) return null;
        HashSet<string>? force = null;
        foreach (var b in f.Bindings)
            if ((b is { Kind: BindingKind.Input } || FormulaVariables.PicksPiece(b) || HolderChoices.IsPicker(b)) && b.Variable is { } v && !hidden.Contains(v) && guards.Contains(v))
                (force ??= new HashSet<string>(StringComparer.Ordinal)).Add(v);
        var pre = guards.Contains(PreconditionGuard);
        var undecided = UndecidedWhen(f, guards);
        return force == null && !pre && undecided == null ? null : req with { IgnorePrecondition = pre, ForceWhen = force, UndecidedWhen = undecided };
    }

    /// <summary>
    /// B16 review I1: the variables of <paramref name="f"/> run on <paramref name="pieceId"/> hidden from at least one side of the pack (the
    /// union of each side's own view), for a pass every seat may watch, such as the Fully automatic phase start. Empty without a "Only when"
    /// in the formula (nothing to guard) or without sides.
    /// </summary>
    public static HashSet<string> HiddenFromAnySide(ModuleSession s, FormulaDef f, string? pieceId)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (s.Rules is not { } pack || s.Game?.State is not { } st) return hidden;
        if (!f.Bindings.Any(b => b != null && !string.IsNullOrWhiteSpace(b.When))) return hidden;
        foreach (var side in pack.Sides ?? new List<SideDef>())
            if (side?.Id is { } id)
                hidden.UnionWith(HiddenVariables(pack, s.Model, st, f, pieceId, new HashSet<string>(StringComparer.Ordinal) { id }));
        return hidden;
    }

    /// <summary>B16 #100: the bindings of <paramref name="guards"/> (<see cref="GuardsOnHidden"/>, the precondition left out) for
    /// <see cref="RunRequest.UndecidedWhen"/>: only those whose row, column, dice count or draw count reads an Input of the formula, the
    /// only way a guard can leave an Input "not used" (B16 review M2: no extra shown run otherwise); null when none.</summary>
    public static IReadOnlySet<string>? UndecidedWhen(FormulaDef f, IReadOnlySet<string> guards)
    {
        HashSet<string>? set = null;
        var bindings = f?.Bindings ?? new List<VariableBinding>();
        foreach (var g in guards)
        {
            if (g == PreconditionGuard || bindings.FirstOrDefault(b => b?.Variable == g) is not { } b) continue;
            var feeds = b.Kind switch
            {
                BindingKind.Table => new[] { b.RowExpr, b.ColExpr },
                BindingKind.Roll => new[] { b.DiceCountExpr },
                BindingKind.Draw => new[] { b.DrawCount },
                _ => Array.Empty<string?>(),
            };
            foreach (var src in feeds)
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                IReadOnlyList<string> vars;
                try { vars = Parser.Variables(Parser.Parse(src)); }
                catch (ParseError) { continue; }   // never runs
                if (vars.Any(v => bindings.Any(x => x is { Kind: BindingKind.Input } && x.Variable == v)))
                    (set ??= new HashSet<string>(StringComparer.Ordinal)).Add(g);
            }
        }
        return set;
    }

    /// <summary>
    /// The bindings whose "Only when" condition depends on data the viewer may not see, plus <see cref="PreconditionGuard"/> when the
    /// precondition does: the condition reads a <paramref name="hidden"/> variable, or one whose own guard, auto value or table key does
    /// (transitively), or (when <see cref="HolderCallInput"/> is hidden) any holder(H, P) call along the way, or (when
    /// <see cref="AggregateCallInput"/> is hidden) any piece aggregate along the way, or (when <see cref="TableCallInput"/> is hidden) any lookup() call,
    /// or (when <see cref="PieceOutputInput"/> is hidden) any Piece variable a Piece output acts on. A viewer without the data cannot decide such a guard,
    /// so an online guest's dialog leaves it to the host; and for every masked viewer such a typed box is a host guard (B7: always open,
    /// always to be filled, whatever the guard says; see <see cref="FormulaDialogModel"/>). Conservative: any holder() call, aggregate or lookup() counts once one is hidden.
    /// Empty when nothing is hidden.
    /// </summary>
    public static HashSet<string> GuardsOnHidden(FormulaDef f, IReadOnlySet<string> hidden)
    {
        var guards = new HashSet<string>(StringComparer.Ordinal);
        if (f == null || hidden == null || hidden.Count == 0) return guards;
        // A Piece output whose data may be hidden: the variables naming its target are read on the host (a guest's view may lack the target or
        // its values), so a guard reaching one is the host's to decide, as a guard reaching a holder() call is when HolderCallInput is hidden.
        var targetVars = hidden.Contains(PieceOutputInput)
            ? new HashSet<string>((f.Outputs ?? new List<FormulaOutput>()).Where(o => o is { Target: OutputTarget.Piece, PieceVariable: not null })
                .Select(o => o.PieceVariable!), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        bool HasHiddenCall(string? src) => SourceReadsHidden(src, hidden, variables: false);
        bool Reaches(string? cond)
        {
            if (string.IsNullOrWhiteSpace(cond)) return false;
            IReadOnlyList<string> vars;
            try { vars = Parser.Variables(Parser.Parse(cond)); }
            catch (ParseError) { return false; }   // never runs
            if (HasHiddenCall(cond)) return true;
            foreach (var v in FormulaVariables.Reach(f, vars))
            {
                if (hidden.Contains(v) || targetVars.Contains(v)) return true;
                if ((f.Bindings ?? new List<VariableBinding>()).FirstOrDefault(b => b?.Variable == v) is { } b && FormulaVariables.Sources(b).Any(HasHiddenCall))
                    return true;
            }
            return false;
        }
        foreach (var b in f.Bindings ?? new List<VariableBinding>())
            if (b?.Variable != null && Reaches(b.When)) guards.Add(b.Variable);
        if (Reaches(f.Precondition)) guards.Add(PreconditionGuard);
        return guards;
    }

    /// <summary>
    /// Online guest: sends the dialog's typed values (or Calculate) to the host through the port, waits for its verdict and shows it on
    /// the model. Nothing is computed locally from hidden data; the verdict carries states, never values.
    /// </summary>
    /// <param name="preview">The guest's Calculate: the host only runs it and sends back the visible values and its (pinned) dice.</param>
    public static async Task<FormulaVerdict> SendAsync(IActionPort port, FormulaDialogModel m, string? runId, bool calculate, bool preview = false)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(m);
        var verdict = await port.ApplyFormulaAsync(m.Intent(runId, calculate, preview)).ConfigureAwait(true)
            ?? FormulaVerdict.Refused(GuestSession.NoAnswerText);
        m.ApplyVerdict(verdict);
        return verdict;
    }
}
