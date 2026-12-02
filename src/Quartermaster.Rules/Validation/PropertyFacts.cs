using Quartermaster.Rules.Expr;
using AstExpr = Quartermaster.Rules.Expr.Expr;

namespace Quartermaster.Rules;

/// <summary>Facts about properties that depend on the pack: whether one is computed and whether every player may see its value.</summary>
public static class PropertyFacts
{
    /// <summary>True when the holder keeps the property: a property with no holder list is kept by every holder (ids compare ordinally).</summary>
    public static bool KeptBy(PropertyDef p, string holderId) => p.Holders is null || p.Holders.Contains(holderId, StringComparer.Ordinal);

    /// <summary>True when the property is computed from an expression (<see cref="PropertyDef.Expr"/> is set).</summary>
    public static bool IsComputed(PropertyDef p) => !string.IsNullOrWhiteSpace(p.Expr);

    /// <summary>
    /// True when the computed property's expression reads something a player who does not hold every side may not see: a property that is not
    /// <see cref="IsPublic"/> (directly or through another computed one), holder(), any piece aggregate, or lookup() of a table that a property
    /// which is not Public overrides (<see cref="Tables.CellOverrideFacts"/>). An expression that does not parse
    /// reads hidden, and so does a cycle (fail closed).
    /// <para>B15 #99: a read of a Global holder value is not hidden, as every player view shows the Global holder's values. Only a read that
    /// is genuinely made at the Global holder counts: in a property worked out on pieces (scope Pieces) a bare Holders-scope name reads the
    /// Global holder, and a computed Global read so is followed at the Global holder (where its Holders and Both names read the Global holder
    /// too). A property's own verdict is never decided at the Global holder, even when only the Global holder keeps it: holder(H, P) and a
    /// holder computed property work it out at any holder (kept-by is not enforced there), where its names read that holder's values (review
    /// I1, fail closed). Both-scope and holder computed properties read the holder or piece they are worked out for, as before.</para>
    /// </summary>
    public static bool ReadsHidden(RulesPack pack, PropertyDef p) => ReadsHidden(pack, p, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Where a computed property's bare names are read (B15 #99).</summary>
    private enum ReadAt { Own, Piece, Global }

    private static ReadAt NaturalContext(PropertyDef p) => p.Scope == PropertyScope.Pieces ? ReadAt.Piece : ReadAt.Own;

    /// <summary>True when a bare name of <paramref name="q"/> read <paramref name="at"/> reads the Global holder's value (B15 #99). A keyed
    /// property cannot be read bare, so it never is.</summary>
    private static bool ReadsGlobal(ReadAt at, PropertyDef q) =>
        !(q.KeyedBy != null && KeyedFacts.IsKeyed(q))
        && ((at == ReadAt.Piece && q.Scope == PropertyScope.Holders) || (at == ReadAt.Global && q.Scope != PropertyScope.Pieces));

    private static bool ReadsHidden(RulesPack pack, PropertyDef p, HashSet<string> path) => ReadsHidden(pack, p, path, NaturalContext(p));

    private static bool ReadsHidden(RulesPack pack, PropertyDef p, HashSet<string> path, ReadAt at)
    {
        if (!path.Add(p.Id)) return true;   // a cycle
        try
        {
            AstExpr e;
            try { e = Parser.Parse(p.Expr ?? ""); }
            catch (ParseError) { return true; }
            if (ExprFacts.HolderReads(e).Count > 0 || ExprFacts.AggregateReads(e).Count > 0) return true;
            // B6: a keyed() read of a property that is not public, or of a named holder's value
            foreach (var (kp, holder, _) in ExprFacts.KeyedReads(e))
                if (holder != null || !IsPublic(pack, pack.PropertyByName(kp), path)) return true;
            foreach (var v in Parser.Variables(e))
            {
                if (pack.PropertyByName(v) is not { } q) continue;
                if (ReadsGlobal(at, q))
                {
                    // the Global holder's value: seen by every player, unless computed from hidden data (followed at the Global holder)
                    if (IsComputed(q) && ReadsHidden(pack, q, path, ReadAt.Global)) return true;
                    continue;
                }
                if (!IsPublic(pack, q, path)) return true;
            }
            // lookup() of a table some property overrides reads that property on the piece it is read for. An overrider already being decided
            // (on the path: a computed override reading its own cell reads the printed cell) adds nothing beyond what that decision finds.
            foreach (var t in ExprFacts.LookupTables(e))
                if (t != null && pack.TableByName(t) is { } table
                    && Tables.CellOverrideFacts.Overriders(pack, table.Id).Any(q => !path.Contains(q.Id) && !IsPublic(pack, q, path)))
                    return true;
            return false;
        }
        finally { path.Remove(p.Id); }
    }

    /// <summary>
    /// B11 review: true when reading the property on a piece may consult data a player who does not hold every side may not see through its
    /// applies-to (<see cref="PropertyDef.AppliesTo"/>): an unset value falls back to the Default only where the applies-to matches, and a
    /// computed one applies only there, so the read's outcome reveals what the applies-to read. Hidden: an applies-to that does not parse,
    /// calls holder(), a piece aggregate or keyed(), looks up a table some non-Public property overrides, names an unknown variable, or reads
    /// a piece property that is not <see cref="IsPublic"/> or whose own applies-to (recursively) reads hidden; a computed property's
    /// expression is followed the same way. A cycle counts as hidden (fail closed). No applies-to (and not computed over such reads): false.
    /// Holders-scope reads (globals, seen by every player) are fine.
    /// </summary>
    public static bool AppliesToReadsHidden(RulesPack pack, PropertyDef? p) =>
        p != null && AppliesToReadsHidden(pack, p, new HashSet<string>(StringComparer.Ordinal));

    private static bool AppliesToReadsHidden(RulesPack pack, PropertyDef p, HashSet<string> path)
    {
        var computed = IsComputed(p);
        if (string.IsNullOrWhiteSpace(p.AppliesTo) && !computed) return false;
        if (!path.Add(p.Id ?? "")) return true;   // a cycle
        try
        {
            foreach (var src in new[] { p.AppliesTo, computed ? p.Expr : null })
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                AstExpr e;
                try { e = Parser.Parse(src); }
                catch (ParseError) { return true; }
                var isAppliesTo = ReferenceEquals(src, p.AppliesTo);
                if (isAppliesTo && (ExprFacts.HolderReads(e).Count > 0 || ExprFacts.AggregateReads(e).Count > 0 || ExprFacts.KeyedReads(e).Count > 0))
                    return true;
                if (isAppliesTo && ExprFacts.LookupTables(e).Any(t => FormulaVariables.LookupHidden(pack, t))) return true;
                foreach (var v in Parser.Variables(e))
                {
                    if (pack.PropertyByName(v) is not { } q) { if (isAppliesTo) return true; continue; }   // unknown: fail closed
                    if (q.Scope == PropertyScope.Holders) continue;
                    if ((isAppliesTo && !IsPublic(pack, q)) || AppliesToReadsHidden(pack, q, path)) return true;
                }
            }
            return false;
        }
        finally { path.Remove(p.Id ?? ""); }
    }

    /// <summary>
    /// True when every player sees the property's value: it is Public and, if computed, reads nothing hidden (see <see cref="ReadsHidden(RulesPack, PropertyDef)"/>).
    /// A missing property (null) is not public.
    /// </summary>
    public static bool IsPublic(RulesPack pack, PropertyDef? p) => IsPublic(pack, p, new HashSet<string>(StringComparer.Ordinal));

    private static bool IsPublic(RulesPack pack, PropertyDef? p, HashSet<string> path) =>
        p != null && p.Visibility == Visibility.Public && !(IsComputed(p) && ReadsHidden(pack, p, path));

    /// <summary>
    /// The names of the first cycle through computed properties that starts and ends at <paramref name="p"/> (the closing name is repeated, so A to B to A
    /// gives A, B, A), or null when <paramref name="p"/> is not computed from itself. Expressions that do not parse have no edges.
    /// </summary>
    public static IReadOnlyList<string>? CycleFrom(RulesPack pack, PropertyDef p)
    {
        if (!IsComputed(p)) return null;
        var names = new List<string> { p.Name };
        var onPath = new HashSet<string>(StringComparer.Ordinal) { p.Id };
        return Visit(p) ? names : null;

        bool Visit(PropertyDef q)
        {
            IReadOnlyList<string> vars;
            try { vars = Parser.Variables(Parser.Parse(q.Expr ?? "")); }
            catch (ParseError) { return false; }
            foreach (var v in vars)
            {
                if (pack.PropertyByName(v) is not { } next || !IsComputed(next)) continue;
                if (next.Id == p.Id) { names.Add(next.Name); return true; }
                if (!onPath.Add(next.Id)) continue;
                names.Add(next.Name);
                if (Visit(next)) return true;
                names.RemoveAt(names.Count - 1);
                onPath.Remove(next.Id);
            }
            return false;
        }
    }
}
