using System.Globalization;
using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Render;

/// <summary>One row of the batch grid. Wrong[i] is true when Cells[i] (in <see cref="BatchModel.Variables"/> order) fails the check.</summary>
public sealed record BatchRowView(string? PieceId, string Label, IReadOnlyList<string> Cells, IReadOnlyList<bool> Wrong, string Result,
    string LedgerText, string Exceptions, bool Applied, bool CanApply);

/// <summary>
/// UI-free model of the batch grid: one row per unit of a pending run. Each row owns a <see cref="FormulaDialogModel"/> built on demand,
/// so a 1,200-unit run only pays for the rows that are shown or acted on. Applying goes through
/// <see cref="PhaseController.ApplyFormula"/> (or the action port's <see cref="IActionPort.ApplyTrace"/>) with the row's expected engine
/// run, so a wrong typed value never reaches the ledger.
/// </summary>
public sealed class BatchModel(ModuleSession s, Func<string?, string?, FormulaTrace, bool, bool> apply, string runId) : IBatchRows
{
    public BatchModel(ModuleSession s, PhaseController phases, string runId) : this(s, phases.ApplyFormula, runId) { }

    public BatchModel(ModuleSession s, IActionPort actions, string runId) : this(s, actions.ApplyTrace, runId) { _port = actions; }

    private readonly IActionPort? _port;

    /// <summary>
    /// True for an online guest's grid: rows are sent to the host as formula intents (<see cref="SendRowsAsync"/>) and hidden cells read
    /// <see cref="FormulaMasking.HostCalculatesText"/>. The local Calculate / Apply members then do nothing useful (a guest has no
    /// hidden data and cannot write the ledger).
    /// </summary>
    public bool HostCalculates => _port?.IsRemote == true;

    /// <summary>The viewer the row models were masked for (reference compare: a new view set means a new viewer).</summary>
    private object? _maskedFor;

    /// <summary>B11 (T2 review I2): the state the row models were masked on, as (object, <see cref="GameState.ChangeCount"/>): an aggregate
    /// verdict depends on the state (a captive, the run piece's hex or chart), so a state change masks every row again. Null after
    /// <see cref="Invalidate"/>.</summary>
    private (GameState State, long Change)? _maskedOn;

    private readonly Dictionary<int, FormulaDialogModel> _models = new();
    private readonly Dictionary<int, BatchRowView> _views = new();
    private readonly Dictionary<int, BatchRowView> _appliedSnapshots = new();
    private Dictionary<string, List<string>>? _warningsByPiece;
    private FormulaRunner? _runner;

    private PendingRun? Run => s.Game?.State.Pending.FirstOrDefault(r => r != null && r.Id == runId && r.Units != null);

    private RulesPack? _formulaPack;
    private string? _formulaId;
    private FormulaDef? _formula;
    private IReadOnlyList<string>? _variables;

    /// <summary>Cached per (rules pack, formula id): rules edits and different runs recompute it, row access does not.</summary>
    private FormulaDef? Formula
    {
        get
        {
            if (Run is not { } r || s.Rules is not { } pack) return null;
            if (!ReferenceEquals(_formulaPack, pack) || _formulaId != r.FormulaId)
            {
                _formulaPack = pack;
                _formulaId = r.FormulaId;
                _formula = pack.ById<FormulaDef>(r.FormulaId);
                _variables = null;
            }
            return _formula;
        }
    }

    /// <summary>Number of per-row models built so far (tests: laziness).</summary>
    internal int BuiltCount => _models.Count;

    public IReadOnlyList<string> Variables =>
        Formula is { } f ? _variables ??= f.Bindings.Select(b => b.Variable).ToList() : Array.Empty<string>();

    /// <summary>
    /// The dropdown of a column: an Input's keys (its own Choices, or the table keys it indexes), or a Piece binding's candidate labels as
    /// the viewer sees them (<see cref="FormulaMasking.PickSides"/>; without a row in label order, see <see cref="ChoicesFor(string, int)"/>). Null: free text (also for range keys).
    /// </summary>
    public IReadOnlyList<string>? ChoicesFor(string variable) => ChoicesFor(variable, null);

    /// <summary>
    /// As <see cref="ChoicesFor(string)"/> for one row: a Piece column's candidates are listed for that row's unit (its hex first; a "same hex"
    /// binding only the other pieces in its hex), as the row's dialog model and the host list them.
    /// </summary>
    public IReadOnlyList<string>? ChoicesFor(string variable, int row) => ChoicesFor(variable, Unit(row)?.PieceId);

    private IReadOnlyList<string>? ChoicesFor(string variable, string? runPieceId)
    {
        if (Formula is not { } f || s.Rules is not { } pack) return null;
        var binding = f.Bindings.FirstOrDefault(b => b?.Variable == variable);
        if (FormulaVariables.PicksPiece(binding)) return PieceLabels(pack, f, binding!, runPieceId);
        // B9 #13b: a holder picker lists the dumps the seat may act on now (the same list for every row: it does not depend on the unit)
        if (HolderChoices.IsPicker(binding) && s.Game?.State is { } hs)
            return Cached(pack, f, variable, null,
                () => HolderChoices.For(hs, pack, binding!, FormulaMasking.PickSides(s)).Select(c => c.Label).ToList());
        // A choices table (B4): the keys left by its filter for this row's counter (every key without a row), listed on the seat's own view
        // (as Piece candidates are), so the list never reflects data that seat cannot see.
        if (binding is { Kind: BindingKind.Input } input && !string.IsNullOrWhiteSpace(input.ChoicesTable) && s.Game?.State is { } st)
            return Cached(pack, f, variable, runPieceId, () =>
            {
                var sides = FormulaMasking.PickSides(s);
                if (sides == null || st.IsPlayerView) return InputChoices.For(st, pack, s.Model, f, variable, runPieceId);
                // B22 #106: a filter reading nothing the seat lacks is listed on the full state; otherwise one view serves every row
                if (!ChooserViews.Needed(pack, s.Model, input.ChoicesFilter, sides))
                    return InputChoices.For(st, pack, s.Model, f, variable, runPieceId, keepMissing: true);
                return InputChoices.For(_chooserViews.For(st, pack, s.Model, sides), pack, s.Model, f, variable, runPieceId);
            });
        return KeyChoices.For(pack, f, variable);
    }

    /// <summary>True for a column whose cell is a dropdown: an Input with keys, or a Piece binding or holder picker (even while it has no candidate).</summary>
    public bool IsChoiceColumn(string variable) =>
        Formula is { } f && (f.Bindings.Any(b => (FormulaVariables.PicksPiece(b) || HolderChoices.IsPicker(b)) && b.Variable == variable)
            || ChoicesFor(variable) is { Count: > 0 });

    private readonly Dictionary<(string Variable, string? RunPiece), IReadOnlyList<string>?> _pieceLabels = new();

    /// <summary>B22 #106: the seat's view, built once per state for every row and column.</summary>
    private readonly ChooserViewCache _chooserViews = new();
    private object? _pieceLabelsKey;

    /// <summary>A Piece column's labels for a run piece (null: the column's, in label order), cached per (state object, its fingerprint, rules
    /// pack, formula, viewer's sides).</summary>
    private IReadOnlyList<string> PieceLabels(RulesPack pack, FormulaDef f, VariableBinding b, string? runPieceId)
    {
        if (s.Game?.State is not { } st) return Array.Empty<string>();
        var sides = FormulaMasking.PickSides(s);
        return Cached(pack, f, b.Variable, runPieceId,
            () => Quartermaster.Core.PieceChoices.For(st, pack, s.Model, b, sides, runPieceId).Select(c => c.Label).ToList())!;
    }

    /// <summary>A column's list for a run piece, cached per (state object, its fingerprint, rules pack, formula, viewer's sides).</summary>
    private IReadOnlyList<string>? Cached(RulesPack pack, FormulaDef f, string variable, string? runPieceId, Func<IReadOnlyList<string>?> make)
    {
        if (s.Game?.State is not { } st) return make();
        var sides = FormulaMasking.PickSides(s);
        var key = (st, FormulaDialogModel.StateFingerprint(st), pack, f, s.Model, sides == null ? "" : string.Join("\n", sides.Order(StringComparer.Ordinal)));
        if (!Equals(_pieceLabelsKey, key)) { _pieceLabels.Clear(); _pieceLabelsKey = key; }
        if (_pieceLabels.TryGetValue((variable, runPieceId), out var cached)) return cached;
        var list = make();
        _pieceLabels[(variable, runPieceId)] = list;
        return list;
    }

    public int RowCount => Run != null && Formula != null ? Run.Units.Count : 0;

    public string Title
    {
        get
        {
            if (Run is not { } r) return "(finished)";
            if (Formula == null) return "(formula not found)";
            var removed = r.Units.Count(u => u is { Removed: true });
            var applied = r.Units.Count(u => u is { Applied: true, Removed: false });
            return removed > 0 ? $"{r.FormulaName} — {applied} of {r.Units.Count} applied, {removed} removed"
                : $"{r.FormulaName} — {applied} of {r.Units.Count} applied";
        }
    }

    private PendingUnit? Unit(int row) => Run is { } r && row >= 0 && row < r.Units.Count ? r.Units[row] : null;

    /// <summary>The dialog model behind a row (created on first use).</summary>
    public FormulaDialogModel ModelFor(int row)
    {
        if (s.Runner == null || Formula is not { } f || Unit(row) is not { } u) throw new ArgumentOutOfRangeException(nameof(row));
        if (!ReferenceEquals(_runner, s.Runner))
        {
            // The rules pack changed: keep what was typed, run the new runner and formula.
            _runner = s.Runner;
            var cache = FormulaMasking.NewCache(s);   // B11: one aggregate verdict cache for the whole refresh
            foreach (var m in _models.Values)
            {
                m.Rebind(s.Runner, s.Runner.Pack.ById<FormulaDef>(f.Id) ?? f);
                FormulaMasking.Configure(m, s, cache);
            }
            _views.Clear();
            _warningsByPiece = null;
        }
        if (!_models.TryGetValue(row, out var model))
        {
            model = new FormulaDialogModel(s.Runner, f, u.PieceId)
            {
                Checked = s.Game!.State.Difficulty != Difficulty.FullyAuto,
                Moved = u.Moved,
                AskSideId = Run?.AskSideId,   // askside() names the asked side (B7)
                ChooserViewSource = _chooserViews.SourceFor(s),   // B22 #106: one view per state for every row
            };
            FormulaMasking.Configure(model, s);
            _models[row] = model;
        }
        CheckViewer();
        // Defence in depth: the mode is read again on every access, so a difficulty switch while a grid is open can never leave a row unchecked.
        model.Checked = s.Game!.State.Difficulty != Difficulty.FullyAuto;
        model.SharedRolls = GroupShared(row, borrow: true);
        return model;
    }

    /// <summary>
    /// A row's group dice (B4, <see cref="FormulaDef.GroupRoll"/>): those its group already drew on the run (state), else, with
    /// <paramref name="borrow"/>, the pinned dice of the group's first open row (grid order), so every row of a group previews the same dice
    /// before any is applied. Null for the first open row itself, a unit without a group or a formula without a group roll.
    /// </summary>
    private IReadOnlyDictionary<string, IReadOnlyList<int>>? GroupShared(int row, bool borrow)
    {
        if (Formula is not { GroupRoll: true } || Run is not { } r || Unit(row) is not { Group: { } group } u || s.Game?.State is not { } st) return null;
        if (RollGroups.SharedFor(st, runId, u.PieceId) is { } drawn) return drawn;
        if (!borrow) return null;
        var lead = -1;
        for (var i = 0; i < r.Units.Count && lead < 0; i++)
            if (r.Units[i] is { Applied: false } x && x.Group == group && s.CanAct(x.PieceId)) lead = i;
        if (lead < 0 || lead == row) return null;
        var m = ModelFor(lead);
        // The group's dice are its first row's pinned dice: rolled (and pinned) there first, under their group keys (matched on sides too).
        var leadDice = RollGroups.Drawn(m.Run(st));
        foreach (var key in leadDice.Keys.ToList())
            if (!m.PinnedRolls.ContainsKey(key.Split("@d")[0])) leadDice.Remove(key);
        return leadDice.Count == 0 ? null : leadDice;
    }

    /// <summary>The rows of the same roll group as <paramref name="row"/> (only that row without a group).</summary>
    private IEnumerable<int> GroupRows(int row)
    {
        if (Formula is not { GroupRoll: true } || Run is not { } r || Unit(row)?.Group is not { } group) return new[] { row };
        return Enumerable.Range(0, r.Units.Count).Where(i => r.Units[i]?.Group == group);
    }

    /// <summary>
    /// Hot-seat: another viewer masks every row again (hidden boxes drop what was typed into them) and drops every row view built for the
    /// previous viewer, including the snapshots of applied rows (they showed what that viewer could see). B11: so does a state change (or
    /// <see cref="Invalidate"/>), since an aggregate's verdict follows the state; the applied snapshots stay (the same viewer saw them).
    /// </summary>
    private void CheckViewer()
    {
        var viewer = (object?)FormulaMasking.ViewerSides(s);
        var st = s.Game?.State;
        var on = st == null ? ((GameState, long)?)null : (st, st.ChangeCount);
        var newViewer = !ReferenceEquals(viewer, _maskedFor);
        if (!newViewer && _maskedOn != null && Equals(_maskedOn, on)) return;
        _maskedFor = viewer;
        _maskedOn = on;
        var cache = FormulaMasking.NewCache(s);   // B11: one aggregate verdict cache for the whole refresh
        foreach (var m in _models.Values) FormulaMasking.Configure(m, s, cache);
        _views.Clear();
        if (newViewer) _appliedSnapshots.Clear();
    }

    /// <summary>The row of a unit the current viewer may not act on: nothing of it is shown.</summary>
    private BatchRowView HiddenRow(PendingUnit u)
    {
        var n = Variables.Count;
        var label = u.PieceId != null && s.CanSee(u.PieceId) ? u.Label : ModuleSession.HiddenText;
        return new BatchRowView(u.PieceId, label, Enumerable.Repeat(ModuleSession.HiddenText, n).ToList(), new bool[n],
            ModuleSession.HiddenText, "", ModuleSession.OtherSideText, u.Applied, false);
    }

    /// <summary>Drops cached row views and warning hits (the game state or rules changed), and masks every row again on the current state
    /// at the next read (B11: an aggregate's verdict follows the state). Typed values are kept, except in a box that is now hidden.</summary>
    public void Invalidate()
    {
        _views.Clear();
        _warningsByPiece = null;
        _maskedOn = null;
    }

    public BatchRowView Row(int i)
    {
        if (Unit(i) is not { } u) return new BatchRowView(null, "", Array.Empty<string>(), Array.Empty<bool>(), "", "", "", false, false);
        CheckViewer();
        if (!s.CanAct(u.PieceId)) return HiddenRow(u);   // applied or not: another side's unit shows nothing
        if (u.Applied) return _appliedSnapshots.TryGetValue(i, out var snap) ? snap : Done(u);
        if (_views.TryGetValue(i, out var cached)) return cached;
        var view = Build(i, u);
        _views[i] = view;
        return view;
    }

    private BatchRowView Done(PendingUnit u)
    {
        var n = Variables.Count;
        return new BatchRowView(u.PieceId, u.Label, Enumerable.Repeat("", n).ToList(), new bool[n], "", "", "", true, false);
    }

    private BatchRowView Build(int i, PendingUnit u)
    {
        if (!s.CanAct(u.PieceId)) return HiddenRow(u);   // hot-seat: another side's unit is never evaluated or shown
        var model = ModelFor(i);
        var dv = model.Evaluate(s.Game!.State);
        var vars = Variables;
        var cells = vars.Select(v => dv.Boxes.FirstOrDefault(b => b.Variable == v)?.Text ?? "").ToList();
        var wrong = vars.Select(v => dv.Boxes.FirstOrDefault(b => b.Variable == v)?.Wrong == true).ToList();
        return new BatchRowView(u.PieceId, u.Label, cells, wrong, dv.ResultText, LedgerOf(dv), ExceptionsFor(u, dv), false,
            dv.CanApply || (HostCalculates && model.Hidden.Count > 0));
    }

    /// <summary>The (ledger key, property id) pairs a pending row would write; empty for an applied row or a failed run.</summary>
    public IReadOnlyList<(string Key, string PropertyId)> OutputsOf(int row)
    {
        if (Unit(row) is not { Applied: false } u || s.Game == null || !s.CanAct(u.PieceId)) return Array.Empty<(string, string)>();
        try
        {
            var dv = ModelFor(row).Evaluate(s.Game.State);
            return dv.ShownTrace.Error != null || dv.ShownTrace.Result == null ? Array.Empty<(string, string)>()
                : dv.ShownTrace.Outputs.Where(o => o.Draw == null).Select(o => (o.Key, o.PropertyId)).ToList();   // B9 #55: never a drawn counter
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Array.Empty<(string, string)>(); }
    }

    /// <summary>What the row would write. A value the viewer may not see (another side's holder) shows only its name.</summary>
    private string LedgerOf(DialogView dv) => FormulaMasking.LedgerPreview(s, dv);

    private static string Num(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    private string ExceptionsFor(PendingUnit u, DialogView dv)
    {
        var parts = new List<string>();
        if (FormulaMasking.GoesNegativePreview(s, dv)) parts.Add("goes negative");   // only for values the viewer may see
        if (u.PieceId != null && WarningsByPiece().TryGetValue(u.PieceId, out var names)) parts.AddRange(names);
        return string.Join("; ", parts);
    }

    private Dictionary<string, List<string>> WarningsByPiece()
    {
        if (_warningsByPiece != null) return _warningsByPiece;
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            if (s.Game != null && s.Rules is { } pack && Sequencer.Current(pack, s.Game.State) is { } phase)
                foreach (var w in Decisions.Warnings(pack, s.Game.State, phase, s.Model))
                {
                    var name = (w.Message ?? "").Replace("{unit}", "").Trim();
                    if (name.Length == 0) name = "warning";
                    foreach (var id in w.PieceIds)
                    {
                        if (!map.TryGetValue(id, out var list)) map[id] = list = new();
                        if (!list.Contains(name)) list.Add(name);
                    }
                }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return _warningsByPiece = map;
    }

    public void SetCell(int row, string variable, string text)
    {
        if (Unit(row) is not { Applied: false }) return;
        ModelFor(row).SetBoxText(variable, text);
        foreach (var i in GroupRows(row)) _views.Remove(i);   // a row may change its group's dice (another count)
    }

    public void CalculateRow(int row)
    {
        if (Unit(row) is not { Applied: false }) return;
        ModelFor(row).Calculate(s.Game!.State);
        foreach (var i in GroupRows(row)) _views.Remove(i);
    }

    public void CalculateAll()
    {
        for (var i = 0; i < RowCount; i++) CalculateRow(i);
    }

    /// <summary>Applies one row if it can apply (every checked cell matches). Returns true when the unit is now applied.</summary>
    public bool ApplyRow(int row)
    {
        var done = ApplyOne(row);
        Invalidate();
        return done;
    }

    private bool ApplyOne(int row)
    {
        if (s.Game == null || Unit(row) is not { Applied: false } u || !s.CanAct(u.PieceId)) return false;
        var model = ModelFor(row);
        // Dice borrowed from the group's first row (none applied yet): this row draws them for the group, so it logs them and they are saved.
        // Only the keys this row really takes from them (matched on count and sides) become its own pins.
        if (model.SharedRolls != null && GroupShared(row, borrow: false) == null)
        {
            var probe = model.Run(s.Game.State);
            model.SharedRolls = null;
            model.PinRolls(probe.SharedRollKeys.Where(probe.RollsByKey.ContainsKey).ToDictionary(k => k, k => probe.RollsByKey[k], StringComparer.Ordinal));
        }
        var trace = model.Run(s.Game.State);
        var dv = model.View(trace);
        if (!dv.CanApply) return false;
        // Cheap snapshot from the view already computed (no warnings scan, no second evaluation).
        var vars = Variables;
        var snapshot = _views.TryGetValue(row, out var cached) ? cached with { Applied = true, CanApply = false }
            : new BatchRowView(u.PieceId, u.Label, vars.Select(v => dv.Boxes.FirstOrDefault(b => b.Variable == v)?.Text ?? "").ToList(),
                new bool[vars.Count], dv.ResultText, LedgerOf(dv), "", true, false);
        // Refused (run cleared, unit already applied): nothing was written, so no snapshot and not counted.
        if (!apply(runId, u.PieceId, trace, model.AutoCalculated)) return false;
        _appliedSnapshots[row] = snapshot;
        _views.Remove(row);
        return true;
    }

    /// <summary>
    /// Online guest: sends each open row the guest may act on to the host as a formula intent (typed cells, or Calculate) and shows the
    /// host's verdict on the row. Returns how many the host applied and the last refusal message (null when none).
    /// </summary>
    /// <param name="preview">Calculate all: the host only previews each row (fills the cells, pins its dice); nothing is applied.</param>
    public async Task<(int Applied, string? Message)> SendRowsAsync(IReadOnlyList<int> rows, bool calculate, bool preview = false)
    {
        if (_port == null || rows == null) return (0, null);
        var applied = 0;
        string? message = null;
        foreach (var row in rows)
        {
            if (s.Game == null || Unit(row) is not { Applied: false } u || !s.CanAct(u.PieceId)) continue;
            var model = ModelFor(row);
            model.Run(s.Game.State);   // re-evaluated first: each pick is sent with its current label and piece
            var v = await FormulaMasking.SendAsync(_port, model, runId, calculate, preview).ConfigureAwait(true);
            _views.Remove(row);
            if (v.Applied) applied++;
            else if (v.Message != null) message = v.Message;
            if (v.Message == GuestSession.NoAnswerText) break;   // the host is gone: don't wait again for every row
        }
        Invalidate();
        return (applied, message);
    }

    /// <summary>The rows <see cref="SendRowsAsync"/> would send for "all": every open row.</summary>
    public IReadOnlyList<int> OpenRows() =>
        Enumerable.Range(0, RowCount).Where(i => Unit(i) is { Applied: false }).ToList();

    /// <summary>Undo label of an "apply to every unit" action: "{formula} on {n} units".</summary>
    internal static string ActionLabel(string formulaName, int units) => $"{formulaName} on {units} {(units == 1 ? "unit" : "units")}";

    /// <summary>Applies every row that can apply (rows with a wrong or missing checked cell are left alone). Returns how many were applied.
    /// Caches are dropped once at the end, not per row.</summary>
    public int ApplyAll()
    {
        var n = RowCount;
        var applied = 0;
        if (s.Game is { } g && Run is { } run)
        {
            // One undoable action for the whole grid. The label is fixed when the action opens, so it names the units still open.
            var open = run.Units.Count(u => u is { Applied: false } && s.CanAct(u.PieceId));   // hot-seat: only units this player may apply
            using var action = g.BeginAction(ActionLabel(run.FormulaName, open));
            for (var i = 0; i < n; i++)
                if (ApplyOne(i)) applied++;
        }
        Invalidate();
        return applied;
    }
}
