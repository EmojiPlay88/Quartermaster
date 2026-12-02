using AstExpr = Quartermaster.Rules.Expr.Expr;

namespace Quartermaster.Rules.Expr;

/// <summary>Static facts about a parsed expression.</summary>
public static class ExprFacts
{
    /// <summary>
    /// True when the expression reads nothing about a particular piece: no Pieces/Both property, no
    /// name(), marker(), has(), side() or map() call, and no runs() of a formula that needs a unit. Bare names of a lookup table or holder() arguments are
    /// not property reads; unknown names count as piece-level.
    /// </summary>
    public static bool IsGameLevel(AstExpr e, RulesPack pack) => Check(e, pack);

    /// <summary>
    /// Every holder(H, P) call in the expression, in text order, as (holder name, property name). A holder() call whose arguments are not
    /// bare names gives (null, null): it cannot be resolved, so callers that mask treat it as reading an unknown holder.
    /// </summary>
    public static List<(string? Holder, string? Property)> HolderReads(AstExpr e)
    {
        var found = new List<(string?, string?)>();
        Walk(e);
        return found;

        void Walk(AstExpr x)
        {
            switch (x)
            {
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function == "holder")
                        found.Add(c.Args is [VarRef h, VarRef p] ? (h.Name, p.Name) : (null, null));
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>
    /// The table named by every lookup(Table, ...) call in the expression, in text order (<c>lookuprange</c> is not one: it searches a row's
    /// values, never a piece's own cell). A call whose first argument is not a bare name gives null.
    /// </summary>
    public static List<string?> LookupTables(AstExpr e)
    {
        var found = new List<string?>();
        Walk(e);
        return found;

        void Walk(AstExpr x)
        {
            switch (x)
            {
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function == "lookup") found.Add(c.Args.Count > 0 && c.Args[0] is VarRef t ? t.Name : null);
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>
    /// Every keyed(Property, key) / keyed(Property, key, Holder) call in the expression, in text order, as (property name, holder name or null, key expression).
    /// A call whose property is not a bare name is left out (it cannot be resolved; it fails when run).
    /// </summary>
    public static List<(string Property, string? Holder, AstExpr Key)> KeyedReads(AstExpr e)
    {
        var found = new List<(string, string?, AstExpr)>();
        Walk(e);
        return found;

        void Walk(AstExpr x)
        {
            switch (x)
            {
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function == "keyed" && c.Args.Count >= 2 && c.Args[0] is VarRef p)
                        found.Add((p.Name, c.Args.Count > 2 ? KeyedHolder(c.Args[2]) : null, c.Args[1]));
                    // B21 #89: keyed2(Property, k1, k2[, Holder]) reads the same way; its key expression is the first part
                    if (c.Function == "keyed2" && c.Args.Count >= 3 && c.Args[0] is VarRef p2)
                        found.Add((p2.Name, c.Args.Count > 3 ? KeyedHolder(c.Args[3]) : null, c.Args[1]));
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>
    /// B14: the holder text of keyed()'s third argument: a bare name or a quoted text (a holder name, spaces allowed, or a holder id), resolved
    /// with <see cref="Quartermaster.Rules.RulesPack.HolderByRef"/>; null for any other expression (keyed() needs a holder name).
    /// </summary>
    public static string? KeyedHolder(AstExpr arg) => arg switch { VarRef v => v.Name, TextLit t => t.Value, _ => null };

    private static readonly HashSet<string> WholeGameAggregates = new() { "sum", "countof", "maxof", "minof" };
    private static readonly HashSet<string> HexAggregates = new() { "hexsum", "hexcount", "hexmax", "hexmin" };
    private static readonly HashSet<string> AttachedAggregates = new() { "attachedsum", "attachedcount", "attachedmax", "attachedmin" };

    /// <summary>True for the piece-sum functions: sum, countof, maxof, minof and the hex* ones (lower-case name).</summary>
    public static bool IsAggregate(string function) => WholeGameAggregates.Contains(function) || HexAggregates.Contains(function) || AttachedAggregates.Contains(function);

    /// <summary>True for the aggregates over this piece's hex (hexsum, hexcount, hexmax, hexmin): they need a piece being evaluated.</summary>
    public static bool IsHexAggregate(string function) => HexAggregates.Contains(function);

    /// <summary>True for the aggregates over the pieces attached to this piece (attachedsum, attachedcount, attachedmax, attachedmin): they need a piece being evaluated.</summary>
    public static bool IsAttachedAggregate(string function) => AttachedAggregates.Contains(function);

    /// <summary>True for the aggregates that read from the piece being evaluated (the hex* and attached* ones), so they have no meaning without one.</summary>
    public static bool NeedsPiece(string function) => IsHexAggregate(function) || IsAttachedAggregate(function);

    /// <summary>
    /// The property name (bare first argument, none for countof/hexcount) and the filter text (the text literal argument, null when omitted)
    /// of an aggregate call. The parser guarantees these shapes; for a hand-built call a misplaced argument reads as absent.
    /// </summary>
    public static (string? Property, string? Filter) AggregateArgs(Call c) =>
        (c.Args.Count > 0 ? (c.Args[0] as VarRef)?.Name : null, c.Args.OfType<TextLit>().FirstOrDefault()?.Value);

    /// <summary>B21 #85: the attachment relation text of an attached* call (its second text argument: after the filter), as written; null
    /// for every other call and for an attached* call without one.</summary>
    public static string? AggregateRelation(Call c) =>
        IsAttachedAggregate(c.Function) ? c.Args.OfType<TextLit>().Skip(1).FirstOrDefault()?.Value : null;

    /// <summary>B21 #85: the two property names of a relation text <c>Relation = Key</c> (or <c>==</c>; names trimmed, each a bare name as a
    /// formula writes it); null when the text is not of that form.</summary>
    public static (string Relation, string Key)? Relation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var at = text.IndexOf('=');
        if (at < 0) return null;
        var left = text.Substring(0, at);
        var right = text.Substring(at + 1);
        if (right.StartsWith('=')) right = right.Substring(1);
        if (left.EndsWith('!') || left.EndsWith('<') || left.EndsWith('>') || right.Contains('=')) return null;
        left = left.Trim();
        right = right.Trim();
        return IsName(left) && IsName(right) ? (left, right) : null;

        static bool IsName(string s) =>
            s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_') && s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
    }

    /// <summary>B21 #85: the whole-game call a relation call is: sum, countof, maxof or minof over the filter <c>(filter) and has(Relation) and
    /// Relation == key</c> (the user's filter first, so its side() test rules a counter out before the relation is read; no filter: the
    /// relation test alone). <paramref name="key"/> is the evaluated counter's whole-number key.</summary>
    public static (string Function, string Filter) RelationCall(string fn, string? filter, string relation, string keyProperty, long key)
    {
        var whole = fn switch { "attachedcount" => "countof", "attachedmax" => "maxof", "attachedmin" => "minof", _ => "sum" };
        var test = $"has({relation}) and {relation} == {key.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        return (whole, string.IsNullOrWhiteSpace(filter) ? test : $"({filter}) and {test}");
    }

    /// <summary>
    /// Every aggregate call (see <see cref="IsAggregate"/>) in the expression, in text order, as (function, property, filter, relation) from
    /// <see cref="AggregateArgs"/> and <see cref="AggregateRelation"/> (B21 #85; null without one). Aggregates nested in another call's
    /// arguments are found too; a filter's text is not parsed.
    /// </summary>
    public static List<(string Function, string? Property, string? Filter, string? Relation)> AggregateReads(AstExpr e)
    {
        var found = new List<(string, string?, string?, string?)>();
        Walk(e);
        return found;

        void Walk(AstExpr x)
        {
            switch (x)
            {
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (IsAggregate(c.Function))
                    {
                        var (property, filter) = AggregateArgs(c);
                        found.Add((c.Function, property, filter, AggregateRelation(c)));
                    }
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>B11: the first non-Public Units property (PropertyFacts.IsPublic false; computed counts) the filter reads, in evaluation
    /// order (left to right through and/or/not, comparisons and calls), before its first side() call; null when it has no side() call or
    /// reads none before it.</summary>
    public static string? PrivateReadBeforeSide(RulesPack pack, AstExpr filter)
    {
        string? first = null;
        bool sawSide = false;
        Walk(filter);
        return sawSide ? first : null;

        void Walk(AstExpr x)
        {
            if (sawSide) return;
            switch (x)
            {
                case VarRef v:
                    if (first == null && pack.PropertyByName(v.Name) is { } p && p.Scope != PropertyScope.Holders && !PropertyFacts.IsPublic(pack, p)) first = p.Name;
                    break;
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function is "side" or "alliance") { sawSide = true; break; }   // B20: alliance() reads the side too
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>True for the aggregates that count pieces (countof, hexcount, attachedcount) rather than read a property.</summary>
    public static bool IsCountAggregate(string function) => function is "countof" or "hexcount" or "attachedcount";

    /// <summary>True when the expression calls the named function anywhere.</summary>
    public static bool CallsFunction(AstExpr e, string function) => e switch
    {
        Unary u => CallsFunction(u.Operand, function),
        Binary b => CallsFunction(b.Left, function) || CallsFunction(b.Right, function),
        Call c => c.Function == function || c.Args.Any(a => CallsFunction(a, function)),
        _ => false,
    };

    /// <summary>B21 #96: true when the expression calls runs() with a run key (a third argument): a count over every counter's runs.</summary>
    public static bool CallsKeyedRuns(AstExpr e) => e switch
    {
        Unary u => CallsKeyedRuns(u.Operand),
        Binary b => CallsKeyedRuns(b.Left) || CallsKeyedRuns(b.Right),
        Call c => (c.Function == "runs" && c.Args.Count > 2) || c.Args.Any(CallsKeyedRuns),
        _ => false,
    };

    /// <summary>A formula that needs a unit (a Unit binding, a same-hex Piece or Draw binding or a Unit output) or is offered on counter menus (B17 #95),
    /// as <c>PieceFilter.FormulasFor</c> tests it: its runs are counted per counter.</summary>
    private static bool NeedsUnit(FormulaDef? f) =>
        f != null && (f.OnCounterMenu || (f.Bindings ?? new()).Any(b => b?.Kind == BindingKind.Unit || (b?.Kind is BindingKind.Piece or BindingKind.Draw && b.SameHex)) || (f.Outputs ?? new()).Any(o => o?.Target == OutputTarget.Unit));

    private static bool Check(AstExpr e, RulesPack pack)
    {
        switch (e)
        {
            case VarRef v:
                var p = pack.PropertyByName(v.Name);
                return p is not null && p.Scope == PropertyScope.Holders;
            case Unary u: return Check(u.Operand, pack);
            case Binary b: return Check(b.Left, pack) && Check(b.Right, pack);
            case Call c:
                if (c.Function is "name" or "marker" or "layer" or "has" or "side" or "alliance" or "map") return false;
                if (NeedsPiece(c.Function)) return false;
                if (c.Function == "hex") return false;   // B6: the hex of the piece being evaluated
                if (c.Function == "keyed")
                {
                    // B6: a Pieces/Both property is read on the piece (unless a holder is named); otherwise only the key is walked
                    if (c.Args.Count < 2 || c.Args[0] is not VarRef kp) return false;
                    if (c.Args.Count == 2 && pack.PropertyByName(kp.Name) is not { Scope: PropertyScope.Holders }) return false;
                    return Check(c.Args[1], pack);
                }
                if (c.Function == "keyed2")
                {
                    // B21 #89: as keyed(), with two keys and the holder fourth
                    if (c.Args.Count < 3 || c.Args[0] is not VarRef kp2) return false;
                    if (c.Args.Count == 3 && pack.PropertyByName(kp2.Name) is not { Scope: PropertyScope.Holders }) return false;
                    return Check(c.Args[1], pack) && Check(c.Args[2], pack);
                }
                if (IsAggregate(c.Function)) return true;   // the property and filter are read per piece, whatever they name
                if (c.Function == "runs" && c.Args.Count > 0 && c.Args[0] is TextLit id && NeedsUnit(pack.ById<FormulaDef>(id.Value)))
                    return false;   // the runs of a unit formula are counted per counter
                int skip = c.Function is "lookup" or "lookuprange" ? 1 : c.Function == "holder" ? 2 : 0;
                for (int i = skip; i < c.Args.Count; i++)
                    if (!Check(c.Args[i], pack)) return false;
                return true;
            default: return true;
        }
    }
}
