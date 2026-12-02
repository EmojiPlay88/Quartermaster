using System.Globalization;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>
/// The reset a phase entry makes (spec #56, B15): one <see cref="ResetProperties"/> for the properties whose <see cref="PropertyDef.ResetAt"/>
/// names the phase, with the values of their <see cref="PropertyDef.ResetTo"/> (B15 #98) and the System line naming what was reset (B15 #101).
/// Pure: reads the state, changes nothing; the host executes the command.
/// </summary>
public static class ResetPlan
{
    /// <summary>
    /// The command for entering <paramref name="phase"/>, or null when no property resets there. Every such property is listed (the reducer
    /// deletes all its values, as before). Values: for each property with a reset value, every piece it applies to (its applies-to, read on
    /// the state before the reset) gets the value worked out there with the starting-value rules (no dice, holder(), runs(), aggregates, hex(),
    /// distance()); an error or a result that is not a finite number sets nothing (the value is deleted, so it starts again from its starting
    /// value) and adds a "rules" warning once per property to <paramref name="log"/>.
    /// <para>Line (<c>{phase}: reset {names}</c>, pack order; a reset value shows as <c>{name} (to {expression})</c>): a property is named when
    /// it held a value (a piece's, an existing holder's or the Global holder's, keyed or not) or has a reset value (always named: which pieces
    /// get one follows the applies-to, which may read hidden values). A property whose values
    /// may be hidden from some seat (not Public, or a piece property while pieces may hide: <see cref="PieceAccess.PiecesMayHide"/> for a
    /// viewer holding no side) is always named, as before B15, since whether it held a value would tell another seat about a hidden value.
    /// Nothing named: the text is empty and no line is logged.</para>
    /// </summary>
    public static ResetProperties? Build(GameState s, RulesPack pack, ModuleModel? model, PhaseDef phase, DiagnosticLog? log = null)
    {
        if (s == null || pack == null || phase?.Id == null) return null;
        var props = (pack.Properties ?? new()).Where(p => p?.ResetAt != null && p.ResetAt.Contains(phase.Id, StringComparer.Ordinal)).ToList();
        if (props.Count == 0) return null;

        var values = new List<LedgerSeed>();
        foreach (var p in props) values.AddRange(ResetValues(s, pack, p, log));

        var none = new HashSet<string>();
        var seesAll = HiddenValues.SeesEverything(s, pack, none);
        var piecesMayHide = !seesAll && PieceAccess.PiecesMayHide(pack, model, none);
        bool MayHide(PropertyDef p) => !seesAll && (!PropertyFacts.IsPublic(pack, p) || (p.Scope != PropertyScope.Holders && piecesMayHide));

        // A reset value is named always: which pieces get one follows the applies-to, which may read hidden values.
        var named = props.Where(p => MayHide(p) || UsesResetTo(p) || Held(s, pack, p.Id))
            .Select(p => (string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name) + (UsesResetTo(p) ? $" (to {p.ResetTo!.Trim()})" : ""))
            .ToList();
        var text = named.Count == 0 ? "" : $"{phase.Name}: reset {string.Join(", ", named)}";
        return new ResetProperties(props.Select(p => p.Id).ToList(), text) { Values = values.Count == 0 ? null : values };
    }

    /// <summary>True when a stored value of the property is in the state: at a piece key, the Global holder or a holder of the pack.</summary>
    private static bool Held(GameState s, RulesPack pack, string propertyId)
    {
        bool KeyCounts(string key) =>
            LedgerKey.TryParse(key, out var isPiece, out var id)
            && (isPiece || id == HolderDef.GlobalId || (pack.Holders ?? new()).Any(h => h != null && h.Id == id));   // a deleted holder's value is hidden
        foreach (var (key, inner) in s.Ledgers)
            if (inner != null && inner.ContainsKey(propertyId) && KeyCounts(key)) return true;
        if (s.Keyed != null)
            foreach (var (key, keyed) in s.Keyed)
                if (keyed != null && keyed.TryGetValue(propertyId, out var vs) && vs is { Count: > 0 } && KeyCounts(key)) return true;
        return false;
    }

    /// <summary>A property whose reset value is used: it has one and is a stored piece property (not Holders, not computed, not keyed).</summary>
    private static bool UsesResetTo(PropertyDef p) =>
        !string.IsNullOrWhiteSpace(p.ResetTo) && p.Scope != PropertyScope.Holders && !PropertyFacts.IsComputed(p) && !(p.KeyedBy != null && KeyedFacts.IsKeyed(p));

    /// <summary>Parsed reset value per property record (records are replaced on edit, so this never goes stale).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PropertyDef, Parsed> Cache = new();

    private sealed class Parsed(Quartermaster.Rules.Expr.Expr? expr, string? error)
    {
        public Quartermaster.Rules.Expr.Expr? Expr { get; } = expr;
        public string? Error { get; } = error;
    }

    /// <summary>The reset values of one property (empty when it has none or it failed: then a warning once per property).</summary>
    private static List<LedgerSeed> ResetValues(GameState s, RulesPack pack, PropertyDef p, DiagnosticLog? log)
    {
        var list = new List<LedgerSeed>();
        if (!UsesResetTo(p)) return list;
        var parsed = Cache.GetValue(p, d =>
        {
            try { return new Parsed(Quartermaster.Rules.Expr.Parser.Parse(d.ResetTo!), null); }
            catch (Exception ex) { return new Parsed(null, ex.Message); }
        });
        var none = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var piece in s.Pieces.Values)
        {
            if (piece == null || !PieceFilter.MatchesWithPending(p.AppliesTo, piece, s, pack, none)) continue;
            string error;
            if (parsed.Expr == null) error = parsed.Error ?? "the reset value does not parse";
            else
            {
                try
                {
                    var v = PieceFilter.EvaluateWithPending(parsed.Expr, piece, s, pack, none);
                    if (v.Kind == Quartermaster.Rules.Expr.ValueKind.Number && double.IsFinite(v.Number))
                    {
                        list.Add(new LedgerSeed(LedgerKey.Piece(piece.Id), p.Id, v.Number));
                        continue;
                    }
                    error = "the reset value is not a number";
                }
                catch (Exception ex) { error = ex.Message; }
            }
            log?.AddOnce("resetto:" + p.Id, DiagnosticSeverity.Warning, "rules",
                $"Reset value of \"{p.Name}\" failed on \"{PieceInfo.Name(piece)}\": {error}; its value was cleared");
        }
        return list;
    }
}
