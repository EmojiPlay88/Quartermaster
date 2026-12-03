using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

public enum LedgerTabKind { Units, Holders, Everything, User, Places }

public enum LedgerGrouping { None, Map, Side }

/// <summary>A personal ledger tab (stored per module on this PC, never in the rules pack).</summary>
public sealed record UserLedgerTab(string Name, string? Filter, IReadOnlyList<string> ColumnIds, bool IncludeHolders, string? Notes);

/// <summary>Key: "units", "holders", "all", "places" (B6) or "user:&lt;name&gt;".</summary>
public sealed record LedgerTabDef(string Key, string Title, LedgerTabKind Kind, UserLedgerTab? User);

/// <summary>A ledger row plus what the UI needs to group, edit and picture it. Group headers carry <see cref="IsGroupHeader"/>.</summary>
public sealed record LedgerRowEx(LedgerRow Row, string? PieceId, string? SideId, string? MapName, bool IsGroupHeader);

public sealed record LedgerTabResult(IReadOnlyList<PropertyDef> Columns, IReadOnlyList<LedgerRowEx> Rows, int Count, string? FilterError);

/// <summary>UI-free model behind the Ledger window's tabs: fixed and user tabs, columns, side filter, grouping and CSV.</summary>
public static class LedgerTabs
{
    private const string NoSide = "No side";

    /// <summary>The three fixed tabs, then the user tabs in order.</summary>
    public static IReadOnlyList<LedgerTabDef> Tabs(IReadOnlyList<UserLedgerTab> user)
    {
        var list = new List<LedgerTabDef>
        {
            new("units", "Units", LedgerTabKind.Units, null),
            new("holders", "Depots & Global", LedgerTabKind.Holders, null),
            new("all", "Everything", LedgerTabKind.Everything, null),
        };
        foreach (var u in user ?? Array.Empty<UserLedgerTab>())
            list.Add(new LedgerTabDef("user:" + u.Name, u.Name, LedgerTabKind.User, u));
        return list;
    }

    /// <summary>As <see cref="Tabs(IReadOnlyList{UserLedgerTab})"/>, with the Places tab (B6, key "places") after Everything when
    /// <paramref name="pack"/> has a place property (keyed by hex). Its rows come from <see cref="KeyedTable.Places"/>.</summary>
    public static IReadOnlyList<LedgerTabDef> Tabs(IReadOnlyList<UserLedgerTab> user, RulesPack? pack)
    {
        var list = Tabs(user);
        if (pack?.Properties?.Any(KeyedFacts.IsPlace) != true) return list;
        var withPlaces = list.ToList();
        withPlaces.Insert(3, new LedgerTabDef("places", "Places", LedgerTabKind.Places, null));
        return withPlaces;
    }

    public static IReadOnlyList<PropertyDef> ColumnsFor(LedgerTabDef tab, RulesPack p)
    {
        if (tab.Kind == LedgerTabKind.Places) return Array.Empty<PropertyDef>();   // its columns are the place properties (KeyedTable.Places)
        var all = LedgerTable.Columns(p);
        switch (tab.Kind)
        {
            case LedgerTabKind.Units: return all.Where(c => c.Scope != PropertyScope.Holders).ToList();
            case LedgerTabKind.Holders: return all.Where(c => c.Scope != PropertyScope.Pieces).ToList();
            case LedgerTabKind.Everything: return all;
            default:
                var ids = tab.User?.ColumnIds ?? Array.Empty<string>();
                var picked = new List<PropertyDef>();
                foreach (var id in ids)
                {
                    var def = all.FirstOrDefault(c => c.Id == id);
                    if (def != null && !picked.Contains(def)) picked.Add(def);
                }
                return picked.Count > 0 ? picked : all.Where(c => c.Scope != PropertyScope.Holders).ToList();
        }
    }

    public static LedgerTabResult Rows(LedgerTabDef tab, GameState view, RulesPack p, ModuleModel m,
        string filter, string? sideId, LedgerGrouping group, bool includeEmpty)
    {
        if (tab.Kind == LedgerTabKind.Places) return new LedgerTabResult(Array.Empty<PropertyDef>(), Array.Empty<LedgerRowEx>(), 0, null);
        var cols = ColumnsFor(tab, p);
        var allCols = LedgerTable.Columns(p);
        var map = cols.Select(c => allCols.ToList().FindIndex(a => a.Id == c.Id)).ToArray();

        string? error = null;
        if (tab.Kind == LedgerTabKind.User) error = FilterError(tab.User?.Filter, p);
        if (error != null) return new LedgerTabResult(cols, Array.Empty<LedgerRowEx>(), 0, error);

        var baseRows = LedgerTable.Rows(view, p, m, "", includeEmpty);
        var sideOf = Ownership.PieceSides(view, p);
        Func<PieceInstance, bool> userFilter = tab.Kind == LedgerTabKind.User ? PieceFilter.Compile(tab.User?.Filter, view, p, m) : _ => true;

        var holders = new List<LedgerRowEx>();
        var units = new List<LedgerRowEx>();
        foreach (var r in baseRows)
        {
            if (!LedgerKey.TryParse(r.Key, out var isPiece, out var id)) continue;
            Dictionary<int, string>? errors = null;   // a failed computed cell keeps its message in the tab's own column order
            if (r.Errors != null)
                for (var j = 0; j < map.Length; j++)
                    if (r.Errors.TryGetValue(map[j], out var message)) (errors ??= new())[j] = message;
            HashSet<int>? notKept = null;
            if (r.NotKept != null)
                for (var j = 0; j < map.Length; j++)
                    if (r.NotKept.Contains(map[j])) (notKept ??= new()).Add(j);
            var projected = new LedgerRow(r.Key, r.Name, r.Kind, map.Select(i => i >= 0 && i < r.Values.Count ? r.Values[i] : null).ToList(), errors, notKept);
            if (!isPiece) { holders.Add(new LedgerRowEx(projected, null, null, null, false)); continue; }
            if (!view.Pieces.TryGetValue(id, out var piece)) continue;
            var side = sideOf(piece);
            var mapObj = m.Maps.FirstOrDefault(x => x.Id == piece.MapId) ?? m.Maps.FirstOrDefault(x => x.Name == piece.MapId);
            units.Add(new LedgerRowEx(projected, id, side, mapObj?.Name ?? piece.MapId, false));
            if (tab.Kind == LedgerTabKind.User && !userFilter(piece)) units.RemoveAt(units.Count - 1);
        }

        var unitTab = tab.Kind is LedgerTabKind.Units or LedgerTabKind.User;
        if (unitTab && !string.IsNullOrEmpty(sideId)) units = units.Where(u => u.SideId == sideId).ToList();

        IEnumerable<LedgerRowEx> chosen = tab.Kind switch
        {
            LedgerTabKind.Units => units,
            LedgerTabKind.Holders => holders,
            LedgerTabKind.Everything => holders.Concat(units),
            _ => (tab.User?.IncludeHolders ?? false) ? holders.Concat(units) : units,
        };

        var f = filter?.Trim() ?? "";
        var rows = f.Length == 0
            ? chosen.ToList()
            : chosen.Where(r => r.Row.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Row.Kind.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        var count = rows.Count;

        // Depots & Global and user tabs: a holder-only column that names its holders is dropped when no row shown keeps it.
        if (tab.Kind is LedgerTabKind.Holders or LedgerTabKind.User)
        {
            var keep = new List<int>();
            for (var j = 0; j < cols.Count; j++)
                if (cols[j].Scope != PropertyScope.Holders || cols[j].Holders is null
                    || rows.Any(r => r.PieceId == null && r.Row.NotKept?.Contains(j) != true))
                    keep.Add(j);
            if (keep.Count < cols.Count)
            {
                cols = keep.Select(j => cols[j]).ToList();
                rows = rows.Select(r => r with { Row = Pick(r.Row, keep) }).ToList();
            }
        }

        if (unitTab && group != LedgerGrouping.None)
        {
            var lead = rows.Where(r => r.PieceId == null).ToList();
            var body = rows.Where(r => r.PieceId != null).ToList();
            var groups = new List<(string Title, List<LedgerRowEx> Items)>();
            if (group == LedgerGrouping.Map)
            {
                foreach (var r in body)
                {
                    var title = r.MapName ?? "";
                    var at = groups.FindIndex(x => x.Title == title);
                    if (at < 0) { groups.Add((title, new List<LedgerRowEx>())); at = groups.Count - 1; }
                    groups[at].Items.Add(r);
                }
            }
            else
            {
                foreach (var s in p.Sides ?? new List<SideDef>())
                {
                    var items = body.Where(r => r.SideId == s.Id).ToList();
                    if (items.Count > 0) groups.Add((s.Name, items));
                }
                var none = body.Where(r => r.SideId == null || !(p.Sides ?? new()).Any(s => s.Id == r.SideId)).ToList();
                if (none.Count > 0) groups.Add((NoSide, none));
            }
            var outRows = new List<LedgerRowEx>(lead);
            foreach (var (title, items) in groups)
            {
                outRows.Add(new LedgerRowEx(new LedgerRow("group:" + title, title, "", new double?[cols.Count]), null, null, null, true));
                outRows.AddRange(items);
            }
            rows = outRows;
        }
        return new LedgerTabResult(cols, rows, count, null);
    }

    /// <summary>The row with only the columns <paramref name="keep"/> (old indexes, in order); values, errors and not-kept marks follow.</summary>
    private static LedgerRow Pick(LedgerRow r, IReadOnlyList<int> keep)
    {
        Dictionary<int, string>? errors = null;
        HashSet<int>? notKept = null;
        for (var k = 0; k < keep.Count; k++)
        {
            if (r.Errors != null && r.Errors.TryGetValue(keep[k], out var m)) (errors ??= new())[k] = m;
            if (r.NotKept?.Contains(keep[k]) == true) (notKept ??= new()).Add(k);
        }
        return new LedgerRow(r.Key, r.Name, r.Kind, keep.Select(j => j < r.Values.Count ? r.Values[j] : null).ToList(), errors, notKept);
    }

    /// <summary>Null when the expression is empty or parses; otherwise the parse error text.</summary>
    public static string? FilterError(string? expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return null;
        try { Parser.Parse(expr); return null; }
        catch (Exception e) { return string.IsNullOrWhiteSpace(e.Message) ? "Invalid filter" : e.Message; }
    }

    /// <summary>
    /// <see cref="FilterError(string?)"/>, then "Unknown property: &lt;name&gt;" for the first property the filter names (a bare name or a
    /// <c>has(...)</c> argument) that is neither a property name nor a property id in <paramref name="pack"/>. Those are the only names
    /// <see cref="PieceFilter"/> resolves; table names in <c>lookup</c> and text arguments such as <c>marker("Type")</c> are not properties
    /// and are not flagged.
    /// </summary>
    public static string? FilterError(string? expr, RulesPack pack)
    {
        if (FilterError(expr) is { } parse) return parse;
        if (string.IsNullOrWhiteSpace(expr)) return null;
        var unknown = UnknownProperty(Parser.Parse(expr), pack);
        return unknown == null ? null : "Unknown property: " + unknown;
    }

    private static string? UnknownProperty(Quartermaster.Rules.Expr.Expr e, RulesPack pack)
    {
        bool Known(string name) => pack.PropertyByName(name) != null || pack.Properties.Any(p => p.Id == name);
        switch (e)
        {
            case VarRef v: return Known(v.Name) ? null : v.Name;
            case Unary u: return UnknownProperty(u.Operand, pack);
            case Binary b: return UnknownProperty(b.Left, pack) ?? UnknownProperty(b.Right, pack);
            case Call { Function: "has" } c when c.Args.Count > 0 && c.Args[0] is VarRef or TextLit:
            {
                var name = c.Args[0] is VarRef hv ? hv.Name : ((TextLit)c.Args[0]).Value;
                return Known(name) ? null : name;
            }
            case Call { Function: "lookup" or "lookuprange" } c:
                return c.Args.Skip(1).Select(a => UnknownProperty(a, pack)).FirstOrDefault(x => x != null);
            case Call { Function: "holder" }:
                return null;
            case Call c when ExprFacts.IsAggregate(c.Function):
            {
                // The property name is read as has() reads it; the filter text is its own expression, checked the same way.
                var (property, filter) = ExprFacts.AggregateArgs(c);
                if (property != null && !Known(property)) return property;
                if (ExprFacts.AggregateRelation(c) is { } relation && ExprFacts.Relation(relation) is { } r)   // B21 #85
                {
                    if (!Known(r.Relation)) return r.Relation;
                    if (!Known(r.Key)) return r.Key;
                }
                try { return string.IsNullOrWhiteSpace(filter) ? null : UnknownProperty(Parser.Parse(filter), pack); }
                catch (ParseError) { return null; }
            }
            case Call c:
                return c.Args.Select(a => UnknownProperty(a, pack)).FirstOrDefault(x => x != null);
            default: return null;
        }
    }

    /// <summary>CSV of the tab's columns and rows; group headers are skipped.</summary>
    public static string ToCsv(LedgerTabResult r) =>
        LedgerTable.ToCsv(r.Columns, r.Rows.Where(x => !x.IsGroupHeader).Select(x => x.Row).ToList());
}
