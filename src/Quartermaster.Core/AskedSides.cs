using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Rules.Tables;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>B20: which side a start or end entry asks when the side is not fixed in the pack (#78: numbered by a global; #79: each unit's
/// owner). Read on the host when the entry runs; the result is recorded in the queued run, so replay never reads it again.</summary>
public static class AskedSides
{
    /// <summary>
    /// #78: the side the global property <paramref name="propertyId"/> numbers. When the global has a Labels table and the value has a label,
    /// the label names the side (its id, else its name, case ignored; a label naming no side names none), so adding or moving sides keeps
    /// the same side. Otherwise a whole value n from 1 to the number of sides gives the n-th side in pack order. Null when the property is not a readable global (missing, a piece property, keyed, kept by no global holder) or
    /// its value (its Default when unset; a computed global is worked out) is anything else, or reading it fails.
    /// </summary>
    public static string? Numbered(GameState s, RulesPack pack, ModuleModel? model, string? propertyId)
    {
        if (s == null || pack == null || string.IsNullOrEmpty(propertyId)) return null;
        if (pack.ById<PropertyDef>(propertyId) is not { } def || def.Scope == PropertyScope.Pieces
            || (def.KeyedBy != null && KeyedFacts.IsKeyed(def)) || (def.Holders != null && !def.Holders.Contains(HolderDef.GlobalId))) return null;
        double v;
        try { v = PropertyValues.GetOrDefault(s, pack, model, LedgerKey.Holder(HolderDef.GlobalId), def); }
        catch (Exception ex) when (ex is EvalError or ParseError or InvalidOperationException) { return null; }
        if (double.IsFinite(v) && PropertyLabels.Label(pack, def, v) is { } label) return SideFacts.Named(pack, label)?.Id;
        var sides = pack.Sides ?? new List<SideDef>();
        if (!double.IsFinite(v) || v != Math.Floor(v) || v < 1 || v > sides.Count) return null;
        var side = sides[(int)v - 1];
        return string.IsNullOrEmpty(side?.Id) ? null : side.Id;
    }

    /// <summary>The text logged when <see cref="Numbered"/> finds no side: it names the formula and the global, never the value (the global may
    /// be Private).</summary>
    public static string NoSideText(string formulaName, string globalName) => $"{formulaName}: {globalName} names no side, so no side is asked";
}
