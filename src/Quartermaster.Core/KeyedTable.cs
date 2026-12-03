using Quartermaster.Rules;
using Quartermaster.Rules.Tables;

namespace Quartermaster.Core;

/// <summary>One keyed value of a counter or holder (B6): its property, key, value (the Default when none is stored) and whether one is stored.</summary>
public sealed record KeyedRow(PropertyDef Property, string Key, double Value, bool Stored);

/// <summary>One hex of the Places tab: its name and one value per <see cref="PlacesResult.Columns"/> entry (null = none stored).</summary>
public sealed record PlaceRow(string Hex, IReadOnlyList<double?> Values);

/// <summary>The Places tab: the place properties (columns, pack order) and the hexes with a stored place value.</summary>
public sealed record PlacesResult(IReadOnlyList<PropertyDef> Columns, IReadOnlyList<PlaceRow> Rows);

/// <summary>Pure models of the Ledger's keyed values (B6): the small table of one row's keyed values and the Places tab.</summary>
public static class KeyedTable
{
    /// <summary>
    /// The keyed values of a ledger row of <paramref name="view"/>, property by property in pack order. A piece row lists the keyed Pieces and Both
    /// properties that apply to it, a holder row the keyed Holders and Both properties that holder keeps; place properties are left out (they have
    /// the Places tab). A table-keyed property lists every row key of its table, in table order; a turn-keyed one its stored keys and the current
    /// turn, ascending.
    /// </summary>
    public static IReadOnlyList<KeyedRow> For(GameState view, RulesPack pack, string ledgerKey)
    {
        var rows = new List<KeyedRow>();
        if (view == null || pack == null || !LedgerKey.TryParse(ledgerKey, out var isPiece, out var id)) return rows;
        PieceInstance? piece = null;
        if (isPiece && !view.Pieces.TryGetValue(id, out piece)) return rows;
        foreach (var p in pack.Properties)
        {
            if (p == null || !KeyedFacts.IsKeyed(p) || KeyedFacts.IsPlace(p)) continue;
            if (isPiece ? p.Scope == PropertyScope.Holders || !PieceFilter.Compile(p.AppliesTo, view, pack)(piece!)
                    : p.Scope == PropertyScope.Pieces || !PropertyFacts.KeptBy(p, id)) continue;
            var parts = KeyedFacts.Parts(p.KeyedBy);
            var storedKeys = KeyedValues.Keys(view, ledgerKey, p.Id);
            IEnumerable<string> keys;
            if (parts.Count == 2)
            {
                // B21 #89: every combination of the parts' candidates (at most PairRowLimit), then every other stored key
                var a = Candidates(view, pack, parts[0], storedKeys.Select(k => Part(k, 0)));
                var b = Candidates(view, pack, parts[1], storedKeys.Select(k => Part(k, 1)));
                if (a == null || b == null) continue;
                var combos = (long)a.Count * b.Count <= PairRowLimit
                    ? a.SelectMany(x => b.Select(y => x + KeyedValues.PairSeparator + y)).ToList()
                    : new List<string>();
                foreach (var k in storedKeys) if (!combos.Contains(k, StringComparer.Ordinal)) combos.Add(k);
                keys = combos;
            }
            else if (parts.Count == 1 && Candidates(view, pack, parts[0], storedKeys) is { } one) keys = one;
            else continue;
            foreach (var k in keys)
            {
                var v = KeyedValues.Get(view, ledgerKey, p.Id, k);
                rows.Add(new KeyedRow(p, k, v ?? p.Default, v != null));
            }
        }
        return rows;
    }

    /// <summary>B21 #89: the most combinations a key of two parts lists in the Ledger (stored keys are listed besides).</summary>
    public const int PairRowLimit = 400;

    /// <summary>The keys one part offers: a table's row keys in table order (null when the table is missing); a turn's stored keys (from
    /// <paramref name="stored"/>) and the current turn, ascending.</summary>
    private static List<string>? Candidates(GameState view, RulesPack pack, (KeyKind Kind, string? TableId) part, IEnumerable<string?> stored)
    {
        if (part.Kind == KeyKind.Table)
            return pack.ById<TableDef>(part.TableId!) is { } table ? table.RowKeys.Select(TableLookup.Normalise).Distinct(StringComparer.Ordinal).ToList() : null;
        var list = stored.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var current = ((int)PieceFilter.TurnOf(view)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!list.Contains(current, StringComparer.Ordinal)) list.Add(current);
        return list.OrderBy(k => KeyedValues.TurnOf(k) ?? int.MaxValue).ThenBy(k => k, StringComparer.Ordinal).ToList();
    }

    /// <summary>One part of a stored key of two parts; null when the key has no separator.</summary>
    private static string? Part(string key, int i)
    {
        var bits = key.Split(KeyedValues.PairSeparator);
        return bits.Length == 2 ? bits[i] : null;
    }

    /// <summary>
    /// The Places tab of <paramref name="view"/>: the place properties as columns (pack order) and one row per hex with any stored place value,
    /// ordered by name (ordinal, ignoring case); <paramref name="filter"/> (trimmed) keeps the hexes whose name contains it, ignoring case.
    /// </summary>
    public static PlacesResult Places(GameState view, RulesPack pack, string filter)
    {
        var cols = (pack?.Properties ?? new()).Where(KeyedFacts.IsPlace).ToList();
        var rows = new List<PlaceRow>();
        if (view?.Keyed == null || cols.Count == 0 || !view.Keyed.TryGetValue(LedgerKey.Holder(HolderDef.GlobalId), out var props) || props == null)
            return new PlacesResult(cols, rows);
        var hexes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cols)
            if (props.TryGetValue(c.Id, out var values) && values != null)
                foreach (var k in values.Keys) if (seen.Add(k)) hexes.Add(k);
        var f = (filter ?? "").Trim();
        foreach (var hex in hexes.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ThenBy(h => h, StringComparer.Ordinal))
        {
            if (f.Length > 0 && !hex.Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
            rows.Add(new PlaceRow(hex, cols.Select(c => KeyedValues.Get(view, LedgerKey.Holder(HolderDef.GlobalId), c.Id, hex)).ToList()));
        }
        return new PlacesResult(cols, rows);
    }
}
