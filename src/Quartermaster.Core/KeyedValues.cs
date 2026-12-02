using System.Globalization;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Rules.Tables;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>
/// Keyed values (B6): one value per key of a property keyed by a table's rows, by turn or by hex (<see cref="PropertyDef.KeyedBy"/>), kept in
/// <see cref="GameState.Keyed"/>. Reading, key normalisation, place values (hex-keyed values of the Global holder) and the turn-key cleanup.
/// </summary>
public static class KeyedValues
{
    /// <summary>The longest value key, in characters.</summary>
    public const int MaxKeyLength = 64;

    /// <summary>The highest turn number a turn key may have.</summary>
    public const int MaxTurn = 100000;

    /// <summary>Error text of a keyed() read a player view may not answer.</summary>
    public const string HiddenText = "keyed() reads data this player cannot see";

    /// <summary>The stored value of one key; null when none is stored.</summary>
    public static double? Get(GameState s, string ledgerKey, string propertyId, string valueKey) =>
        Values(s, ledgerKey, propertyId) is { } values && valueKey != null && values.TryGetValue(valueKey, out var v) ? v : null;

    /// <summary>The stored value of one key, else the property's Default (as an unset ledger value reads).</summary>
    public static double GetOrDefault(GameState s, string ledgerKey, PropertyDef p, string valueKey) => Get(s, ledgerKey, p.Id, valueKey) ?? p.Default;

    /// <summary>The stored keys of a property at a ledger key, in the order they were first written; empty when none.</summary>
    public static IReadOnlyList<string> Keys(GameState s, string ledgerKey, string propertyId) =>
        Values(s, ledgerKey, propertyId) is { } values ? values.Keys.ToList() : Array.Empty<string>();

    private static OrderedDictionary<string, double>? Values(GameState s, string ledgerKey, string propertyId) =>
        s.Keyed != null && ledgerKey != null && propertyId != null && s.Keyed.TryGetValue(ledgerKey, out var props) && props != null
        && props.TryGetValue(propertyId, out var values) ? values : null;

    /// <summary>
    /// The stored form of a key for a keyed property. Table: the row the key finds (<see cref="TableLookup.Locate"/>), as its normalised row
    /// key. Turn: a whole number from 1 to 100000, as invariant integer text. Hex: the trimmed text; with a module that has a gridded board it
    /// must be a hex of some board, stored as that board's spelling. At most 64 characters. Errors are <see cref="EvalError"/> with the
    /// message tail (<c>no row "{k}" in table "{t}"</c>, <c>the turn must be a whole number of at least 1</c>, <c>no hex named "{k}" on any
    /// board</c>, <c>the key is too long</c>); callers prefix it (<c>keyed(): </c>, <c>The key for {property}: </c>).
    /// </summary>
    public static string NormaliseKey(RulesPack pack, ModuleModel? model, PropertyDef p, Value key)
    {
        var (kind, tableId) = KeyedFacts.Parse(p.KeyedBy);
        if (kind == KeyKind.Pair) throw new EvalError($"{p.Name} has a key of two parts");
        return NormalisePart(pack, model, p, kind, tableId, key);
    }

    /// <summary>B21 #89: the character joining the two normalised parts of a stored key of two parts (U+001F, the unit separator).</summary>
    public const string PairSeparator = "\u001F";

    /// <summary>
    /// B21 #89: the stored key of a property whose key has two parts: each part normalised by its kind (as <see cref="NormaliseKey"/>), joined
    /// by <see cref="PairSeparator"/>. Errors are prefixed <c>first key: </c> / <c>second key: </c>; a one-part property:
    /// <c>{P} does not have a key of two parts</c>.
    /// </summary>
    public static string NormaliseKeys(RulesPack pack, ModuleModel? model, PropertyDef p, Value key1, Value key2)
    {
        var parts = KeyedFacts.Parts(p.KeyedBy);
        if (parts.Count != 2) throw new EvalError($"{p.Name} does not have a key of two parts");
        string a, b;
        try { a = NormalisePart(pack, model, p, parts[0].Kind, parts[0].TableId, key1); }
        catch (EvalError ex) { throw new EvalError("first key: " + ex.Message); }
        try { b = NormalisePart(pack, model, p, parts[1].Kind, parts[1].TableId, key2); }
        catch (EvalError ex) { throw new EvalError("second key: " + ex.Message); }
        return a + PairSeparator + b;
    }

    /// <summary>
    /// B21 #89: a stored (or typed) value key normalised for <paramref name="p"/>: a one-part property as <see cref="NormaliseKey"/>; a pair split at
    /// <see cref="PairSeparator"/>, else at the one comma that gives two valid parts (as the Ledger shows it, <c>3, Barge</c>; a key that two
    /// commas both split validly is refused), each part normalised.
    /// </summary>
    public static string NormaliseStored(RulesPack pack, ModuleModel? model, PropertyDef p, string valueKey)
    {
        if (!KeyedFacts.IsPair(p)) return NormaliseKey(pack, model, p, Value.Of(valueKey ?? ""));
        var text = valueKey ?? "";
        var sep = text.IndexOf(PairSeparator, StringComparison.Ordinal);
        if (sep >= 0) return NormaliseKeys(pack, model, p, Value.Of(text.Substring(0, sep)), Value.Of(text.Substring(sep + 1)));
        // B21 fix M2: a row key may hold a comma: every comma is tried; exactly one reading must work, else the key is refused
        string? found = null;
        EvalError? last = null;
        for (var at = text.IndexOf(','); at >= 0; at = text.IndexOf(',', at + 1))
        {
            string k;
            try { k = NormaliseKeys(pack, model, p, Value.Of(text.Substring(0, at)), Value.Of(text.Substring(at + 1))); }
            catch (EvalError ex) { last = ex; continue; }
            if (found != null && found != k) throw new EvalError($"the key \"{text.Trim()}\" can be split more than one way");
            found = k;
        }
        return found ?? throw last ?? new EvalError("the key needs two parts, as \"first, second\"");
    }

    /// <summary>B21 #89: a stored value key as people read it: the two parts of a pair joined by ", "; any other key as it is.</summary>
    public static string ShowKey(string valueKey) =>
        valueKey != null && valueKey.Contains(PairSeparator, StringComparison.Ordinal) ? valueKey.Replace(PairSeparator, ", ", StringComparison.Ordinal) : valueKey ?? "";

    private static string NormalisePart(RulesPack pack, ModuleModel? model, PropertyDef p, KeyKind kind, string? tableId, Value key)
    {
        var raw = (key.Kind == ValueKind.Text ? key.Text ?? "" : key.Display()).Trim();
        if (raw.Length > MaxKeyLength) throw new EvalError("the key is too long");
        if (raw.Contains(PairSeparator, StringComparison.Ordinal)) throw new EvalError("the key holds a control character");
        string result;
        switch (kind)
        {
            case KeyKind.Table:
            {
                var table = pack.ById<TableDef>(tableId!);
                var noRow = new EvalError($"no row \"{raw}\" in table \"{table?.Name ?? tableId}\"");
                if (table == null) throw noRow;
                int row;
                // A two-way table is keyed by its rows; Locate needs a column only to pick a cell.
                try { row = TableLookup.Locate(table.Kind == TableKind.TwoD ? table with { Kind = TableKind.OneD } : table, key, null).Row; }
                catch (EvalError) { throw noRow; }
                result = TableLookup.Normalise(table.RowKeys[row]);
                break;
            }
            case KeyKind.Turn:
            {
                double n;
                if (key.Kind == ValueKind.Number) n = key.Number;
                else if (key.Kind != ValueKind.Text || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) n = double.NaN;
                if (!double.IsFinite(n) || n != Math.Floor(n) || n < 1 || n > MaxTurn) throw new EvalError("the turn must be a whole number of at least 1");
                result = ((int)n).ToString(CultureInfo.InvariantCulture);
                break;
            }
            case KeyKind.Hex:
            {
                if (raw.Length == 0) throw new EvalError(EmptyHexText);   // B15 #86: hex() of a unit in no hex
                var noHex = new EvalError($"no hex named \"{raw}\" on any board");
                if (model != null && HasGrid(model))
                {
                    var hit = BoardCells.Find(model, raw, null) ?? throw noHex;
                    result = hit.Board.Grid!.LocationName(hit.Local).Trim();
                }
                else result = raw;
                break;
            }
            default:
                throw new EvalError($"{p.Name} is not keyed");
        }
        if (result.Length > MaxKeyLength) throw new EvalError("the key is too long");
        return result;
    }

    private static bool HasGrid(ModuleModel model) => model.Maps.Any(m => m.Boards.Any(b => b.Grid != null));

    /// <summary>The place properties (keyed by hex) with a value stored at <paramref name="hex"/> (trimmed; exact spelling first, then
    /// ignoring case), with those values, in pack order. Empty when none.</summary>
    public static IReadOnlyList<(PropertyDef Property, double Value)> PlacesAt(GameState s, RulesPack pack, string hex)
    {
        var list = new List<(PropertyDef, double)>();
        if (s.Keyed == null || pack == null || !s.Keyed.TryGetValue(LedgerKey.Holder(HolderDef.GlobalId), out var props) || props == null) return list;
        var name = (hex ?? "").Trim();
        if (name.Length == 0) return list;
        foreach (var p in pack.Properties)
        {
            if (!KeyedFacts.IsPlace(p) || !props.TryGetValue(p.Id, out var values) || values == null) continue;
            if (values.TryGetValue(name, out var v)) { list.Add((p, v)); continue; }
            foreach (var (k, kv) in values)
                if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) { list.Add((p, kv)); break; }
        }
        return list;
    }

    /// <summary>A hex's place text: <c>{Prop} {value}</c> per value (with its label, e.g. <c>Ford depth 3 (Flooded)</c>), joined with " · ".
    /// Empty when there are none.</summary>
    public static string PlaceText(RulesPack pack, IReadOnlyList<(PropertyDef Property, double Value)> places) =>
        string.Join(" · ", (places ?? Array.Empty<(PropertyDef, double)>()).Select(x => $"{x.Property.Name} {PropertyLabels.Text(pack, x.Property, x.Value)}"));

    /// <summary>
    /// The command dropping the keys below <paramref name="turn"/> of the turn-keyed properties (<see cref="DropPastTurns"/>): null when no such
    /// property has a stored key below it (so a pack without turn-keyed values executes nothing).
    /// </summary>
    public static DropPastTurns? DropCommand(GameState s, RulesPack pack, int turn)
    {
        if (s?.Keyed == null || pack == null) return null;
        List<string>? ids = null;
        List<int>? parts = null;
        bool anyPair = false;
        foreach (var p in pack.Properties)
        {
            if (p?.KeyedBy == null) continue;
            int part;
            if (KeyedFacts.Parse(p.KeyedBy).Kind == KeyKind.Turn) part = 0;
            else if (KeyedFacts.IsPair(p) && KeyedFacts.Parts(p.KeyedBy) is var pp && pp.Count == 2 && pp.Any(x => x.Kind == KeyKind.Turn))
                part = pp[0].Kind == KeyKind.Turn ? 1 : 2;   // B21 #89: the turn part of a key of two parts
            else continue;
            int? TurnPart(string k)
            {
                if (part == 0) return TurnOf(k);
                var bits = k.Split(PairSeparator);
                return bits.Length == 2 ? TurnOf(bits[part - 1]) : null;
            }
            foreach (var props in s.Keyed.Values)
                if (props != null && props.TryGetValue(p.Id, out var values) && values != null && values.Keys.Any(k => TurnPart(k) is { } t && t < turn))
                {
                    (ids ??= new()).Add(p.Id);
                    (parts ??= new()).Add(part);
                    anyPair |= part != 0;
                    break;
                }
        }
        return ids == null ? null : new DropPastTurns(ids, turn) { Parts = anyPair ? parts : null };
    }

    /// <summary>The turn number of a stored turn key; null for a key that is not one.</summary>
    internal static int? TurnOf(string key) =>
        int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : null;

    /// <summary>
    /// keyed(Property, key[, Holder]) in any evaluation context. Whose value: the named holder (which must keep the property); else a Pieces
    /// property the piece being evaluated (<paramref name="piece"/>; none: <c>keyed() needs a unit</c>); a Holders property the Global holder
    /// (which must keep it, as a Global binding); a Both property the piece when there is one, else the Global holder. The key is normalised
    /// (<see cref="NormaliseKey"/>, errors prefixed <c>keyed(): </c>); a key never written reads the Default. In a player view a value the view
    /// may lack (a Private place, a non-Public value of another side's piece, a holder of a side not held) is <see cref="HiddenText"/> with
    /// <see cref="EvalError.HiddenData"/>.
    /// </summary>
    internal static double Read(GameState s, RulesPack pack, ModuleModel? model, PieceInstance? piece, string property, Value key, string? holder,
        Lazy<Func<PieceInstance, string?>>? sides, Value? key2 = null)
    {
        var fn = key2 == null ? "keyed" : "keyed2";   // B21 #89: keyed2() reads a key of two parts
        PieceFilter.RefuseInStartingValue(fn);   // a seed never reads another side's or a later state's values
        var name = (property ?? "").Trim();
        if (name.Length == 0) throw new EvalError($"{fn}() needs a property name");
        var def = pack.PropertyByName(name) ?? throw new EvalError($"Unknown property '{name}'");
        if (!KeyedFacts.IsKeyed(def)) throw new EvalError($"{def.Name} is not keyed");
        if (key2 == null && KeyedFacts.IsPair(def)) throw new EvalError($"keyed(): {def.Name} has a key of two parts; read it with keyed2()");
        if (key2 != null && !KeyedFacts.IsPair(def)) throw new EvalError($"keyed2(): {def.Name} does not have a key of two parts");
        string? holderId = null;
        if (holder != null)
        {
            var h = pack.HolderByRef(holder) ?? throw new EvalError($"No holder named '{holder}'");
            if (def.Scope == PropertyScope.Pieces) throw new EvalError($"{def.Name} is not a holder property");
            holderId = h.Id;
        }
        else if (def.Scope == PropertyScope.Pieces || (def.Scope == PropertyScope.Both && piece != null))
        {
            if (piece == null) throw new EvalError($"{fn}() needs a unit");
        }
        else holderId = HolderDef.GlobalId;
        if (holderId != null) FormulaRunner.EnsureKept(pack, holderId, def);
        var ledgerKey = holderId != null ? LedgerKey.Holder(holderId) : LedgerKey.Piece(piece!.Id);

        string valueKey;
        try { valueKey = key2 is { } k2 ? NormaliseKeys(pack, model, def, key, k2) : NormaliseKey(pack, model, def, key); }
        catch (EvalError ex) { throw new EvalError($"{fn}(): " + ex.Message); }
        if (s.IsPlayerView && HiddenInView(s, pack, def, holderId, holderId == null ? piece : null, sides))
            throw new EvalError(HiddenText) { HiddenData = true };
        return GetOrDefault(s, ledgerKey, def, valueKey);
    }

    /// <summary>
    /// True when <paramref name="view"/> is a player view that may lack the values of <paramref name="p"/> at <paramref name="ledgerKey"/> (a
    /// Private place, a non-Public value of another side's piece or holder: <see cref="HiddenValues"/>), as keyed() decides. A Ledger model shows such a
    /// value as hidden instead of the Default <see cref="KeyedTable.For"/> lists for it. False for a full state.
    /// </summary>
    public static bool HiddenIn(GameState view, RulesPack pack, string ledgerKey, PropertyDef p)
    {
        if (view == null || !view.IsPlayerView) return false;
        return HiddenAt(view, pack, ledgerKey, p, HiddenValues.HeldBy(view));
    }

    /// <summary>
    /// The host's side of <see cref="HiddenIn"/>: true when the player view of a player holding <paramref name="held"/> may lack the values of
    /// <paramref name="p"/> at <paramref name="ledgerKey"/> of the full state <paramref name="full"/> (the same rule as <see cref="PlayerView"/>:
    /// a player holding every side, solo (null), and anyone once the game is over see everything: <see cref="HiddenValues.SeesEverything"/>).
    /// Used to refuse a guest's edit of a value it cannot see.
    /// </summary>
    public static bool HiddenFor(GameState full, RulesPack pack, IReadOnlySet<string>? held, string ledgerKey, PropertyDef p)
    {
        if (full == null || pack == null || HiddenValues.SeesEverything(full, pack, held)) return false;
        return HiddenAt(full, pack, ledgerKey, p, held!.Contains);
    }

    /// <summary>
    /// <see cref="HiddenFor"/> as it was before the game ended: the "no blind write" rule for a manual edit. Game over lifts every hiding
    /// rule but adds no right to act (B7 #73), so a value a player could not edit before game over (a Private place unless it holds every
    /// side) stays unedited after it. Same rule as <see cref="HiddenFor"/> (<see cref="HiddenValues"/>), with the game-over test left out.
    /// </summary>
    public static bool HiddenForEdit(GameState full, RulesPack pack, IReadOnlySet<string>? held, string ledgerKey, PropertyDef p)
    {
        if (full == null || pack == null || HiddenValues.SeesEverything(null, pack, held)) return false;
        return HiddenAt(full, pack, ledgerKey, p, held!.Contains);
    }

    private static bool HiddenAt(GameState s, RulesPack pack, string ledgerKey, PropertyDef p, Func<string, bool> holds)
    {
        if (pack == null || p == null || !LedgerKey.TryParse(ledgerKey, out var isPiece, out var id)) return true;
        if (!isPiece) return HiddenInView(s, pack, p, id, null, null, holds);   // an unknown holder fails closed (HiddenValues)
        return !s.Pieces.TryGetValue(id, out var piece) || piece == null || HiddenInView(s, pack, p, null, piece, null, holds);
    }

    /// <summary>True when a player view may lack this keyed value (see <see cref="Read"/>), as <see cref="HiddenValues"/> decides (the
    /// placeholder of a masked piece lacks every value); <paramref name="holds"/>: whether the viewer holds a side (default: the view's
    /// <see cref="GameState.ViewSides"/>).</summary>
    private static bool HiddenInView(GameState s, RulesPack pack, PropertyDef def, string? holderId, PieceInstance? piece,
        Lazy<Func<PieceInstance, string?>>? sides, Func<string, bool>? holds = null)
    {
        holds ??= HiddenValues.HeldBy(s);
        if (piece != null)
            return PlayerView.IsPlaceholder(piece) || HiddenValues.PieceValueHidden(pack, def, piece, sides ?? PieceFilter.SideMap(s, pack), holds);
        return holderId != null && HiddenValues.HolderValueHidden(s, pack, holderId, def, holds);
    }

    /// <summary>hex(): the grid location name of the piece being evaluated, as text. B15 #86: "" for a piece on a map of the module that is in
    /// no named hex (outside every zone, off the grid), so <c>hex() != ""</c> can guard a filter; a piece on a map the module lacks errors.</summary>
    internal static Value Hex(PieceInstance? piece, ModuleModel? model)
    {
        PieceFilter.RefuseInStartingValue("hex");   // there is no grid while seeding
        if (piece == null) throw new EvalError("hex() needs a unit");
        if (model == null) throw new EvalError("hex() is not available here");
        if (PieceInfo.Location(piece, model) is { } name) return Value.Of(name);
        if (model.Maps.Any(m => m.Id == piece.MapId || m.Name == piece.MapId)) return Value.Of("");
        throw new EvalError($"{(PieceInfo.Name(piece)?.Trim() is { Length: > 0 } n ? n : "piece")} is not on a map");
    }

    /// <summary>B15 #86: the error of a hex name that is empty (hex() of a unit in no hex), with the caller's prefix.</summary>
    internal const string EmptyHexText = "the hex name is empty (hex() is \"\" for a unit in no hex)";

    /// <summary>
    /// distance(a, b): cells between two hex names. Each name is found on the board of <paramref name="piece"/> first, then on every board in
    /// module order (<see cref="BoardCells.Find"/>); the second is looked for on the first's board first, and the first again on the second's
    /// board when they differ, so two names a board shares are measured there.
    /// </summary>
    internal static double Distance(ModuleModel? model, PieceInstance? piece, string a, string b)
    {
        PieceFilter.RefuseInStartingValue("distance");
        if (model == null) throw new EvalError("distance() is not available here");
        var an = (a ?? "").Trim();
        var bn = (b ?? "").Trim();
        if (an.Length == 0 || bn.Length == 0) throw new EvalError("distance(): a hex name is empty (hex() is \"\" for a unit in no hex)");   // B15 #86
        var prefer = piece == null ? null : PieceInfo.BoardOf(piece, model);
        var ha = BoardCells.Find(model, an, prefer) ?? throw new EvalError($"distance(): no hex named \"{an}\" on any board");
        var hb = BoardCells.Find(model, bn, ha.Board) ?? throw new EvalError($"distance(): no hex named \"{bn}\" on any board");
        if (!ReferenceEquals(ha.Board, hb.Board))
        {
            if (BoardCells.Find(model, an, hb.Board) is { } again && ReferenceEquals(again.Board, hb.Board)) ha = again;
            else throw new EvalError($"distance(): \"{an}\" and \"{bn}\" are not on the same board");
        }
        return BoardCells.Cells(ha.Board.Grid, ha.Local, hb.Local, out var misaligned)
            ?? throw new EvalError(misaligned ? $"distance(): the grids of \"{an}\" and \"{bn}\" do not line up" : "distance() needs a hex or square grid");
    }

    /// <summary>The error of a read of a keyed property by its bare name (a binding, a filter, holder()).</summary>
    internal static EvalError BareRead(PropertyDef def) => new($"\"{def.Name}\" is keyed; read it with keyed()");
}
