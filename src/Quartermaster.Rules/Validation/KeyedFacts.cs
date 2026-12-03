namespace Quartermaster.Rules;

/// <summary>How a keyed property is keyed (see <see cref="PropertyDef.KeyedBy"/>). B21 #89: <see cref="Pair"/> is a key of two parts
/// (<see cref="KeyedFacts.Parts"/>).</summary>
public enum KeyKind { None, Table, Turn, Hex, Pair }

/// <summary>Facts about <see cref="PropertyDef.KeyedBy"/>: the three forms, and how the Workbench shows them.</summary>
public static class KeyedFacts
{
    private const string TablePrefix = "table:";

    /// <summary>
    /// The form of a keyed-by text (trimmed, case-insensitive): <c>table:{id}</c>, <c>turn</c> or <c>hex</c>. Blank gives (None, null);
    /// any other text, and <c>table:</c> without an id, gives (None, null) too (see <see cref="IsMalformed"/>).
    /// </summary>
    public static (KeyKind Kind, string? TableId) Parse(string? keyedBy)
    {
        if (keyedBy != null && keyedBy.Contains(',') && PairParts(keyedBy) != null) return (KeyKind.Pair, null);
        return Single(keyedBy);
    }

    /// <summary>B21 #89: the parts of a keyed-by text: one for a one-part form (table, turn or hex), two for a pair, none when not keyed or
    /// malformed. A pair is two forms joined by a comma, each <c>table:{id}</c> or <c>turn</c>, at most one <c>turn</c> (<c>hex</c> keeps a
    /// key of one part: a place).</summary>
    public static IReadOnlyList<(KeyKind Kind, string? TableId)> Parts(string? keyedBy)
    {
        if (keyedBy != null && keyedBy.Contains(',') && PairParts(keyedBy) is { } pair) return pair;
        var one = Single(keyedBy);
        return one.Kind == KeyKind.None ? Array.Empty<(KeyKind, string?)>() : new[] { one };
    }

    /// <summary>B21 #89: true for a property whose key has two parts.</summary>
    public static bool IsPair(PropertyDef? p) => p?.KeyedBy is not null && p.KeyedBy.Contains(',') && PairParts(p.KeyedBy) != null;

    /// <summary>The two parts of a pair text, or null when it is not a valid pair.</summary>
    private static (KeyKind, string?)[]? PairParts(string text)
    {
        var bits = text.Split(',');
        if (bits.Length != 2) return null;
        var a = Single(bits[0]);
        var b = Single(bits[1]);
        bool Ok((KeyKind Kind, string?) x) => x.Kind is KeyKind.Table or KeyKind.Turn;
        if (!Ok(a) || !Ok(b) || (a.Kind == KeyKind.Turn && b.Kind == KeyKind.Turn)) return null;
        return new[] { a, b };
    }

    private static (KeyKind Kind, string? TableId) Single(string? keyedBy)
    {
        var s = keyedBy?.Trim();
        if (string.IsNullOrEmpty(s)) return (KeyKind.None, null);
        if (s.Equals("turn", StringComparison.OrdinalIgnoreCase)) return (KeyKind.Turn, null);
        if (s.Equals("hex", StringComparison.OrdinalIgnoreCase)) return (KeyKind.Hex, null);
        if (s.StartsWith(TablePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var id = s.Substring(TablePrefix.Length).Trim();
            if (id.Length > 0) return (KeyKind.Table, id);
        }
        return (KeyKind.None, null);
    }

    /// <summary>True when the text is not blank but is none of the three forms.</summary>
    public static bool IsMalformed(string? keyedBy) => !string.IsNullOrWhiteSpace(keyedBy) && Parse(keyedBy).Kind == KeyKind.None;

    /// <summary>True when the property keeps one value per key. The null check comes first, so a pack without keyed properties pays nothing.</summary>
    public static bool IsKeyed(PropertyDef? p) => p?.KeyedBy is not null && Parse(p.KeyedBy).Kind != KeyKind.None;

    /// <summary>True for a place property: keyed by hex.</summary>
    public static bool IsPlace(PropertyDef? p) => p?.KeyedBy is not null && Parse(p.KeyedBy).Kind == KeyKind.Hex;

    /// <summary>The Workbench's text for a keyed-by value: <c>Turn</c>, <c>Hex (place)</c>, <c>Table: {name}</c>, blank for none; a malformed value is shown as written.</summary>
    public static string Display(RulesPack pack, string? keyedBy)
    {
        var parts = Parts(keyedBy);
        if (parts.Count == 0) return keyedBy?.Trim() ?? "";
        return string.Join(", ", parts.Select(x => x.Kind switch
        {
            KeyKind.Turn => "Turn",
            KeyKind.Hex => "Hex (place)",
            _ => "Table: " + (pack.ById<TableDef>(x.TableId!)?.Name ?? x.TableId),
        }));
    }

    /// <summary>The keyed-by value for a Workbench text (the reverse of <see cref="Display"/>): null for blank; text that is none of the displayed forms is kept (trimmed) so the validator reports it.</summary>
    public static string? FromDisplay(RulesPack pack, string text)
    {
        var s = text?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        // B21 #89: "Turn, Table: Hulls" (a table name may hold a comma: every split is tried, left to right)
        for (var at = s.IndexOf(','); at > 0; at = s.IndexOf(',', at + 1))
        {
            var left = OneFromDisplay(pack, s.Substring(0, at));
            var right = OneFromDisplay(pack, s.Substring(at + 1));
            if (left != null && right != null && Parse(left + ", " + right).Kind == KeyKind.Pair) return left + ", " + right;
        }
        return OneFromDisplay(pack, s) ?? s;
    }

    /// <summary>One displayed form (<c>Turn</c>, <c>Hex (place)</c>, <c>Table: {name}</c>) as its keyed-by text; null for anything else.</summary>
    private static string? OneFromDisplay(RulesPack pack, string text)
    {
        var s = text.Trim();
        if (s.Equals("Turn", StringComparison.OrdinalIgnoreCase)) return "turn";
        if (s.Equals("Hex (place)", StringComparison.OrdinalIgnoreCase)) return "hex";
        const string shown = "Table:";
        if (s.StartsWith(shown, StringComparison.OrdinalIgnoreCase))
        {
            var name = s.Substring(shown.Length).Trim();
            if (pack.TableByName(name) is { } t) return TablePrefix + t.Id;
        }
        return null;
    }
}
