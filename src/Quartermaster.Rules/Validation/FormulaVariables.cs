using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules;

/// <summary>The one definition of "used variable", shared by the validator and the Workbench so they cannot drift apart.</summary>
public static class FormulaVariables
{
    /// <summary>
    /// The variables of the formula text in text order, then those of the precondition, then those of the outputs' value and pick-by expressions, then the Piece variables the outputs act on (<see cref="PieceTargets"/>), then (transitively, only from bindings that are
    /// themselves used) those named in a used binding's Table row/column expression, auto value, "Only when" condition or dice count expression, never counting a
    /// binding's own variable in its own expressions. Empty when the text does not parse; expressions that do not parse are skipped.
    /// </summary>
    public static List<string> Used(FormulaDef f)
    {
        IReadOnlyList<string> textVars;
        try { textVars = Parser.Variables(Parser.Parse(f.Text ?? "")); }
        catch (ParseError) { return new List<string>(); }
        return Reach(f, textVars.Concat(VarsOf(f.Precondition)).Concat(OutputSources(f).SelectMany(VarsOf)).Concat(PieceTargets(f)));
    }

    /// <summary>The Piece variables the outputs act on (<see cref="FormulaOutput.PieceVariable"/> of each Target = Piece output naming a Piece binding), in output order: the run asks them even when nothing reads their value.</summary>
    public static IEnumerable<string> PieceTargets(FormulaDef f)
    {
        foreach (var o in f?.Outputs ?? new List<FormulaOutput>())
            if (o is { Target: OutputTarget.Piece } && !string.IsNullOrWhiteSpace(o.PieceVariable)
                && f!.Bindings.Any(b => b != null && b.Variable == o.PieceVariable && b.Kind is BindingKind.Piece or BindingKind.Draw))
                yield return o.PieceVariable!;
    }

    /// <summary>The expressions the outputs evaluate, in output order: each non-blank value expression, the selector of an output with a property list, each non-blank key, and each non-blank margin.</summary>
    public static IEnumerable<string> OutputSources(FormulaDef f)
    {
        foreach (var o in f?.Outputs ?? new List<FormulaOutput>())
        {
            if (o == null) continue;
            if (!string.IsNullOrWhiteSpace(o.Expr)) yield return o.Expr!;
            if (o.PropertyChoice is { Count: > 0 } && !string.IsNullOrWhiteSpace(o.PropertySelect)) yield return o.PropertySelect!;   // only a list uses its selector
            if (!string.IsNullOrWhiteSpace(o.Key)) yield return o.Key!;
            if (!string.IsNullOrWhiteSpace(o.Key2)) yield return o.Key2!;   // B21 #89: the second part of a key
            if (!string.IsNullOrWhiteSpace(o.Margin)) yield return o.Margin!;
            if (!string.IsNullOrWhiteSpace(o.Stated)) yield return o.Stated!;       // B22 #112: the owner's stated value
            if (!string.IsNullOrWhiteSpace(o.StatedTo)) yield return o.StatedTo!;   // and window end
            if (!string.IsNullOrWhiteSpace(o.When)) yield return o.When!;   // B17 #82: an effect's own condition
        }
    }

    /// <summary>B16 #80: true for a Piece binding that picks a counter itself (no "same pick as"): its box is a pick box, a guest's label
    /// for it is taken. A Piece binding reading another binding's pick is filled automatically.</summary>
    public static bool PicksPiece(VariableBinding? b) => b is { Kind: BindingKind.Piece } && string.IsNullOrWhiteSpace(b.SamePickAs);

    /// <summary>B16 #80: the variable whose pick a Piece binding reads ("same pick as", trimmed), or null when it picks itself or is no Piece binding.</summary>
    public static string? SharedPickSource(VariableBinding? b) =>
        b is { Kind: BindingKind.Piece } && !string.IsNullOrWhiteSpace(b.SamePickAs) ? b.SamePickAs!.Trim() : null;

    /// <summary>The seeds, then every variable reachable from their bindings' <see cref="Sources"/> (and, B16 #80, the pick a "same pick as" reads), in discovery order.</summary>
    public static List<string> Reach(FormulaDef f, IEnumerable<string> seeds)
    {
        var names = new List<string>();
        foreach (var s in seeds) if (!names.Contains(s)) names.Add(s);
        for (var i = 0; i < names.Count; i++)
        {
            var b = f.Bindings.FirstOrDefault(x => x.Variable == names[i]);
            if (b is null) continue;
            foreach (var src in Sources(b))
                foreach (var v in VarsOf(src))
                    if (v != b.Variable && !names.Contains(v)) names.Add(v);
            if (SharedPickSource(b) is { } pick && pick != b.Variable && !names.Contains(pick)) names.Add(pick);   // B16 #80: its pick is asked
        }
        return names;
    }

    /// <summary>The expressions a resolved binding evaluates: a Table's row and column, the auto value, the "Only when" condition, the dice count expression (non-blank only).</summary>
    public static IEnumerable<string> Sources(VariableBinding b)
    {
        var count = b.Kind == BindingKind.Roll ? b.DiceCountExpr : null;   // only a Roll expands its dice count expression
        var draw = b.Kind == BindingKind.Draw ? b.DrawCount : null;        // only a Draw evaluates its draw count
        var all = b.Kind == BindingKind.Table ? new[] { b.RowExpr, b.ColExpr, b.AutoValue, b.When, count, draw } : new[] { b.AutoValue, b.When, count, draw };
        return all.Where(x => !string.IsNullOrWhiteSpace(x))!;
    }

    private static IReadOnlyList<string> VarsOf(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return Array.Empty<string>();
        try { return Parser.Variables(Parser.Parse(src)); }
        catch (ParseError) { return Array.Empty<string>(); }
    }

    /// <summary>
    /// The formula text, the precondition, every output's value and pick-by expression, every binding's auto value and "Only when" condition
    /// and dice count expression and every Table binding's row/column expression, used or not: every expression a run may evaluate.
    /// </summary>
    private static IEnumerable<string?> ExpressionSources(FormulaDef? f)
    {
        yield return f?.Text;
        yield return f?.Precondition;
        yield return f?.RunKey;   // B21 #96
        foreach (var o in f?.Outputs ?? new List<FormulaOutput>())
        {
            if (o == null) continue;
            yield return o.Expr;
            if (o.PropertyChoice is { Count: > 0 }) yield return o.PropertySelect;   // only a list uses its selector, as OutputSources
            yield return o.Key;
            yield return o.Key2;
            yield return o.Margin;
            yield return o.Stated;
            yield return o.StatedTo;
            yield return o.When;
        }
        foreach (var b in f?.Bindings ?? new List<VariableBinding>())
        {
            if (b == null) continue;
            yield return b.AutoValue;
            yield return b.When;
            yield return b.DiceCountExpr;
            yield return b.DrawCount;
            if (b.Kind == BindingKind.Table) { yield return b.RowExpr; yield return b.ColExpr; }
        }
    }

    /// <summary>Collects <paramref name="facts"/> over every parsing expression of the formula (<see cref="ExpressionSources"/>); those that do not parse are skipped (they never run).</summary>
    private static List<T> Collect<T>(FormulaDef? f, Func<Quartermaster.Rules.Expr.Expr, List<T>> facts)
    {
        var found = new List<T>();
        foreach (var src in ExpressionSources(f))
        {
            if (string.IsNullOrWhiteSpace(src)) continue;
            try { found.AddRange(facts(Parser.Parse(src))); }
            catch (ParseError) { }
        }
        return found;
    }

    /// <summary>
    /// Every holder(H, P) call (see <see cref="ExprFacts.HolderReads"/>) in the formula text, the precondition, every output's value and pick-by expression, every binding's auto value
    /// and "Only when" condition and dice count expression and every Table binding's row/column expression, used or not. Expressions that do not parse are skipped (they never run).
    /// </summary>
    public static List<(string? Holder, string? Property)> HolderReads(FormulaDef f) => Collect(f, ExprFacts.HolderReads);

    /// <summary>
    /// Every keyed() call (see <see cref="ExprFacts.KeyedReads"/>) as (property name, holder name or null, key expression), from the same expressions as
    /// <see cref="HolderReads(FormulaDef)"/> (outputs' keys included). Expressions that do not parse are skipped (they never run).
    /// </summary>
    public static List<(string Property, string? Holder, Quartermaster.Rules.Expr.Expr Key)> KeyedReads(FormulaDef f) => Collect(f, ExprFacts.KeyedReads);

    /// <summary>
    /// The tables read by lookup(Table, ...) in any expression of the formula (see <see cref="ExprFacts.LookupTables"/>), each once, in the
    /// order of <see cref="HolderReads(FormulaDef)"/>; null for a call whose table is not a bare name. A Table binding's own table is not listed.
    /// </summary>
    /// <summary>B15 #102: true when any expression of the formula (those of <see cref="HolderReads(FormulaDef)"/>) calls runs().</summary>
    public static bool CallsRuns(FormulaDef f) => ExpressionSources(f).Any(src =>
    {
        if (string.IsNullOrWhiteSpace(src) || !src.Contains("runs", StringComparison.OrdinalIgnoreCase)) return false;   // cheap: most formulas never call it
        try { return ExprFacts.CallsFunction(Parser.Parse(src), "runs"); }
        catch (ParseError) { return false; }   // never runs
    });

    /// <summary>B21 #96: true when any expression of the formula calls runs() with a run key.</summary>
    public static bool CallsKeyedRuns(FormulaDef f) => ExpressionSources(f).Any(src =>
    {
        if (string.IsNullOrWhiteSpace(src) || !src.Contains("runs", StringComparison.OrdinalIgnoreCase)) return false;
        try { return ExprFacts.CallsKeyedRuns(Parser.Parse(src)); }
        catch (ParseError) { return false; }
    });

    public static List<string?> TablesRead(FormulaDef f) => Collect(f, ExprFacts.LookupTables).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Every piece aggregate call (see <see cref="ExprFacts.AggregateReads"/>) as (function, property, filter), from the same expressions as
    /// <see cref="HolderReads(FormulaDef)"/>. Expressions that do not parse are skipped (they never run).
    /// </summary>
    public static List<(string Function, string? Property, string? Filter, string? Relation)> AggregateReads(FormulaDef f) => Collect(f, ExprFacts.AggregateReads);

    /// <summary>B22 review I2: the functions a stated reveal's margin may call (pure arithmetic: they read nothing of the game).</summary>
    private static readonly HashSet<string> PureFunctions = new(StringComparer.Ordinal)
        { "if", "min", "max", "round", "floor", "ceil", "abs", "clamp", "mod" };

    /// <summary>
    /// B22 review I2: true when a stated reveal's margin <paramref name="margin"/> reads only what every player who may state the value
    /// surely sees: numbers, text, pure arithmetic (<c>if</c>, <c>min</c>, <c>max</c>, <c>round</c>, <c>floor</c>, <c>ceil</c>,
    /// <c>abs</c>, <c>clamp</c>, <c>mod</c>), Input variables with no "Only when" whose auto value (if any) is itself such an expression,
    /// Global bindings of a plain property (no expressions, not keyed, not computed from hidden data), and Unit bindings of the run's counter
    /// with no expressions that <paramref name="unitSeen"/> accepts (the runner: the stater sees that value of the counter; null, the
    /// validator: any, the runner decides in play). Otherwise a stated value checked against the margin could probe hidden data through
    /// previews (each answers whether the statement passes). Blank: true. An expression that does not parse is true here (it fails on its own).
    /// </summary>
    public static bool StatedMarginSafe(RulesPack pack, FormulaDef f, string? margin, Func<PropertyDef?, bool>? unitSeen = null)
    {
        if (string.IsNullOrWhiteSpace(margin)) return true;
        Expr.Expr e;
        try { e = Parser.Parse(margin); }
        catch (ParseError) { return true; }
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        bool Safe(Expr.Expr x) => x switch
        {
            NumberLit or TextLit or BoolLit => true,
            Unary u => Safe(u.Operand),
            Binary b => Safe(b.Left) && Safe(b.Right),
            Call c => PureFunctions.Contains(c.Function) && c.Args.All(Safe),
            VarRef v => VarSafe(v.Name),
            _ => false,
        };
        bool VarSafe(string name)
        {
            var b = (f?.Bindings ?? new List<VariableBinding>()).FirstOrDefault(x => x != null && x.Variable == name);
            if (b == null || !visiting.Add(name)) return false;   // not a binding of the formula (a property read), or a cycle: fail closed
            try
            {
                switch (b.Kind)
                {
                    case BindingKind.Input:
                        if (!string.IsNullOrWhiteSpace(b.When)) return false;
                        if (string.IsNullOrWhiteSpace(b.AutoValue)) return true;
                        try { return Safe(Parser.Parse(b.AutoValue)); }
                        catch (ParseError) { return false; }
                    case BindingKind.Global or BindingKind.Unit:
                        var p = (pack?.Properties ?? new List<PropertyDef>()).FirstOrDefault(x => x != null && x.Id == b.Property);
                        if (p == null || KeyedFacts.IsKeyed(p) || ComputedFromHidden(pack!, p) || Sources(b).Any(src => !string.IsNullOrWhiteSpace(src)))
                            return false;
                        return b.Kind == BindingKind.Global || unitSeen == null || unitSeen(p);
                    default:
                        return false;
                }
            }
            finally { visiting.Remove(name); }
        }
        return Safe(e);
    }

    /// <summary>
    /// True for a computed property whose expression reads data a viewer who does not hold every side may not see
    /// (<see cref="PropertyFacts.ReadsHidden(RulesPack, PropertyDef)"/>): its value reveals that data wherever the property is read, on the
    /// viewer's own piece and on the global holder too. A Private computed property over public inputs is not one (it is hidden only where a
    /// stored Private value would be).
    /// </summary>
    public static bool ComputedFromHidden(RulesPack pack, PropertyDef? p) => p != null && PropertyFacts.IsComputed(p) && PropertyFacts.ReadsHidden(pack, p);

    /// <summary>
    /// The variables of the formula whose value is a computed property read from hidden data (<see cref="ComputedFromHidden"/>): every Unit,
    /// Global or Holder binding of one, used or not, and every variable named like one in any expression of the formula (as
    /// <see cref="HolderReads(FormulaDef)"/> scans them). Depends on the pack alone, so the host and a guest agree.
    /// </summary>
    public static List<string> ComputedHiddenVariables(RulesPack pack, FormulaDef f)
    {
        var names = new List<string>();
        void Add(string? v) { if (!string.IsNullOrEmpty(v) && !names.Contains(v)) names.Add(v); }
        PropertyDef? ById(string? id) => id == null ? null : (pack.Properties ?? new List<PropertyDef>()).FirstOrDefault(p => p != null && p.Id == id);
        foreach (var b in f?.Bindings ?? new List<VariableBinding>())
            if (b is { Kind: BindingKind.Unit or BindingKind.Global or BindingKind.Holder } && ComputedFromHidden(pack, ById(b.Property)))
                Add(b.Variable);
        foreach (var v in Collect(f, e => Parser.Variables(e).ToList()))
            if (ComputedFromHidden(pack, pack.PropertyByName(v))) Add(v);
        return names;
    }

    /// <summary>
    /// The variables of the formula's Piece bindings whose property is not Public (<see cref="PropertyFacts.IsPublic"/>; an unknown property counts as not public):
    /// a hidden input for a viewer who does not hold every side, like a hidden computed read. Depends on the pack alone, so the host and a guest agree.
    /// </summary>
    public static IEnumerable<string> PieceBindingsHidden(RulesPack pack, FormulaDef f) => PieceBindingsHidden(pack, f, false);

    /// <summary>
    /// As <see cref="PieceBindingsHidden(RulesPack, FormulaDef)"/>, and with <paramref name="piecesMayHide"/> (the viewer's view may lack pieces
    /// or values: <c>PieceAccess.PiecesMayHide</c>, from the pack and module, so host and guest agree) every Piece binding: a masked pick of a
    /// Public property is read on the full state, where the viewer's own view has no value. Same rule as the piece aggregates.
    /// </summary>
    public static IEnumerable<string> PieceBindingsHidden(RulesPack pack, FormulaDef f, bool piecesMayHide)
    {
        if (piecesMayHide)
        {
            foreach (var b in f?.Bindings ?? new List<VariableBinding>())
                if (b is { Kind: BindingKind.Piece }) yield return b.Variable;
            yield break;
        }
        var props = pack.Properties ?? new List<PropertyDef>();
        foreach (var b in f?.Bindings ?? new List<VariableBinding>())
            if (b is { Kind: BindingKind.Piece } && !PropertyFacts.IsPublic(pack, b.Property == null ? null : props.FirstOrDefault(p => p != null && p.Id == b.Property)))
                yield return b.Variable;
    }

    /// <summary>
    /// B9 #55: the variables of the formula's Draw bindings whose pool may hold data a viewer who does not hold every side cannot see: the
    /// weight property is not Public (an unknown one counts as not public; no weight, one each, is public), the pool filter or (B16 #83) the
    /// weight expression may read hidden values (<see cref="FilterMayHide"/>, the B7 filter test), or <paramref name="piecesMayHide"/> (the viewer's view may lack pieces or
    /// values: <c>PieceAccess.PiecesMayHide</c>). Not part of <see cref="PieceBindingsHidden(RulesPack, FormulaDef, bool)"/>: a draw's pool is
    /// read on the full state and only its count k is shown after Apply (the acting side learns k), so the logged working keeps it; the
    /// formula masking masks the Draw box before Apply. Depends on the pack (and the flag) alone, so the host and a guest agree.
    /// </summary>
    public static IEnumerable<string> DrawBindingsHidden(RulesPack pack, FormulaDef f, bool piecesMayHide)
    {
        var props = pack.Properties ?? new List<PropertyDef>();
        foreach (var b in f?.Bindings ?? new List<VariableBinding>())
        {
            if (b is not { Kind: BindingKind.Draw, Variable: not null }) continue;
            if (piecesMayHide || FilterMayHide(pack, b.PieceFilter) || FilterMayHide(pack, b.WeightExpr)   // B16 #83: read on each counter, as the filter
                || (b.Property != null && !PropertyFacts.IsPublic(pack, props.FirstOrDefault(p => p != null && p.Id == b.Property))))
                yield return b.Variable;
        }
    }

    /// <summary>
    /// True when the formula reads a computed property built from hidden data: through a binding or variable (<see cref="ComputedHiddenVariables"/>)
    /// or through holder(H, P) of one anywhere in its expressions. Such a formula's working may show that data to any viewer who does not
    /// hold every side.
    /// </summary>
    public static bool ComputedReadsHidden(RulesPack pack, FormulaDef f) =>
        ComputedHiddenVariables(pack, f).Count > 0 || ComputedHolderCallHidden(pack, f);

    /// <summary>True when a holder(H, P) call anywhere in the formula reads a computed property built from hidden data.</summary>
    public static bool ComputedHolderCallHidden(RulesPack pack, FormulaDef f) =>
        HolderReads(f).Any(r => r.Property != null && ComputedFromHidden(pack, pack.PropertyByName(r.Property)));

    /// <summary>
    /// True when an aggregate in the formula may read data a viewer who does not hold every side cannot see (see <see cref="AggregateCallHidden"/>).
    /// Depends on the pack and <paramref name="piecesMayHide"/> alone, so the host and a guest agree.
    /// </summary>
    public static bool AggregateReadsHidden(RulesPack pack, FormulaDef f, bool piecesMayHide) =>
        AggregateReads(f).Any(r => AggregateCallHidden(pack, r.Function, r.Property, r.Filter, piecesMayHide, r.Relation));

    /// <summary>
    /// True when one aggregate call may read data a viewer who does not hold every side cannot see (aggregates read every piece, hidden or not):
    /// any aggregate when <paramref name="piecesMayHide"/> (the viewer's view may lack pieces or their values: a map owned by a side it does not
    /// hold, a Hideable or Obscurable trait), any count (countof, hexcount), an aggregate over a property that is not Public (or unknown), or
    /// one whose filter reads a property that is not Public, calls holder() or another aggregate, looks up a table a non-Public property
    /// overrides (<see cref="LookupHidden"/>), reads a keyed() value that is not Public or names a holder (B6), or does not parse. Otherwise (a Public
    /// property, with no filter, "", or a filter over Public properties and piece facts) it is not hidden.
    /// </summary>
    public static bool AggregateCallHidden(RulesPack pack, string function, string? property, string? filter, bool piecesMayHide)
        => AggregateCallHidden(pack, function, property, filter, piecesMayHide, null);

    /// <summary>
    /// B21 #85: <see cref="AggregateCallHidden(RulesPack, string, string?, string?, bool)"/> with an attachment relation ("Relation = Key"; null:
    /// the plain call). A relation call is hidden when its relation does not name two piece properties (<see cref="RelationKeyHidden"/>), when
    /// the key read on the evaluated counter is not Public, is computed from hidden data or has an applies-to that reads hidden data, and
    /// otherwise as the whole-game call it is (<see cref="ExprFacts.RelationCall"/>, with any key: only the names matter here).
    /// </summary>
    public static bool AggregateCallHidden(RulesPack pack, string function, string? property, string? filter, bool piecesMayHide, string? relation)
    {
        if (relation != null)
        {
            if (RelationKeyHidden(pack, function, filter, relation, out var whole)) return true;
            return AggregateCallHidden(pack, whole.Function, property, whole.Filter, piecesMayHide, null);
        }
        if (piecesMayHide || ExprFacts.IsCountAggregate(function)) return true;
        if (property == null || pack.PropertyByName(property) is not { } def || !PropertyFacts.IsPublic(pack, def)) return true;
        // B11 review: a computed property applies only where its applies-to matches, so the sum reveals what that applies-to read
        if (PropertyFacts.IsComputed(def) && PropertyFacts.AppliesToReadsHidden(pack, def)) return true;
        return FilterMayHide(pack, filter);
    }

    /// <summary>
    /// B11: the reasons an aggregate call stays hidden whatever the data (spec "B. Kept static"). Pack only. True for: a call that needs a
    /// property but names none, an unknown, Holders-only or keyed property, or one computed from hidden data (<see cref="ComputedFromHidden"/>);
    /// a filter that does not parse, calls holder(), another aggregate or keyed(), looks up a table a non-Public property overrides
    /// (<see cref="LookupHidden"/>), or names a property computed from hidden data; any side's unit filter that may read hidden data
    /// (<see cref="FilterMayHide"/>: then side() on a player's view may differ from the host's). Each of these is also hidden by
    /// <see cref="AggregateCallHidden"/>, so "today and data" stays hidden.
    /// </summary>
    public static bool AggregateCallStaticHidden(RulesPack pack, string function, string? property, string? filter)
        => AggregateCallStaticHidden(pack, function, property, filter, null);

    /// <summary>B21 #85: <see cref="AggregateCallStaticHidden(RulesPack, string, string?, string?)"/> with an attachment relation: a relation
    /// that is not two known, unkeyed piece properties, or a key that is not Public (see <see cref="RelationKeyHidden"/>), and otherwise the
    /// whole-game call it is.</summary>
    public static bool AggregateCallStaticHidden(RulesPack pack, string function, string? property, string? filter, string? relation)
    {
        if (relation != null)
        {
            if (RelationKeyHidden(pack, function, filter, relation, out var whole, data: true)) return true;
            return AggregateCallStaticHidden(pack, whole.Function, property, whole.Filter, null);
        }
        if (!ExprFacts.IsCountAggregate(function))
        {
            if (property == null || pack.PropertyByName(property) is not { } def) return true;
            if (def.Scope == PropertyScope.Holders || (def.KeyedBy != null && KeyedFacts.IsKeyed(def)) || ComputedFromHidden(pack, def)) return true;
        }
        foreach (var side in pack.Sides ?? new List<SideDef>())
            if (side != null && FilterMayHide(pack, side.UnitFilter)) return true;
        if (string.IsNullOrWhiteSpace(filter)) return false;
        Quartermaster.Rules.Expr.Expr e;
        try { e = Parser.Parse(filter); }
        catch (ParseError) { return true; }   // fail closed
        return ExprFacts.HolderReads(e).Count > 0 || ExprFacts.AggregateReads(e).Count > 0 || ExprFacts.KeyedReads(e).Count > 0
            || ExprFacts.LookupTables(e).Any(t => LookupHidden(pack, t))
            || Parser.Variables(e).Any(v => ComputedFromHidden(pack, pack.PropertyByName(v)));
    }

    /// <summary>B21 #85: true when a relation text does not name two known piece properties that are not keyed (Relation also not computed), or
    /// its key property (read on the evaluated counter) is computed from hidden data, is not Public or has an applies-to that reads hidden data
    /// (these two only without <paramref name="data"/>: for the B11 static reasons the data verdict judges the key on the counter's side);
    /// otherwise false with <paramref name="whole"/> the whole-game call of <paramref name="function"/> and <paramref name="filter"/> (with
    /// key 0) whose names the static rules judge.</summary>
    public static bool RelationKeyHidden(RulesPack pack, string function, string? filter, string relation, out (string Function, string Filter) whole,
        bool data = false)
    {
        whole = ("sum", "");
        if (ExprFacts.Relation(relation) is not { } r) return true;
        var rel = pack.PropertyByName(r.Relation);
        var key = pack.PropertyByName(r.Key);
        if (rel == null || key == null || rel.Scope == PropertyScope.Holders || key.Scope == PropertyScope.Holders) return true;
        if (KeyedFacts.IsKeyed(rel) || KeyedFacts.IsKeyed(key) || PropertyFacts.IsComputed(rel)) return true;
        if (ComputedFromHidden(pack, key)) return true;
        // the key is read on the evaluated counter: with data (B11) its side decides; without, a key that is not Public hides the call
        if (!data && (!PropertyFacts.IsPublic(pack, key) || PropertyFacts.AppliesToReadsHidden(pack, key))) return true;
        whole = ExprFacts.RelationCall(function, filter, r.Relation, r.Key, 0);
        return false;
    }

    /// <summary>
    /// The B7 filter test, shared by the piece aggregates, a Draw binding's pool (B9 #55: the runner on a player view and the formula masking)
    /// so host and guest agree: true when a unit filter read on every piece may read data a viewer who does not hold every side cannot see:
    /// it reads a property that is not Public, calls holder() or an aggregate, looks up a table a non-Public property overrides
    /// (<see cref="LookupHidden"/>), reads a keyed() value that is not Public or names a holder (B6), or does not parse (fail closed). Null,
    /// blank or a filter over Public properties and piece facts: false. Depends on the pack alone.
    /// </summary>
    public static bool FilterMayHide(RulesPack pack, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return false;   // "" matches every piece
        Quartermaster.Rules.Expr.Expr e;
        try { e = Parser.Parse(filter); }
        catch (ParseError) { return true; }   // fail closed
        return ExprFacts.HolderReads(e).Count > 0 || ExprFacts.AggregateReads(e).Count > 0
            // B11 review: a Public property whose applies-to reads hidden data reveals it (an unset value reads the Default only where it
            // applies; PropertyFacts.AppliesToReadsHidden)
            || Parser.Variables(e).Any(v => pack.PropertyByName(v) is { } p && (!PropertyFacts.IsPublic(pack, p) || PropertyFacts.AppliesToReadsHidden(pack, p)))
            || ExprFacts.LookupTables(e).Any(t => LookupHidden(pack, t))
            // B6: keyed(Property, key[, Holder]) reads its property by name, not as a variable
            || ExprFacts.KeyedReads(e).Any(k => k.Holder != null || !PropertyFacts.IsPublic(pack, pack.PropertyByName(k.Property)));
    }

    /// <summary>
    /// True when lookup() of the named table may read a non-Public property's value instead of a printed cell
    /// (<see cref="Tables.CellOverrideFacts.HiddenOverride"/>). A call whose table is not a bare name (null) fails closed when any table has one.
    /// </summary>
    public static bool LookupHidden(RulesPack pack, string? tableName)
    {
        if (tableName == null) return (pack.Tables ?? new List<TableDef>()).Any(t => t != null && Tables.CellOverrideFacts.HiddenOverride(pack, t.Id));
        return pack.TableByName(tableName) is { } t2 && Tables.CellOverrideFacts.HiddenOverride(pack, t2.Id);
    }
}
