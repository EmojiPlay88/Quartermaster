using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Quartermaster.Render;
using Quartermaster.Render.Workbench;
using Quartermaster.Rules;

namespace Quartermaster.Desktop.Workbench;

/// <summary>The bindings and outputs grids of the formulas editor.</summary>
public sealed partial class FormulasTab
{
    readonly EditGrid _bind = new();
    readonly EditGrid _out = new();
    readonly List<IReadOnlyList<TargetOption>> _targets = new();
    readonly Button _removeUnused = new() { Content = "Remove unused bindings" };
    readonly Button _addOutput = new() { Content = "Add output" }, _removeOutput = new() { Content = "Remove output" };

    static string[] KindNames => Enum.GetNames<BindingKind>();

    Control BuildBindingsBox()
    {
        _bind.SetColumns(
        [
            new EditColumn("Variable", ReadOnly: true, Weight: 60),
            new EditColumn("Kind", EditColumnKind.Combo, Weight: 70, Items: KindNames),
            new EditColumn("Target", EditColumnKind.Combo, Weight: 100),
            new EditColumn("Details", Weight: 120),
            new EditColumn("Caption", Weight: 70),
            new EditColumn("Only when", Weight: 90),
            new EditColumn("Dice count", Weight: 80),
            new EditColumn("Same hex", EditColumnKind.Check, Weight: 50),
            new EditColumn("Choices table", EditColumnKind.Combo, Weight: 80),
            new EditColumn("Choices filter", Weight: 100),
            new EditColumn("Holder choices", Weight: 110),
            new EditColumn("Draw count", Weight: 80),
            new EditColumn("Weight", Weight: 90),
            new EditColumn("Same pick as", EditColumnKind.Combo, Weight: 80),
        ]);
        _bind.SetHeaderToolTip(12, WeightHint);
        _bind.SetHeaderToolTip(13, SamePickHint);
        _bind.SetHeaderToolTip(7, SameHexHint);
        _bind.SetHeaderToolTip(10, HolderChoicesHint);
        _bind.SetHeaderToolTip(11, DrawCountHint);
        _bind.SetHeaderToolTip(8, ChoicesTableHint);
        _bind.SetHeaderToolTip(9, ChoicesFilterHint);
        _bind.CellCommitted += (r, c, text) => Run(() => OnBindingCell(r, c, text));
        _removeUnused.Click += (_, _) => Run(() => { FlushPending(final: false); Commit(FormulaEdit.RemoveUnused); RebuildBindings(); });
        var bar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
        bar.Children.Add(_removeUnused);
        return Group("Bindings (what each variable means)", _bind, bar);
    }

    static string DetailsHint(BindingKind k) => k switch
    {
        BindingKind.Input => "A range such as 0..20, or choices separated by commas (put a choice that holds a comma in \"double quotes\"); add | auto: expression for the automatic value. Add | always ask to ask the player every time, even in Fully automatic.",
        BindingKind.Roll => "Dice, such as 2d6.",
        BindingKind.Table => "row: expression | col: expression (the expressions may use other variables).",
        BindingKind.Piece => FormulaEdit.PieceDetailsHint,
        BindingKind.Draw => FormulaEdit.DrawDetailsHint,
        _ => "",
    };

    const string DiceCountHint = "Blank = the fixed number.";
    const string SameHexHint = "Piece binding: list only the other counters in this unit's hex.";
    internal const string HolderChoicesHint = "Holder binding: the holders the player chooses from when the formula runs, separated by commas; only those the player may act on are offered. Blank = the fixed holder.";
    internal const string SamePickHint = "Piece binding: read this property of the counter another Piece binding picked (one pick, several values). Blank = the player picks for this binding.";
    internal const string WeightHint = "Draw binding: each counter's number of members from an expression worked out on that counter, such as Planes - Aloft; 0 or less leaves it out. Blank = the Target property (or one each).";
    internal const string DrawCountHint = "Draw binding: how many members to draw at random, a whole number from 0 to 1000; it may use earlier variables.";
    internal const string HolderVariableHint = "Target Holder: the Holder variable whose chosen holder this output writes.";
    const string ChoicesTableHint = "Input: offer this table's row keys as the choices.";
    const string ChoicesFilterHint = "Input with a choices table: list only the rows for which this is true; row() is the row key, and the counter's own values can be read.";
    const string ActionHint = "Write a value (default), place a palette counter, remove the counter, or set its layer or mask.";
    const string PieceHint = "The Piece variable whose picked counter this output acts on (target Piece).";
    const string PaletteHint = "Place: the palette counter to place in the hex.";
    internal const string LayerHint = "Set layer: the layer's name on the counter, or for a layer with no name its description or #N (the Nth layer as VASSAL's piece editor lists them); the value is the level (0 = off).";
    const string ToMapHint = "Remove: move the counter to this map instead of deleting it.";
    internal const string KeyHint = "For a keyed property: the key this output writes, e.g. hex() for the counter's hex, turn() + 2, or a table row in quotes.";
    internal const string Key2Hint = "For a property keyed by two parts (Keyed by \"Turn, Table: ...\"): the second key this output writes, e.g. a table row in quotes.";
    internal const string MarginHint = "Reveal only: how wide the revealed range is. 0 or blank shows the exact value; 2 shows a range such as between 3 and 5 that holds the value.";
    internal const string StatedHint = "Reveal only: the value the counter's owner states, usually an Input (with Stated to, the low end of a stated range). The run is refused unless it is within Margin of the real value; the log shows only what was stated. Blank = the engine picks a random range.";
    internal const string StatedToHint = "Reveal with a stated value only: the high end of the stated range; the range must hold the real value and be no wider than Margin. Blank = a single stated value.";
    internal const string DeleteText = "(delete)";
    internal const string WhenHint = "Place, Remove, Set layer, Set mask or Reveal: do the effect only when this is true, e.g. result() == 0 (result() is the formula's result). Blank = always.";

    Control BuildOutputsBox()
    {
        _out.SetColumns(
        [
            new EditColumn("Target", EditColumnKind.Combo, Weight: 60, Items: Enum.GetNames<OutputTarget>()),
            new EditColumn("Holder", EditColumnKind.Combo, Weight: 80),
            new EditColumn("Property", EditColumnKind.Combo, Weight: 100),
            new EditColumn("Op", EditColumnKind.Combo, Weight: 60, Items: Enum.GetNames<OutputOp>()),
            new EditColumn("Value", Weight: 90),
            new EditColumn("Choose from", Weight: 100),
            new EditColumn("Pick by", Weight: 80),
            new EditColumn("Action", EditColumnKind.Combo, Weight: 70, Items: Enum.GetNames<OutputAction>()),
            new EditColumn("Piece", EditColumnKind.Combo, Weight: 60),
            new EditColumn("Palette entry", EditColumnKind.EditableCombo, Weight: 100),
            new EditColumn("Layer", Weight: 70),
            new EditColumn("To map", EditColumnKind.Combo, Weight: 80),
            new EditColumn("Key", Weight: 90),
            new EditColumn("Margin", Weight: 70),
            new EditColumn("Holder variable", EditColumnKind.Combo, Weight: 80),
            new EditColumn("When", Weight: 90),
            new EditColumn("Key 2", Weight: 90),   // B21 #89: last, so the older columns keep their places
            new EditColumn("Stated", Weight: 70),
            new EditColumn("Stated to", Weight: 70),
        ]);
        _out.SetHeaderToolTip(16, Key2Hint);
        _out.SetHeaderToolTip(17, StatedHint);
        _out.SetHeaderToolTip(18, StatedToHint);
        _out.SetHeaderToolTip(15, WhenHint);
        _out.SetHeaderToolTip(13, MarginHint);
        _out.SetHeaderToolTip(14, HolderVariableHint);
        _out.SetHeaderToolTip(7, ActionHint);
        _out.SetHeaderToolTip(8, PieceHint);
        _out.SetHeaderToolTip(9, PaletteHint);
        _out.SetHeaderToolTip(10, LayerHint);
        _out.SetHeaderToolTip(11, ToMapHint);
        _out.SetHeaderToolTip(12, KeyHint);
        _out.SetHeaderToolTip(4, OutputValueHint);
        _out.SetHeaderToolTip(5, ChooseFromHint);
        _out.SetHeaderToolTip(6, PickByHint);
        _out.CellCommitted += (r, c, text) => Run(() => OnOutputCell(r, c, text));
        _addOutput.Click += (_, _) => Run(() => { FlushPending(final: false); Commit(FormulaEdit.AddOutput); RebuildOutputs(); });
        _removeOutput.Click += (_, _) => Run(() =>
        {
            if (_out.CurrentCell is not { } c) return;
            FlushPending(final: false);
            Commit(f => FormulaEdit.RemoveOutput(f, c.Row));
            RebuildOutputs();
        });
        var bar = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2), Spacing = 4 };
        bar.Children.Add(_addOutput);
        bar.Children.Add(_removeOutput);
        return Group("Outputs (what the result changes)", _out, bar);
    }

    // ---------- bindings ----------

    void RebuildBindings()
    {
        _bind.IsEnabled = Current != null;
        _targets.Clear();
        if (Current is not { } f || _s.Rules is not { } pack) { _bind.SetRows([]); return; }
        var unused = FormulaEdit.Unused(f).Select(b => b.Variable).ToHashSet(StringComparer.Ordinal);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var b in f.Bindings)
            rows.Add([unused.Contains(b.Variable) ? b.Variable + " (unused)" : b.Variable, b.Kind.ToString(), FormulaEdit.TargetDisplay(pack, b), FormulaEdit.FormatDetails(b), b.Caption ?? "", b.When ?? "", b.DiceCountExpr ?? "", b.SameHex ? "True" : "False",
                b.ChoicesTable == null ? "" : pack.ById<TableDef>(b.ChoicesTable)?.Name ?? FormulaEdit.Missing, b.ChoicesFilter ?? "",
                FormulaEdit.FormatHolderChoices(pack, b), b.DrawCount ?? "", b.WeightExpr ?? "", b.SamePickAs ?? ""]);
        _bind.SetRows(rows);   // resets per-cell items, read-only state and hints: they go on afterwards
        for (var r = 0; r < f.Bindings.Count; r++)
        {
            var b = f.Bindings[r];
            var opts = KeptOptions(pack, b.Kind, FormulaEdit.TargetOptions(pack, b));
            _targets.Add(opts);
            _bind.SetCellItems(r, 2, opts.Select(o => o.Display).ToList());
            if (opts.Count == 0 && b.Kind is not (BindingKind.Unit or BindingKind.Global or BindingKind.Holder or BindingKind.Table or BindingKind.Piece))
                _bind.SetCellReadOnly(r, 2, true);
            var noDetails = b.Kind is BindingKind.Unit or BindingKind.Global or BindingKind.Holder or BindingKind.Location or BindingKind.Moved;
            _bind.SetCellReadOnly(r, 3, noDetails);
            _bind.SetCellToolTip(r, 3, DetailsHint(b.Kind));
            _bind.SetCellReadOnly(r, 6, b.Kind != BindingKind.Roll);
            _bind.SetCellToolTip(r, 6, b.Kind == BindingKind.Roll ? DiceCountHint : "");
            var pool = b.Kind is BindingKind.Piece or BindingKind.Draw;   // B9: a draw's pool may be just the run piece's hex too
            _bind.SetCellReadOnly(r, 7, !pool);
            _bind.SetCellToolTip(r, 7, pool ? SameHexHint : "");
            var input = b.Kind == BindingKind.Input;
            _bind.SetCellItems(r, 8, new[] { "" }.Concat(pack.Tables.Select(t => t.Name)).ToList());
            _bind.SetCellReadOnly(r, 8, !input);
            _bind.SetCellToolTip(r, 8, input ? ChoicesTableHint : "");
            _bind.SetCellReadOnly(r, 9, !input || b.ChoicesTable == null);
            _bind.SetCellToolTip(r, 9, input ? ChoicesFilterHint : "");
            _bind.SetCellReadOnly(r, 10, b.Kind != BindingKind.Holder);
            _bind.SetCellToolTip(r, 10, b.Kind == BindingKind.Holder ? HolderChoicesHint : "");
            _bind.SetCellReadOnly(r, 11, b.Kind != BindingKind.Draw);
            _bind.SetCellToolTip(r, 11, b.Kind == BindingKind.Draw ? DrawCountHint : "");
            _bind.SetCellReadOnly(r, 12, b.Kind != BindingKind.Draw);
            _bind.SetCellToolTip(r, 12, b.Kind == BindingKind.Draw ? WeightHint : "");
            // B16 #80: a Piece binding reading another's pick has no filter or "same hex" of its own
            var shared = FormulaVariables.SharedPickSource(b) != null;
            _bind.SetCellItems(r, 13, b.Kind == BindingKind.Piece ? new[] { "" }.Concat(FormulaEdit.SamePickOptions(f, b)).ToList() : new[] { "" });
            _bind.SetCellReadOnly(r, 13, b.Kind != BindingKind.Piece);
            _bind.SetCellToolTip(r, 13, b.Kind == BindingKind.Piece ? SamePickHint : "");
            if (shared)
            {
                _bind.SetCellReadOnly(r, 3, true);
                _bind.SetCellReadOnly(r, 7, true);
            }
        }
    }

    /// <summary>A Holder binding offers each holder only the properties it keeps; a Global binding only what the global holder keeps.</summary>
    static IReadOnlyList<TargetOption> KeptOptions(RulesPack pack, BindingKind kind, IReadOnlyList<TargetOption> opts) => kind switch
    {
        BindingKind.Holder => opts.Where(o => o.HolderId == null || Kept(pack, o.Property, o.HolderId)).ToList(),
        BindingKind.Global => opts.Where(o => Kept(pack, o.Property, HolderDef.GlobalId)).ToList(),
        _ => opts,
    };

    static bool Kept(RulesPack pack, string? propertyId, string holderId) =>
        propertyId == null || pack.ById<PropertyDef>(propertyId) is not { } p || PropertyFacts.KeptBy(p, holderId);

    void OnBindingCell(int row, int col, string text)
    {
        if (col < 1 || Current is not { } f || row >= f.Bindings.Count) return;
        var b = f.Bindings[row];
        var v = b.Variable;
        var again = false;
        switch (col)
        {
            case 1:
                if (!Enum.TryParse<BindingKind>(text, out var kind) || kind == b.Kind) return;
                Commit(x => FormulaEdit.SetKind(x, v, kind));
                again = true;
                break;
            case 2:
                var opt = row < _targets.Count ? _targets[row].FirstOrDefault(o => o.Display == text) : null;
                if (opt == null) return;
                Commit(x => FormulaEdit.SetBinding(x, v, y => FormulaEdit.ApplyTarget(y, opt)));
                again = b.Kind == BindingKind.Draw;   // B16: a weight property clears the Weight cell
                break;
            case 3:
                var (nb, err) = FormulaEdit.ParseDetails(b, text);
                if (err != null) { _err.Text = err; _goto.IsVisible = false; again = true; break; }
                // A table's row/column expression may use new variables: give them binding rows (Input) so they can be set up.
                Commit(x =>
                {
                    var y = FormulaEdit.SetBinding(x, v, _ => nb);
                    return nb.Kind == BindingKind.Table ? FormulaEdit.Sync(y, FormulaEdit.UsedVariables(y), keepConfigured: true).Formula : y;
                });
                again = FormulaEdit.FormatDetails(nb) != text || nb.Kind == BindingKind.Table;
                break;
            case 4:
                Commit(x => FormulaEdit.SetCaption(x, v, text));
                break;
            case 6:
                if (b.Kind != BindingKind.Roll) return;
                again = true;
                if (TryExpression(text, "Dice count", out var count)) Commit(x => SyncAfter(FormulaEdit.SetBinding(x, v, z => z with { DiceCountExpr = count })));
                break;
            case 7:
                if (b.Kind is not (BindingKind.Piece or BindingKind.Draw)) return;
                var on = string.Equals(text, "True", StringComparison.OrdinalIgnoreCase);
                Commit(x => FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithSameHex(z, on)));
                break;
            case 8:
                if (b.Kind != BindingKind.Input) return;
                var table = string.IsNullOrEmpty(text) ? null : _s.Rules?.TableByName(text);
                if (!string.IsNullOrEmpty(text) && table == null) { again = true; break; }
                Commit(x => FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithChoicesTable(z, table?.Id)));
                again = true;   // the filter cell opens or closes with the table
                break;
            case 9:
                if (b.Kind != BindingKind.Input || b.ChoicesTable == null) return;
                again = true;
                if (TryExpression(text, "Choices filter", out var filter)) Commit(x => SyncAfter(FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithChoicesFilter(z, filter))));
                break;
            case 10:
                if (b.Kind != BindingKind.Holder || _s.Rules is not { } rules) return;
                again = true;   // the Target choices follow the listed holders
                var (picked, pickErr) = FormulaEdit.WithHolderChoices(rules, b, text);
                if (pickErr != null) { _err.Text = pickErr; _goto.IsVisible = false; break; }   // refused: the binding stays as it was
                Commit(x => FormulaEdit.SetBinding(x, v, _ => picked));
                break;
            case 11:
                if (b.Kind != BindingKind.Draw) return;
                again = true;
                if (TryExpression(text, "Draw count", out var drawCount)) Commit(x => SyncAfter(FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithDrawCount(z, drawCount))));
                break;
            case 13:
                if (b.Kind != BindingKind.Piece) return;
                again = true;   // the other rows' lists and this row's filter and "same hex" cells follow
                Commit(x => FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithSamePickAs(z, text)));
                break;
            case 12:
                if (b.Kind != BindingKind.Draw) return;
                again = true;   // the Target cell follows (a weight expression clears the weight property)
                if (TryExpression(text, "Weight", out var weight)) Commit(x => FormulaEdit.SetBinding(x, v, z => FormulaEdit.WithWeightExpr(z, weight)));
                break;
            case 5:
                again = true;
                if (TryExpression(text, "Only when", out var when)) Commit(x => SyncAfter(FormulaEdit.SetBinding(x, v, z => z with { When = when })));
                break;
        }
        if (again) Dispatcher.UIThread.Post(() => Run(RebuildBindings));   // not inside the grid's own commit
    }

    /// <summary>
    /// A blank is null, never ""; a syntax error is shown in the status line (labelled with the column) and refused. The caller then rebuilds the
    /// grid, so a refused cell shows the stored value again.
    /// </summary>
    bool TryExpression(string text, string column, out string? expr)
    {
        expr = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (FormulaEdit.SyntaxProblem(expr) is not { } problem) return true;
        _err.Text = column + ": " + problem;
        _goto.IsVisible = false;
        return false;
    }

    /// <summary>An expression may read variables nothing else does: give them binding rows (Input) so they can be set up.</summary>
    static FormulaDef SyncAfter(FormulaDef y) =>
        FormulaEdit.Analyze(y.Text).Error != null ? y : FormulaEdit.Sync(y, FormulaEdit.UsedVariables(y), keepConfigured: true).Formula;

    // ---------- outputs ----------

    const string OutputValueHint = "Blank = the formula's result.";
    const string ChooseFromHint = "Properties to choose from, separated by commas (put a name that holds a comma in \"double quotes\"). The property is picked by \"Pick by\": a number (1 = the first) or a property name.";
    const string PickByHint = "An expression: a number picks the Nth property in \"Choose from\"; text picks the property with that name. Needed when \"Choose from\" is set.";

    void RebuildOutputs()
    {
        _out.IsEnabled = Current != null;
        _addOutput.IsEnabled = _removeOutput.IsEnabled = Current != null;
        _removeUnused.IsEnabled = Current != null;
        if (Current is not { } f || _s.Rules is not { } pack) { _out.SetRows([]); return; }
        var holders = pack.Holders.Select(h => h.Name).ToList();
        var props = pack.Properties.Select(p => p.Name).ToList();
        var pieceVars = f.Bindings.Where(b => b.Kind is BindingKind.Piece or BindingKind.Draw).Select(b => b.Variable).ToList();
        var holderVars = new List<string> { "" };
        holderVars.AddRange(f.Bindings.Where(b => b.Kind == BindingKind.Holder && b.HolderChoices is { Count: > 0 }).Select(b => b.Variable));
        var mapNames = new List<string> { DeleteText };
        mapNames.AddRange(_s.Model.Maps.Select(m => m.Name));
        var slots = WorkbenchRules.SlotPaths(_s.Model);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var o in f.Outputs)
        {
            var holder = o.Target == OutputTarget.Holder
                ? o.HolderId == null ? "" : pack.ById<HolderDef>(o.HolderId)?.Name ?? FormulaEdit.Missing
                : o.Target == OutputTarget.Global ? HolderDef.GlobalId : "";
            var prop = pack.ById<PropertyDef>(o.Property)?.Name ?? (o.Property.Length == 0 ? "" : FormulaEdit.Missing);
            var choice = FormulaEdit.FormatNameList((o.PropertyChoice ?? new()).Select(id => pack.ById<PropertyDef>(id)?.Name ?? FormulaEdit.Missing));
            var toMap = o.ToMapId == null ? DeleteText : MapRefs.Find(_s.Model.Maps, o.ToMapId)?.Name ?? FormulaEdit.Missing;
            rows.Add([o.Target.ToString(), holder, prop, o.Op.ToString(), o.Expr ?? "", choice, o.PropertySelect ?? "",
                o.Action.ToString(), o.PieceVariable ?? "", o.Slot ?? "", o.Layer ?? "", toMap, o.Key ?? "", o.Margin ?? "", o.HolderVariable ?? "", o.When ?? "", o.Key2 ?? "", o.Stated ?? "", o.StatedTo ?? ""]);
        }
        _out.SetRows(rows);
        for (var r = 0; r < f.Outputs.Count; r++)
        {
            var o = f.Outputs[r];
            if (o.Target == OutputTarget.Holder) _out.SetCellItems(r, 1, holders);
            else _out.SetCellReadOnly(r, 1, true);
            // A holder or global output offers only the properties that holder keeps.
            var keeper = o.Target == OutputTarget.Global ? HolderDef.GlobalId : o.Target == OutputTarget.Holder ? o.HolderId : null;
            // B9: a Holder variable's output offers only what every holder it may choose keeps.
            var chosen = o.Target == OutputTarget.Holder && o.HolderVariable != null
                ? f.Bindings.FirstOrDefault(b => b.Variable == o.HolderVariable && b.Kind == BindingKind.Holder)?.HolderChoices : null;
            _out.SetCellItems(r, 2, chosen is { Count: > 0 }
                ? pack.Properties.Where(p => p.Scope != PropertyScope.Pieces && chosen.All(id => PropertyFacts.KeptBy(p, id))).Select(p => p.Name).ToList()
                : keeper == null ? props : pack.Properties.Where(p => PropertyFacts.KeptBy(p, keeper)).Select(p => p.Name).ToList());
            _out.SetCellReadOnly(r, 2, f.Outputs[r].PropertyChoice is { Count: > 0 });   // the fixed Property is not used while a list is set
            _out.SetCellToolTip(r, 4, OutputValueHint);
            _out.SetCellToolTip(r, 5, ChooseFromHint);
            _out.SetCellToolTip(r, 6, PickByHint);
            // A Piece, palette, layer or map cell is open only for the target or action that uses it.
            _out.SetCellItems(r, 8, pieceVars);
            _out.SetCellReadOnly(r, 8, o.Target != OutputTarget.Piece);
            _out.SetCellItems(r, 9, slots);
            _out.SetCellReadOnly(r, 9, o.Action != OutputAction.Place);
            _out.SetCellReadOnly(r, 10, o.Action != OutputAction.SetLayer);
            _out.SetCellItems(r, 11, mapNames);
            _out.SetCellReadOnly(r, 11, o.Action != OutputAction.Remove);
            _out.SetCellToolTip(r, 7, ActionHint);
            _out.SetCellToolTip(r, 8, PieceHint);
            _out.SetCellToolTip(r, 9, PaletteHint);
            _out.SetCellToolTip(r, 10, LayerHint);
            _out.SetCellToolTip(r, 11, ToMapHint);
            _out.SetCellToolTip(r, 12, KeyHint);
            _out.SetCellReadOnly(r, 12, o.Action != OutputAction.Write);
            _out.SetCellToolTip(r, 13, MarginHint);
            _out.SetCellReadOnly(r, 13, o.Action != OutputAction.Reveal);
            _out.SetCellItems(r, 14, holderVars);
            _out.SetCellReadOnly(r, 14, o.Target != OutputTarget.Holder);
            _out.SetCellToolTip(r, 14, o.Target == OutputTarget.Holder ? HolderVariableHint : "");
            _out.SetCellToolTip(r, 15, WhenHint);
            _out.SetCellReadOnly(r, 15, o.Action == OutputAction.Write);
            _out.SetCellToolTip(r, 16, Key2Hint);
            _out.SetCellReadOnly(r, 16, o.Action != OutputAction.Write);
            _out.SetCellToolTip(r, 17, StatedHint);
            _out.SetCellReadOnly(r, 17, o.Action != OutputAction.Reveal);
            _out.SetCellToolTip(r, 18, StatedToHint);
            _out.SetCellReadOnly(r, 18, o.Action != OutputAction.Reveal || o.Stated == null);
        }
    }

    void OnOutputCell(int row, int col, string text)
    {
        if (Current is not { } f || row >= f.Outputs.Count || _s.Rules is not { } pack) return;
        var again = false;
        switch (col)
        {
            case 0:
                if (!Enum.TryParse<OutputTarget>(text, out var t)) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithOutputTarget(o, t)));
                again = true;
                break;
            case 1:
                var h = pack.HolderByName(text);
                if (h == null) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => o with { HolderId = h.Id }));
                again = true;   // the Property picker follows the holder
                break;
            case 2:
                var p = pack.PropertyByName(text);
                if (p == null) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => o with { Property = p.Id }));
                break;
            case 3:
                if (!Enum.TryParse<OutputOp>(text, out var op)) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => o with { Op = op }));
                break;
            case 4:
                again = true;
                if (TryExpression(text, "Value", out var value)) Commit(x => SyncAfter(FormulaEdit.SetOutputValue(x, row, value)));
                break;
            case 5:
                again = true;
                var (names, nameErr) = FormulaEdit.ParseNameList(text);
                var ids = new List<string>();
                var refused = nameErr != null;
                if (nameErr != null) _err.Text = "Choose from: " + nameErr;
                foreach (var name in names ?? new List<string>())
                {
                    var q = pack.PropertyByName(name);
                    if (q == null) { _err.Text = $"Choose from: no property named \"{name}\"."; refused = true; break; }
                    if (!ids.Contains(q.Id)) ids.Add(q.Id);
                }
                if (refused) _goto.IsVisible = false;
                else Commit(x => FormulaEdit.SetOutputChoice(x, row, ids));
                break;
            case 6:
                again = true;
                if (TryExpression(text, "Pick by", out var pick)) Commit(x => SyncAfter(FormulaEdit.SetOutputPick(x, row, pick)));
                break;
            case 7:
                if (!Enum.TryParse<OutputAction>(text, out var act)) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithOutputAction(o, act)));
                again = true;   // the cells the action does not use close
                break;
            case 8:
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithPieceVariable(o, text)));
                break;
            case 9:
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithSlot(o, text)));
                break;
            case 10:
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithLayer(o, text)));
                break;
            case 11:
                var map = text == DeleteText ? null : _s.Model.Maps.FirstOrDefault(m => m.Name == text);
                if (text != DeleteText && map == null) { again = true; break; }
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithToMap(o, map?.Id)));
                break;
            case 12:
                again = true;
                if (TryExpression(text, "Key", out var key)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithKey(o, key)));
                break;
            case 13:
                again = true;
                if (TryExpression(text, "Margin", out var margin)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithMargin(o, margin)));
                break;
            case 14:
                if (f.Outputs[row].Target != OutputTarget.Holder) return;
                Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithHolderVariable(o, text)));
                again = true;   // the Property picker follows the chosen holders
                break;
            case 15:
                again = true;
                if (f.Outputs[row].Action == OutputAction.Write) break;
                if (TryExpression(text, "When", out var when)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithWhen(o, when)));
                break;
            case 16:
                again = true;
                if (f.Outputs[row].Action != OutputAction.Write) break;
                if (TryExpression(text, "Key 2", out var key2)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithKey2(o, key2)));
                break;
            case 17:   // B22 #112
                again = true;   // the Stated to cell opens or closes with it
                if (f.Outputs[row].Action != OutputAction.Reveal) break;
                if (TryExpression(text, "Stated", out var stated)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithStated(o, stated)));
                break;
            case 18:
                again = true;
                if (f.Outputs[row].Action != OutputAction.Reveal || f.Outputs[row].Stated == null) break;
                if (TryExpression(text, "Stated to", out var statedTo)) Commit(x => FormulaEdit.SetOutput(x, row, o => FormulaEdit.WithStatedTo(o, statedTo)));
                break;
        }
        if (again) Dispatcher.UIThread.Post(() => Run(RebuildOutputs));
    }

    // test hooks
    internal EditGrid Bindings => _bind;
    internal EditGrid Outputs => _out;
    internal Button RemoveUnusedButton => _removeUnused;
    internal Button AddOutputButton => _addOutput;
    internal Button RemoveOutputButton => _removeOutput;
}
