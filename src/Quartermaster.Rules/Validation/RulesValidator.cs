using Quartermaster.Rules.Expr;
using Quartermaster.Rules.Tables;
using Quartermaster.Vassal;
using AstExpr = Quartermaster.Rules.Expr.Expr;

namespace Quartermaster.Rules;

public enum RulesIssueSeverity { Error, Warning }

public sealed record RulesIssue(RulesIssueSeverity Severity, string EntityId, string EntityName, string Message);

/// <summary>Checks a rules pack for problems. Never throws on bad user data.</summary>
public static class RulesValidator
{
    public static IReadOnlyList<RulesIssue> Validate(RulesPack pack, IReadOnlyCollection<string>? knownMapIds = null) =>
        Validate(pack, knownMapIds, null);

    /// <summary>As the two-argument form; <paramref name="knownSlots"/> are the module's palette entries a Place output may name (null = not known, so none is checked).</summary>
    public static IReadOnlyList<RulesIssue> Validate(RulesPack pack, IReadOnlyCollection<string>? knownMapIds, IReadOnlyCollection<string>? knownSlots) =>
        Validate(pack, knownMapIds, knownSlots, null);

    // The module the current Validate call runs against (null = none): read by the private helpers so their signatures stay unchanged. Set and restored by the four-argument Validate.
    [ThreadStatic] private static ModuleModel? _module;

    /// <summary>
    /// As the three-argument form; with a <paramref name="module"/> a Remove output's To map is resolved as the runtime does (<see cref="MapRefs.Find"/>: id, then name, trimmed)
    /// and a constant hex name (a keyed property's key, a distance() argument) must be a hex of some board.
    /// </summary>
    public static IReadOnlyList<RulesIssue> Validate(RulesPack pack, IReadOnlyCollection<string>? knownMapIds, IReadOnlyCollection<string>? knownSlots, ModuleModel? module)
    {
        var issues = new List<RulesIssue>();
        var outerModule = _module;   // a nested call restores its caller's module
        _module = module;
        try
        {
            Duplicates(pack.Properties.Select(p => (p.Id, p.Name)), "Property", issues);
            Duplicates(pack.Holders.Select(p => (p.Id, p.Name)), "Holder", issues);
            Duplicates(pack.Tables.Select(p => (p.Id, p.Name)), "Table", issues);
            Duplicates(pack.Formulas.Select(p => (p.Id, p.Name)), "Formula", issues);

            foreach (var p in pack.Properties)
                if (!string.IsNullOrWhiteSpace(p.AppliesTo))
                {
                    if (ParseProblem(p.AppliesTo!) is { } pe)
                        Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": applies-to {pe}");
                    else
                        foreach (var u in FilterRefProblems(p.AppliesTo!, pack))
                            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": applies-to {u}");
                    // Seeding evaluates applies-to without the module's grid, so there is no hex to read.
                    foreach (var fn in PieceBoundAggregatesIn(p.AppliesTo))
                        Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": {fn}() is not available in a property's applies-to");
                }
            foreach (var p in pack.Properties) CheckComputed(pack, p, issues);
            foreach (var p in pack.Properties) CheckStartingValue(pack, p, issues);
            foreach (var p in pack.Properties) CheckDefaultWhen(pack, p, issues);
            CheckResets(pack, issues);
            CheckComputedCycles(pack, issues);
            CheckOverrides(pack, issues);
            CheckLabels(pack, issues);
            CheckKeyed(pack, issues);
            CheckHolders(pack, issues);
            CheckRuleRefs(pack, issues);
            CheckChecklists(pack, issues);
            foreach (var t in pack.Tables) CheckTable(pack, t, issues);
            foreach (var f in pack.Formulas) Guarded(issues, f.Id, f.Name, () => CheckFormula(pack, f, issues, knownMapIds, knownSlots));
            foreach (var s in pack.Sides) Guarded(issues, s.Id, s.Name, () => CheckSide(s, pack, issues));
            CheckAlliances(pack, issues);
            foreach (var ph in pack.Phases) Guarded(issues, ph.Id, ph.Name, () => CheckPhase(pack, ph, issues));
            CheckBlocks(pack, issues);
            CheckGameEnd(pack, issues);
            CheckSchedule(pack, issues, knownMapIds);
            CheckAlerts(pack, issues);
            CheckOwners(pack, knownMapIds, issues);
            CheckOwnerExprs(pack, issues);
            CheckRuleRefPaths(pack, issues);
        }
        catch (Exception ex)
        {
            Add(issues, RulesIssueSeverity.Error, pack.Id, pack.Name, $"Validation failed unexpectedly: {ex.Message}");
        }
        finally { _module = outerModule; }
        return issues;
    }

    // ---- B6: keyed properties, keyed(), distance(), hex() ----

    private static void CheckKeyed(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties)
        {
            if (p.PlaceSideId != null) CheckPlaceOwner(pack, p, issues);
            if (string.IsNullOrWhiteSpace(p.KeyedBy)) continue;
            void Err(string m) => Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, m);
            var (kind, tableId) = KeyedFacts.Parse(p.KeyedBy);
            if (kind == KeyKind.None) { Err(KeyedByProblem(p)); continue; }
            foreach (var (partKind, partTable) in KeyedFacts.Parts(p.KeyedBy))
            {
                if (partKind != KeyKind.Table) continue;
                if (pack.ById<TableDef>(partTable!) is not { } t) Err($"Property \"{p.Name}\" is keyed by table \"{partTable}\", which does not exist");
                else if (t.RowKeys.Any(k => TableLookup.ParseKey(TableLookup.Normalise(k)).Kind is TableKeyKind.Range or TableKeyKind.AtLeast or TableKeyKind.AtMost))
                    Err($"Property \"{p.Name}\" is keyed by table \"{t.Name}\", whose row keys are ranges");
            }
            if (PropertyFacts.IsComputed(p)) Err($"Property \"{p.Name}\" is keyed and computed; remove one");
            if (!string.IsNullOrWhiteSpace(p.DefaultExpr) || !string.IsNullOrWhiteSpace(p.SheetField))
                Err($"Property \"{p.Name}\" is keyed, so it cannot have a starting value or a sheet field");
            if (!string.IsNullOrWhiteSpace(p.OverridesTable)) Err($"Property \"{p.Name}\" is keyed, so it cannot override a table");
            if (kind == KeyKind.Hex)
            {
                if (p.Scope != PropertyScope.Holders) Err($"Property \"{p.Name}\" is keyed by hex, so it must be a holder property");
                else if (p.Holders is null || p.Holders.Count == 0 || p.Holders.Any(h => h != HolderDef.GlobalId))
                    Err($"Property \"{p.Name}\" is keyed by hex, so only the Global holder keeps it");
            }
            if (p.Outliner != OutlinerAggregate.None)
                Add(issues, RulesIssueSeverity.Warning, p.Id, p.Name, $"Property \"{p.Name}\" is keyed, so the outliner does not total it");
        }
    }

    /// <summary>The message for a keyed-by text that is none of the forms; B21 #89: a text of two parts says what is wrong with the pair.</summary>
    private static string KeyedByProblem(PropertyDef p)
    {
        var bits = p.KeyedBy!.Split(',');
        if (bits.Length == 1) return $"Property \"{p.Name}\" is keyed by \"{p.KeyedBy}\"; use table:<id>, turn or hex";
        var kinds = bits.Select(b => KeyedFacts.Parse(b).Kind).ToList();
        if (bits.Length == 2 && kinds.All(k => k != KeyKind.None))
        {
            if (kinds.All(k => k == KeyKind.Turn)) return $"Property \"{p.Name}\" is keyed by turn twice";
            if (kinds.Contains(KeyKind.Hex)) return $"Property \"{p.Name}\" is keyed by hex and another key; a place has a key of one part";
        }
        return $"Property \"{p.Name}\" is keyed by \"{p.KeyedBy}\"; use table:<id>, turn or hex, or two of table:<id> and turn joined by a comma";
    }

    /// <summary>B19 #91: a place's owning side exists, is set only on a place, and hides nothing on a Public place (a warning).</summary>
    private static void CheckPlaceOwner(RulesPack pack, PropertyDef p, List<RulesIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(p.PlaceSideId)) return;
        var side = p.PlaceSideId.Trim();
        if (!KeyedFacts.IsPlace(p))
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" has an owning side but is not a place (keyed by hex)");
        if (!pack.Sides.Any(s => s != null && s.Id == side))
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" is owned by side \"{side}\", which does not exist");
        if (p.Visibility == Visibility.Public)
            Add(issues, RulesIssueSeverity.Warning, p.Id, p.Name, $"Property \"{p.Name}\" is Public, so every player sees it; its owning side hides nothing");
    }

    /// <summary>A variable bound to a keyed property reads no single value: it must be read with keyed().</summary>
    private static void CheckKeyedBinding(RulesPack pack, VariableBinding b, string v, Action<string> err)
    {
        if (b.Kind is BindingKind.Unit or BindingKind.Global or BindingKind.Holder or BindingKind.Piece or BindingKind.Draw
            && !string.IsNullOrWhiteSpace(b.Property) && pack.ById<PropertyDef>(b.Property!) is { } kp && KeyedFacts.IsKeyed(kp))
            err($"{v} reads keyed property \"{kp.Name}\"; use keyed() in the formula");
    }

    /// <summary>An output's key: required for a keyed property and only for one, only on a Write, never in a property list; a place property is written to Global; a constant key must suit the property.</summary>
    private static void CheckKeyedOutput(RulesPack pack, FormulaOutput o, int outputNo, Action<string> err)
    {
        bool hasKey = !string.IsNullOrWhiteSpace(o.Key);
        bool hasKey2 = !string.IsNullOrWhiteSpace(o.Key2);   // B21 #89: the second part of a key of two parts
        if (o.Action != OutputAction.Write)
        {
            if (hasKey) err($"output {outputNo} has a key but does not write a value");
            if (hasKey2) err($"output {outputNo} has a second key but does not write a value");
            return;
        }
        if (o.PropertyChoice is { Count: > 0 } ids)
        {
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
                if (pack.ById<PropertyDef>(id ?? "") is { } listed && KeyedFacts.IsKeyed(listed))
                    err($"output {outputNo} lists keyed property \"{listed.Name}\"; a property list cannot hold keyed properties");
            return;
        }
        if (pack.ById<PropertyDef>(o.Property ?? "") is not { } p) return;
        if (!KeyedFacts.IsKeyed(p))
        {
            if (hasKey) err($"output {outputNo} has a key but writes property \"{p.Name}\", which is not keyed");
            else if (hasKey2) err($"output {outputNo} has a second key but writes property \"{p.Name}\", which is not keyed");
            return;
        }
        if (!hasKey) err($"output {outputNo} writes keyed property \"{p.Name}\" but has no key");
        else if (ParseProblem(o.Key!) is null)
            foreach (var tail in ConstantKeyProblems(pack, p, Parser.Parse(o.Key!))) err($"output {outputNo} {tail}");
        if (KeyedFacts.IsPair(p))
        {
            if (!hasKey2) err($"output {outputNo} writes property \"{p.Name}\", whose key has two parts, but has no second key");
            else if (ParseProblem(o.Key2!) is null)
                foreach (var tail in ConstantKeyProblems(pack, p, Parser.Parse(o.Key2!), 1)) err($"output {outputNo} {tail}");
        }
        else if (hasKey2) err($"output {outputNo} has a second key but writes property \"{p.Name}\", whose key has one part");
        if (KeyedFacts.IsPlace(p) && o.Target == OutputTarget.Holder && o.HolderId != HolderDef.GlobalId)
            err($"output {outputNo} writes place property \"{p.Name}\" to a holder other than Global");
    }

    /// <summary>The value of an expression that reads nothing (a literal, or a calculation on literals); null when it cannot be worked out without a game.</summary>
    private static Value? Fold(AstExpr e)
    {
        try { return Evaluator.Evaluate(e, new ConstantContext()); }
        catch (EvalError) { return null; }
    }

    /// <summary>True when the module has a board with a grid: only then is a hex name checked against it.</summary>
    private static bool HasGrid(ModuleModel m) => m.Maps.Any(map => map.Boards.Any(b => b.Grid != null));

    /// <summary>Problems (message tails, without a prefix) of a key expression that has a constant value, for the keyed property <paramref name="p"/>.</summary>
    private static List<string> ConstantKeyProblems(RulesPack pack, PropertyDef p, AstExpr key, int part = 0)
    {
        var found = new List<string>();
        if (Fold(key) is not { } v) return found;
        var parts = KeyedFacts.Parts(p.KeyedBy);
        if (part >= parts.Count) return found;
        var (kind, tableId) = parts[part];
        var which = part == 0 ? "key" : "second key";   // B21 #89: the part of a key of two parts
        switch (kind)
        {
            case KeyKind.Table:
                if (pack.ById<TableDef>(tableId!) is { } t && !t.RowKeys.Any(k => TableLookup.Matches(TableLookup.ParseKey(k), v)))
                    found.Add($"{which} \"{v.Display()}\" is not a row of table \"{t.Name}\"");
                break;
            case KeyKind.Turn:
                if (v.Kind != ValueKind.Number || v.Number != Math.Floor(v.Number) || v.Number < 1 || v.Number > 100000)
                    found.Add($"{which} must be a whole turn number of at least 1");
                break;
            case KeyKind.Hex:
                if (v.Kind == ValueKind.Text && _module is { } m && HasGrid(m) && BoardCells.Find(m, v.Text, null) is null)
                    found.Add($"key \"{v.Text}\" is not a hex of any board");
                break;
        }
        return found;
    }

    /// <summary>Problems in a keyed() call, as message tails (see <see cref="FilterRefProblems"/>): the property, the optional holder, a constant key.</summary>
    private static List<string> KeyedProblems(Call c, RulesPack pack)
    {
        var found = new List<string>();
        if (c.Args.Count < 2 || c.Args[0] is not VarRef pn) { found.Add("keyed() needs a property name"); return found; }
        var prop = pack.PropertyByName(pn.Name);
        if (prop is null) { found.Add(UnknownPropertyTail(pn.Name)); return found; }
        if (!KeyedFacts.IsKeyed(prop)) found.Add($"keyed() reads \"{prop.Name}\", which is not keyed");
        else if (KeyedFacts.IsPair(prop)) found.Add($"keyed() reads \"{prop.Name}\", whose key has two parts; use keyed2()");
        if (c.Args.Count > 2)
        {
            if (ExprFacts.KeyedHolder(c.Args[2]) is { } hn) found.AddRange(HolderCallProblems(hn, prop.Name, pack, keyed: true));
            else found.Add("keyed() needs a holder name");
        }
        if (KeyedFacts.IsKeyed(prop) && !KeyedFacts.IsPair(prop))
            foreach (var tail in ConstantKeyProblems(pack, prop, c.Args[1])) found.Add("keyed() " + tail);
        return found;
    }

    /// <summary>B21 #89: problems in a keyed2() call, as message tails: the property (keyed by two parts), the optional holder, constant keys.</summary>
    private static List<string> Keyed2Problems(Call c, RulesPack pack)
    {
        var found = new List<string>();
        if (c.Args.Count < 3 || c.Args[0] is not VarRef pn) { found.Add("keyed2() needs a property name"); return found; }
        var prop = pack.PropertyByName(pn.Name);
        if (prop is null) { found.Add(UnknownPropertyTail(pn.Name)); return found; }
        if (!KeyedFacts.IsKeyed(prop)) found.Add($"keyed2() reads \"{prop.Name}\", which is not keyed");
        else if (!KeyedFacts.IsPair(prop)) found.Add($"keyed2() reads \"{prop.Name}\", whose key does not have two parts");
        if (c.Args.Count > 3)
        {
            if (ExprFacts.KeyedHolder(c.Args[3]) is { } hn) found.AddRange(HolderCallProblems(hn, prop.Name, pack, keyed: true));
            else found.Add("keyed2() needs a holder name");
        }
        if (KeyedFacts.IsPair(prop))
        {
            foreach (var tail in ConstantKeyProblems(pack, prop, c.Args[1])) found.Add("keyed2() " + tail);
            foreach (var tail in ConstantKeyProblems(pack, prop, c.Args[2], 1)) found.Add("keyed2() " + tail);
        }
        return found;
    }

    /// <summary>Problems in a distance() call, as message tails: an argument that is not text, a constant hex name no board has (with a module).</summary>
    private static List<string> DistanceProblems(Call c)
    {
        var found = new List<string>();
        foreach (var arg in c.Args)
        {
            if (Fold(arg) is not { } v) continue;
            if (v.Kind != ValueKind.Text) found.Add("distance() needs hex names as text");
            else if (_module is { } m && HasGrid(m) && BoardCells.Find(m, v.Text, null) is null)
                found.Add($"distance() names hex \"{v.Text}\", which is not on any board");
        }
        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>B16 #90: problems in a concat() call, as message tails: an argument with a constant value that is true/false or a number that
    /// is not whole (the run would fail on it).</summary>
    private static List<string> ConcatProblems(Call c)
    {
        var found = new List<string>();
        foreach (var arg in c.Args)
        {
            if (Fold(arg) is not { } v) continue;
            try { Evaluator.ConcatPart(v); }
            catch (EvalError ex) { found.Add(ex.Message); }
        }
        return found.Distinct(StringComparer.Ordinal).ToList();
    }

    private static void CheckComputed(RulesPack pack, PropertyDef p, List<RulesIssue> issues)
    {
        if (!PropertyFacts.IsComputed(p)) return;
        if (ParseProblem(p.Expr!) is { } pe)
        {
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": the expression does not parse: {pe}");
            return;
        }
        foreach (var u in FilterRefProblems(p.Expr!, pack))   // unknown property, table and holder names, as an applies-to is checked
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": {u}");
        if (PieceBoundAggregatesIn(p.Expr).Contains("runs"))
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\": runs() is not available in a computed property");
        if (p.Default != 0 || !string.IsNullOrWhiteSpace(p.SheetField))
            Add(issues, RulesIssueSeverity.Warning, p.Id, p.Name, $"Property \"{p.Name}\" is computed; its Default and Sheet field are ignored");
        if (p.Visibility == Visibility.Public && PropertyFacts.ReadsHidden(pack, p))
            Add(issues, RulesIssueSeverity.Warning, p.Id, p.Name,
                $"Property \"{p.Name}\" is Public but is computed from hidden data; players who do not hold every side see it as Private");
    }

    private static readonly string[] StartingValueForbidden = { "dice", "holder", "runs", "sum", "countof", "maxof", "minof", "hexsum", "hexcount", "hexmax", "hexmin", "attachedsum", "attachedcount", "attachedmax", "attachedmin", "hex", "distance" };

    private static void CheckStartingValue(RulesPack pack, PropertyDef p, List<RulesIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(p.DefaultExpr)) return;
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, m);
        if (PropertyFacts.IsComputed(p)) Err($"Property \"{p.Name}\" has a starting value expression and is computed; remove one");
        if (p.Scope == PropertyScope.Holders) Err($"Property \"{p.Name}\" has a starting value expression but is not a piece property");
        if (ParseProblem(p.DefaultExpr!) is { } pe)
        {
            Err($"Property \"{p.Name}\": the starting value expression does not parse: {pe}");
            return;
        }
        foreach (var u in FilterRefProblems(p.DefaultExpr!, pack)) Err($"Property \"{p.Name}\": starting value {u}");
        var found = new List<string>();
        Scan(Parser.Parse(p.DefaultExpr!));
        foreach (var fn in found.Distinct(StringComparer.Ordinal)) Err($"Property \"{p.Name}\": {fn}() is not available in a starting value");

        void Scan(AstExpr e)
        {
            switch (e)
            {
                case Unary u: Scan(u.Operand); break;
                case Binary b: Scan(b.Left); Scan(b.Right); break;
                case Call c:
                    if (StartingValueForbidden.Contains(c.Function)) found.Add(c.Function);
                    foreach (var a in c.Args) Scan(a);
                    break;
            }
        }
    }

    /// <summary>B17 #97: a "default when" condition (<see cref="PropertyDef.DefaultWhen"/>) is read as a starting value is, on a stored, unkeyed
    /// piece property; on a Public property over hidden values, the moment its value appears tells other players when the condition held.</summary>
    private static void CheckDefaultWhen(RulesPack pack, PropertyDef p, List<RulesIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(p.DefaultWhen)) return;
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, m);
        if (PropertyFacts.IsComputed(p)) Err($"Property \"{p.Name}\" has a \"default when\" condition but is computed");
        if (p.Scope == PropertyScope.Holders) Err($"Property \"{p.Name}\" has a \"default when\" condition but is not a piece property");
        if (p.KeyedBy != null && KeyedFacts.IsKeyed(p)) Err($"Property \"{p.Name}\" has a \"default when\" condition but is keyed");
        if (ParseProblem(p.DefaultWhen!) is { } pe)
        {
            Err($"Property \"{p.Name}\": the \"default when\" condition does not parse: {pe}");
            return;
        }
        foreach (var u in FilterRefProblems(p.DefaultWhen!, pack)) Err($"Property \"{p.Name}\": \"default when\" {u}");
        foreach (var fn in StartingValueCalls(Parser.Parse(p.DefaultWhen!))) Err($"Property \"{p.Name}\": {fn}() is not available in a \"default when\" condition");
        // review I1: a computed property the condition reads is worked out at seeding too (directly or through another computed property)
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Follow(Parser.Parse(p.DefaultWhen!));
        void Follow(AstExpr e)
        {
            foreach (var v in Parser.Variables(e))
            {
                if (pack.PropertyByName(v) is not { } q || !PropertyFacts.IsComputed(q) || !seen.Add(q.Id)) continue;
                AstExpr qe;
                try { qe = Parser.Parse(q.Expr!); }
                catch (ParseError) { continue; }   // reported on that property
                foreach (var fn in StartingValueCalls(qe))
                    Err($"Property \"{p.Name}\": \"default when\" reads computed property \"{q.Name}\", which uses {fn}(); that is not available in a \"default when\" condition");
                Follow(qe);
            }
        }
        if (p.Visibility == Visibility.Public && PropertyFacts.ReadsHidden(pack, p with { Id = p.Id + "#default-when", Expr = p.DefaultWhen }))
            Add(issues, RulesIssueSeverity.Warning, p.Id, p.Name,
                $"Property \"{p.Name}\" is Public but its \"default when\" reads values another side may not see; other players learn when it holds");
    }

    private static void CheckResets(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties)
        {
            if (p.ResetAt is not { Count: > 0 }) continue;
            foreach (var id in p.ResetAt)
                if (pack.ById<PhaseDef>(id) is null)
                    Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" resets at phase \"{id}\", which does not exist");
            if (PropertyFacts.IsComputed(p))
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" is computed, so it has nothing to reset");
        }
        foreach (var p in pack.Properties) CheckResetTo(pack, p, issues);
    }

    /// <summary>B15 #98: a reset value (<see cref="PropertyDef.ResetTo"/>) is worked out as a starting value is, on every piece the property applies to.</summary>
    private static void CheckResetTo(RulesPack pack, PropertyDef p, List<RulesIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(p.ResetTo)) return;
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, m);
        if (p.ResetAt is not { Count: > 0 }) Err($"Property \"{p.Name}\" has a reset value but no phase resets it");
        if (PropertyFacts.IsComputed(p)) Err($"Property \"{p.Name}\" is computed, so it cannot have a reset value");
        if (p.KeyedBy != null && KeyedFacts.IsKeyed(p)) Err($"Property \"{p.Name}\" is keyed, so it cannot have a reset value");
        else if (p.Scope == PropertyScope.Holders) Err($"Property \"{p.Name}\" has a reset value but is not a piece property");
        if (ParseProblem(p.ResetTo!) is { } pe)
        {
            Err($"Property \"{p.Name}\": the reset value does not parse: {pe}");
            return;
        }
        foreach (var u in FilterRefProblems(p.ResetTo!, pack)) Err($"Property \"{p.Name}\": reset value {u}");
        foreach (var fn in StartingValueCalls(Parser.Parse(p.ResetTo!))) Err($"Property \"{p.Name}\": {fn}() is not available in a reset value");
    }

    /// <summary>The functions of <see cref="StartingValueForbidden"/> the expression calls, each once, in text order.</summary>
    private static List<string> StartingValueCalls(AstExpr e)
    {
        var found = new List<string>();
        Scan(e);
        return found.Distinct(StringComparer.Ordinal).ToList();

        void Scan(AstExpr x)
        {
            switch (x)
            {
                case Unary u: Scan(u.Operand); break;
                case Binary b: Scan(b.Left); Scan(b.Right); break;
                case Call c:
                    if (StartingValueForbidden.Contains(c.Function)) found.Add(c.Function);
                    foreach (var a in c.Args) Scan(a);
                    break;
            }
        }
    }

    private static void CheckOverrides(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties)
        {
            if (string.IsNullOrWhiteSpace(p.OverridesTable)) continue;
            if (p.Scope == PropertyScope.Holders)
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" overrides a table but is not a piece property");
            if (pack.ById<TableDef>(p.OverridesTable!) is not { } t)
            {
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" overrides a table that no longer exists");
                continue;
            }
            if (t.Kind == TableKind.TwoD)
            {
                var c = TableLookup.Normalise(p.OverridesColumn);
                if (!t.ColumnKeys.Any(k => TableLookup.Normalise(k) == c))
                    Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" overrides column \"{p.OverridesColumn}\", which table \"{t.Name}\" does not have");
            }
        }
        var seen = new HashSet<(string, string)>();
        foreach (var p in pack.Properties)
        {
            if (string.IsNullOrWhiteSpace(p.OverridesTable) || pack.ById<TableDef>(p.OverridesTable!) is not { } t) continue;
            var oneD = t.Kind != TableKind.TwoD;
            var col = oneD ? "" : TableLookup.Normalise(p.OverridesColumn);
            if (!seen.Add((t.Id, col))) continue;
            var all = CellOverrideFacts.For(pack, t.Id, col);
            if (all.Count < 2) continue;
            var (a, b) = (all[0], all[1]);
            Add(issues, RulesIssueSeverity.Warning, b.Id, b.Name, oneD
                ? $"Properties \"{a.Name}\" and \"{b.Name}\" both override {t.Name}; \"{a.Name}\" wins"
                : $"Properties \"{a.Name}\" and \"{b.Name}\" both override {t.Name}, column {col}; \"{a.Name}\" wins");
        }
    }

    private static void DanglingRef(RulesPack pack, string? refId, string who, string id, string name, List<RulesIssue> issues)
    {
        if (!string.IsNullOrEmpty(refId) && pack.ById<RuleRef>(refId!) is null)
            Add(issues, RulesIssueSeverity.Warning, id, name, $"{who}: rule reference \"{refId}\" does not exist");
    }

    /// <summary>Rule references of properties, holders and alerts that point at nothing (a warning: the item still works).</summary>
    private static void CheckRuleRefs(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties) DanglingRef(pack, p.RuleRefId, $"Property \"{p.Name}\"", p.Id, p.Name, issues);
        foreach (var h in pack.Holders) DanglingRef(pack, h.RuleRefId, $"Holder \"{h.Name}\"", h.Id, h.Name, issues);
        foreach (var a in pack.Alerts) DanglingRef(pack, a.RuleRefId, $"Alert \"{a.Name}\"", a.Id, a.Name, issues);
    }

    /// <summary>Checklist ids: usable characters, unique across the whole pack (the first holder of an id keeps it, later ones are reported).</summary>
    private static void CheckChecklists(RulesPack pack, List<RulesIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ph in pack.Phases)
        {
            int n = 0;
            foreach (var it in ph.Checklist ?? new())
            {
                n++;
                if (it?.Id is not { } id) continue;
                if (!ChecklistText.IsUsableId(id))
                    Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, $"Phase \"{ph.Name}\": checklist item {n} has an unusable id \"{id}\"; use letters, digits, '-', '_' or '.'");
                else if (!seen.Add(id))
                    Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, $"Phase \"{ph.Name}\": checklist item id \"{id}\" is used more than once");
            }
        }
    }

    private static void CheckLabels(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties)
        {
            if (string.IsNullOrWhiteSpace(p.Labels)) continue;
            if (pack.ById<TableDef>(p.Labels!) is not { } t)
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" takes its labels from a table that no longer exists");
            else if (t.Kind == TableKind.TwoD)
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" takes its labels from table \"{t.Name}\", which has more than one column");
        }
    }

    private static void CheckHolders(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var p in pack.Properties)
        {
            if (p.Holders is not { Count: > 0 } list) continue;
            if (p.Scope == PropertyScope.Pieces)
                Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" lists holders but is not a holder property");
            foreach (var h in list.Distinct(StringComparer.Ordinal))
                if (h != HolderDef.GlobalId && pack.ById<HolderDef>(h) is null)
                    Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" names holder \"{h}\", which does not exist");
        }
    }

    /// <summary>The name a holder goes by in messages: its name, or Global for the built-in holder.</summary>
    private static string HolderLabel(RulesPack pack, string? holderId) =>
        holderId == HolderDef.GlobalId ? "Global" : pack.ById<HolderDef>(holderId ?? "")?.Name ?? holderId ?? "";

    /// <summary>Each distinct cycle once, on the first property of it in pack order.</summary>
    private static void CheckComputedCycles(RulesPack pack, List<RulesIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in pack.Properties)
        {
            if (PropertyFacts.CycleFrom(pack, p) is not { } cycle) continue;
            if (!seen.Add(string.Join("|", cycle.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)))) continue;
            Add(issues, RulesIssueSeverity.Error, p.Id, p.Name, $"Property \"{p.Name}\" is computed from itself: {string.Join(" → ", cycle)}");
        }
    }

    /// <summary>Problems in an applies-to/filter expression, as message tails: property names (variables and has() arguments) that no property has,
    /// and lookup() table names that no table has. The table name of a lookup is not a property; its other arguments are walked as usual.</summary>
    private const string RowOutsideFilterTail = "row() can only be used in a choices filter";

    /// <param name="allowRow">True only for a choices filter, where row() is the row key being tested; anywhere else row() is a problem.</param>
    private static IEnumerable<string> FilterRefProblems(string text, RulesPack pack, bool allowRow = false)
    {
        var found = new List<string>();
        try { Walk(Parser.Parse(text)); }
        catch (ParseError) { }
        return found.Distinct(StringComparer.Ordinal);

        void Prop(string n, bool value = true)
        {
            var q = pack.PropertyByName(n);
            if (q is null) found.Add(UnknownPropertyTail(n));
            else if (value && KeyedFacts.IsKeyed(q)) found.Add($"reads keyed property \"{q.Name}\"; use keyed()");
        }
        void Walk(AstExpr e)
        {
            switch (e)
            {
                case VarRef v: Prop(v.Name); break;
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function == "layer") { if (c.Args.Count != 1 || c.Args[0] is not TextLit) found.Add("layer() needs a layer name in quotes"); }
                    else if (c.Function == "has" && c.Args.Count == 1 && c.Args[0] is TextLit t) Prop(t.Value, false);
                    else if (c.Function == "has" && c.Args.Count == 1 && c.Args[0] is VarRef hv) Prop(hv.Name, false);
                    else if (c.Function is "lookup" or "lookuprange" && c.Args.Count > 0 && c.Args[0] is VarRef tv)
                    {
                        if (pack.TableByName(tv.Name) is null) found.Add($"refers to unknown table \"{tv.Name}\"");
                        foreach (var a in c.Args.Skip(1)) Walk(a);
                    }
                    else if (c.Function == "holder" && c.Args is [VarRef hn, VarRef hp]) found.AddRange(HolderCallProblems(hn.Name, hp.Name, pack));
                    else if (c.Function == "runs") found.AddRange(RunsProblems(c, pack));
                    else if (c.Function == "row") { if (!allowRow) found.Add(RowOutsideFilterTail); }
                    else if (c.Function == "result") found.Add(IEvalContext.ResultOutsideWhen);   // B17 #82: only an output's condition
                    else if (ExprFacts.IsAggregate(c.Function)) found.AddRange(AggregateProblems(c, pack));
                    else if (c.Function == "keyed") { found.AddRange(KeyedProblems(c, pack)); if (c.Args.Count > 1) Walk(c.Args[1]); }
                    else if (c.Function == "keyed2") { found.AddRange(Keyed2Problems(c, pack)); foreach (var a in c.Args.Skip(1).Take(2)) Walk(a); }
                    else if (c.Function == "distance") { found.AddRange(DistanceProblems(c)); foreach (var a in c.Args) Walk(a); }
                    else if (c.Function == "concat") { found.AddRange(ConcatProblems(c)); foreach (var a in c.Args) Walk(a); }
                    else if (c.Function != "holder") foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>Problems in a runs() call, as message tails: a formula id that is not quoted text or names no formula, a period that is not stage, turn or game.</summary>
    private static IEnumerable<string> RunsProblems(Call c, RulesPack pack)
    {
        if (c.Args.Count == 0 || c.Args[0] is not TextLit id) yield return "runs() needs a formula id in quotes";
        else if (pack.ById<FormulaDef>(id.Value) is null) yield return $"runs() names formula \"{id.Value}\", which does not exist";
        var period = c.Args.Count > 1 ? (c.Args[1] is TextLit pl ? RunPeriods.Normalise(pl.Value) : null) : "game";
        if (period == null) yield return RunPeriods.PeriodError;
        else if (RunPeriods.StageWindow(period) != null && RunPeriods.StagesBlock(pack) == null) yield return RunPeriods.StagesBlockError;   // B21 #96
        if (c.Args.Count > 2 && c.Args[0] is TextLit kid && pack.ById<FormulaDef>(kid.Value) is { } kf && string.IsNullOrWhiteSpace(kf.RunKey))
            yield return $"runs() counts formula \"{kid.Value}\" per key, but it has no run key";
    }

    /// <summary>Problems in a holder(H, P) call, as message tails: an unknown holder, an unknown property, a property that is not a holder property.</summary>
    private static IEnumerable<string> HolderCallProblems(string holder, string property, RulesPack pack, bool keyed = false)
    {
        HolderDef? Find() => keyed ? pack.HolderByRef(holder) : pack.HolderByName(holder);   // B14: keyed() also names a holder by id
        if (Find() is null) yield return $"refers to unknown holder \"{holder}\"";
        var prop = pack.PropertyByName(property);
        if (prop is null) yield return UnknownPropertyTail(property);
        else if (prop.Scope == PropertyScope.Pieces) yield return $"refers to \"{prop.Name}\", which is not a holder property";
        else if (Find() is { } h && !PropertyFacts.KeptBy(prop, h.Id))
            yield return $"refers to \"{prop.Name}\", which holder \"{h.Name}\" does not keep";
    }

    /// <summary>
    /// Problems in a piece-sum call, as message tails: a property that does not exist, a filter that does not parse (the same parse the unit filters get),
    /// a filter that names an unknown property or table. The filter is a separate expression run per piece, so its names are not the formula's variables.
    /// </summary>
    private static IEnumerable<string> AggregateProblems(Call c, RulesPack pack)
    {
        var (property, filter) = ExprFacts.AggregateArgs(c);
        var prop = property is null ? null : pack.PropertyByName(property);
        if (property is not null && prop is null) yield return $"{c.Function}() names unknown property \"{property}\"";
        else if (prop is { Scope: PropertyScope.Holders }) yield return $"{c.Function}() needs a piece property, not \"{property}\"";
        if (KeyedFacts.IsKeyed(prop)) yield return $"{c.Function}() cannot total keyed property \"{prop!.Name}\"";
        if (ExprFacts.AggregateRelation(c) is { } relation)
            foreach (var r in RelationProblems(c.Function, relation, pack)) yield return r;
        if (string.IsNullOrWhiteSpace(filter)) yield break;
        if (ParseProblem(filter) is { } pe) yield return $"the filter of {c.Function}() does not parse: {pe}";
        else
        {
            foreach (var u in FilterRefProblems(filter, pack)) yield return $"the filter of {c.Function}() {u}";
            foreach (var h in AggregateHints(c, pack)) yield return h;
        }
    }

    /// <summary>B21 #85: problems of an attachment relation ("Relation = Key"), as message tails: its form, unknown, holder-only or keyed
    /// properties, a computed Relation (a counter is attached by a stored value).</summary>
    private static IEnumerable<string> RelationProblems(string fn, string relation, RulesPack pack)
    {
        if (ExprFacts.Relation(relation) is not { } r) { yield return $"{fn}() relation must read \"Relation = Key\""; yield break; }
        foreach (var name in new[] { r.Relation, r.Key })
        {
            var p = pack.PropertyByName(name);
            if (p is null) yield return $"{fn}() relation names unknown property \"{name}\"";
            else if (p.Scope == PropertyScope.Holders) yield return $"{fn}() relation needs piece properties, not \"{p.Name}\"";
            else if (KeyedFacts.IsKeyed(p)) yield return $"{fn}() relation cannot use keyed property \"{p.Name}\"";
            else if (name == r.Relation && PropertyFacts.IsComputed(p)) yield return $"{fn}() relation \"{p.Name}\" is computed; a counter is attached by a stored value";
        }
    }

    private const string PrivateBeforeSideMarker = " before its side() test, so players who do not hold every side see the result as hidden";

    /// <summary>B11: warning tails for a piece-sum call (reported as warnings, see <see cref="Add"/>): its filter reads a Private property before its side() test in a pack with two or more alliance groups.</summary>
    private static IEnumerable<string> AggregateHints(Call c, RulesPack pack)
    {
        var filter = ExprFacts.AggregateArgs(c).Filter;
        if (string.IsNullOrWhiteSpace(filter) || SideFacts.Groups(pack) < 2) yield break;
        AstExpr e;
        try { e = Parser.Parse(filter); }
        catch (ParseError) { yield break; }
        if (ExprFacts.PrivateReadBeforeSide(pack, e) is { } p)
            yield return $"{c.Function}() filter reads Private property \"{p}\"{PrivateBeforeSideMarker}";
    }

    private static string UnknownPropertyTail(string name) => $"refers to unknown property \"{name}\"";

    /// <summary>
    /// The aggregates that need a piece (hexsum(), attachedsum() ...) an expression text calls, also inside the filters of its aggregate calls, distinct in text order. Empty when
    /// the text does not parse (that is reported elsewhere).
    /// </summary>
    private static List<string> PieceBoundAggregatesIn(string? text)
    {
        var found = new List<string>();
        Scan(text);
        return found.Distinct(StringComparer.Ordinal).ToList();

        void Scan(string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) return;
            try { Walk(Parser.Parse(t)); }
            catch (ParseError) { }
        }
        void Walk(AstExpr e)
        {
            switch (e)
            {
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (ExprFacts.NeedsPiece(c.Function) || c.Function is "runs" or "hex" or "distance") found.Add(c.Function);
                    if (ExprFacts.IsAggregate(c.Function)) Scan(ExprFacts.AggregateArgs(c).Filter);
                    foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>The first side() or alliance() (B20) call of the expression text, as "side()" or "alliance()"; null when it has none or does not parse.</summary>
    private static string? UsesSide(string text)
    {
        try { return Find(Parser.Parse(text)); }
        catch (ParseError) { return null; }

        static string? Find(AstExpr e) => e switch
        {
            Unary u => Find(u.Operand),
            Binary b => Find(b.Left) ?? Find(b.Right),
            Call c when c.Function is "side" or "alliance" => c.Function + "()",
            Call c => c.Args.Select(Find).FirstOrDefault(x => x != null),
            _ => null,
        };
    }

    private static void Guarded(List<RulesIssue> issues, string id, string name, Action check)
    {
        try { check(); }
        catch (Exception ex) { Add(issues, RulesIssueSeverity.Error, id, name, $"Validation of \"{name}\" failed unexpectedly: {ex.Message}"); }
    }

    // ---- phases ----

    /// <summary>Checks an expression: parse error, else unknown property names. Message is "{who}: {what} {problem}".</summary>
    private static void CheckPhaseExpr(RulesPack pack, string? text, string who, string what, Action<string> err)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (ParseProblem(text!) is { } pe) err($"{who}: {what} {pe}");
        else foreach (var u in FilterRefProblems(text!, pack)) err($"{who}: {what} {u}");
    }

    /// <summary>Pack level: every side (two or more) in one alliance hides nothing from anyone.</summary>
    private static void CheckAlliances(RulesPack pack, List<RulesIssue> issues)
    {
        if (pack.Sides.Count < 2 || SideFacts.Groups(pack) != 1 || pack.Sides.Any(x => SideFacts.Alliance(x) is null)) return;
        Add(issues, RulesIssueSeverity.Warning, pack.Id, pack.Name, $"Every side is in alliance \"{SideFacts.Alliance(pack.Sides[0])}\", so nothing is hidden from any player");
    }

    private static void CheckSide(SideDef s, RulesPack pack, List<RulesIssue> issues)
    {
        int at = pack.Sides.IndexOf(s);
        foreach (var f in (s.FormerIds ?? new()).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal))
        {
            var current = pack.Sides.FirstOrDefault(x => x.Id == f);
            if (current != null)
                Add(issues, RulesIssueSeverity.Error, s.Id, s.Name, $"Side \"{s.Name}\": former id \"{f}\" is the id of side \"{current.Name}\"");
            else if (pack.Sides.Take(Math.Max(at, 0)).FirstOrDefault(x => x.FormerIds != null && x.FormerIds.Contains(f)) is { } earlier)
                Add(issues, RulesIssueSeverity.Error, s.Id, s.Name, $"Side \"{s.Name}\": former id \"{f}\" is also a former id of side \"{earlier.Name}\"");
        }
        if (SideFacts.Alliance(s) is { } alliance && !pack.Sides.Any(x => !ReferenceEquals(x, s) && string.Equals(SideFacts.Alliance(x), alliance, StringComparison.OrdinalIgnoreCase)))
            Add(issues, RulesIssueSeverity.Warning, s.Id, s.Name, $"Side \"{s.Name}\": alliance \"{alliance}\" has no other side");
        // An empty filter matches every unit; with several sides that side owns every piece it comes before (ownership is first match).
        if (string.IsNullOrWhiteSpace(s.UnitFilter) && pack.Sides.Count > 1)
            Add(issues, RulesIssueSeverity.Warning, s.Id, s.Name, $"Side \"{s.Name}\": unit filter is empty, so it matches every unit");
        CheckPhaseExpr(pack, s.UnitFilter, $"Side \"{s.Name}\"", "unit filter",
            m => Add(issues, RulesIssueSeverity.Error, s.Id, s.Name, m));
        // A side's filter decides who owns a piece, so it cannot depend on the owning side.
        if (!string.IsNullOrWhiteSpace(s.UnitFilter) && UsesSide(s.UnitFilter!) is { } sideCall)
            Add(issues, RulesIssueSeverity.Error, s.Id, s.Name, $"Side \"{s.Name}\": unit filter may not use {sideCall}");
        // A player's view strips Private values, so there a filter reading one cannot place another side's pieces; a computed property that is
        // Private in effect is hidden only on pieces of a side the viewer does not hold, so it would show on those pieces.
        if (!string.IsNullOrWhiteSpace(s.UnitFilter) && ParseProblem(s.UnitFilter!) == null
            && pack.Properties.Any(p => p != null && PropertyFacts.IsComputed(p) && !PropertyFacts.IsPublic(pack, p)))
            foreach (var v in Parser.Variables(Parser.Parse(s.UnitFilter!)).Distinct(StringComparer.Ordinal))
                if (pack.PropertyByName(v) is { } read && !PropertyFacts.IsPublic(pack, read))
                    Add(issues, RulesIssueSeverity.Error, s.Id, s.Name,
                        $"Side \"{s.Name}\": unit filter may not read Private property \"{read.Name}\" while the pack has Private computed properties (players' views could not tell whose pieces they hide)");
        // A lookup of a table a non-Public property overrides reads that property's value on the piece, which a player's view hides
        // inside a unit filter (the side is not known yet), so the filter could not place the piece.
        if (!string.IsNullOrWhiteSpace(s.UnitFilter) && ParseProblem(s.UnitFilter!) == null)
            foreach (var t in ExprFacts.LookupTables(Parser.Parse(s.UnitFilter!)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                if (pack.TableByName(t) is { } table && CellOverrideFacts.HiddenOverride(pack, table.Id))
                    Add(issues, RulesIssueSeverity.Error, s.Id, s.Name,
                        $"Side \"{s.Name}\": unit filter may not look up table \"{table.Name}\", which a Private property overrides");
        // Ownership evaluates side filters without the module's grid, so there is no hex to read.
        foreach (var fn in PieceBoundAggregatesIn(s.UnitFilter))
            Add(issues, RulesIssueSeverity.Error, s.Id, s.Name, $"Side \"{s.Name}\": {fn}() is not available in a side's unit filter");
    }

    private static void CheckPhase(RulesPack pack, PhaseDef ph, List<RulesIssue> issues)
    {
        string who = $"Phase \"{ph.Name}\"";
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, m);

        if (!string.IsNullOrEmpty(ph.SideId) && pack.ById<SideDef>(ph.SideId!) is null)
            Err($"{who}: side \"{ph.SideId}\" does not exist");
        if (!string.IsNullOrEmpty(ph.RuleRefId) && pack.ById<RuleRef>(ph.RuleRefId!) is null)
            Err($"{who}: rule reference \"{ph.RuleRefId}\" does not exist");

        CheckReactors(pack, ph, issues);
        CheckRunEntries(pack, ph, ph.OnStart, "start", issues);
        CheckRunEntries(pack, ph, ph.OnEnd ?? new(), "end", issues);
        foreach (var e in ph.OnMove)
        {
            var f = pack.ById<FormulaDef>(e.FormulaId);
            if (f is null) Err($"{who}: formula \"{e.FormulaId}\" does not exist");
            else if (!f.Bindings.Any(b => b.Kind is BindingKind.Moved or BindingKind.Input or BindingKind.Unit
                                              or BindingKind.Global or BindingKind.Holder))
                Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: on-move formula \"{f.Name}\" has no Moved binding");
            CheckPhaseExpr(pack, e.UnitFilter, who, "on-move filter", Err);
            WarnOutsidePhases(ph, f, "move", issues);
        }
        CheckPhaseCondition(pack, ph, issues);
        int itemNo = 0;
        foreach (var it in ph.Checklist ?? new())
        {
            itemNo++;
            if (it is null) continue;
            DanglingRef(pack, it.RuleRefId, $"{who}: checklist item {itemNo}", ph.Id, ph.Name, issues);
            foreach (var (kind, id, _) in ChecklistText.Tokens(it.Text).DistinctBy(t => (t.Kind, t.Id)))
            {
                if (kind == "item" && ChecklistText.ItemById(pack, id) is null)
                    Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: checklist item {itemNo} names item \"{id}\", which does not exist");
                else if (kind == "formula" && pack.ById<FormulaDef>(id) is null)
                    Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: checklist item {itemNo} names formula \"{id}\", which does not exist");
            }
        }
        for (int wi = 0; wi < ph.Warnings.Count; wi++)
        {
            var w = ph.Warnings[wi];
            CheckPhaseExpr(pack, w.Condition, who, "warning condition", Err);
            DanglingRef(pack, w.RuleRefId, $"{who}: warning {wi + 1}", ph.Id, ph.Name, issues);
            if (string.IsNullOrWhiteSpace(w.Message)) Err($"{who}: warning message is empty");
            else if (ShowsOnceWithUnit(pack, w.Condition, w.Message))
                Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: warning {ShowsOnceText}");
        }
    }

    /// <summary>OnStart / OnEnd entries: the formula exists, the unit filter is sound, the formula is allowed in this phase. <paramref name="kind"/> is "start" or "end".</summary>
    private static void CheckRunEntries(RulesPack pack, PhaseDef ph, List<StartEntry> entries, string kind, List<RulesIssue> issues)
    {
        string who = $"Phase \"{ph.Name}\"";
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, m);
        int n = 0;
        foreach (var e in entries)
        {
            var f = pack.ById<FormulaDef>(e.FormulaId);
            if (f is null) Err($"{who}: formula \"{e.FormulaId}\" does not exist");
            CheckPhaseExpr(pack, e.UnitFilter, who, $"on-{kind} filter", Err);
            WarnOutsidePhases(ph, f, kind, issues);
            n++;
            if (e.Sealed) CheckSealedEntry(pack, ph, e, f, n, kind, issues);
            // B20 #78 / #79: a side named by a global, or each unit's own side
            var ways = (string.IsNullOrEmpty(e.AskSideId) ? 0 : 1) + (string.IsNullOrEmpty(e.AskSideFrom) ? 0 : 1) + (e.AskOwner ? 1 : 0);
            if (ways > 1) Err($"{who}: {kind} entry {n} asks a side in more than one way; keep one");
            if (!string.IsNullOrEmpty(e.AskSideFrom))
            {
                var g = pack.ById<PropertyDef>(e.AskSideFrom!);
                if (g is null || g.Scope == PropertyScope.Pieces || (g.KeyedBy != null && KeyedFacts.IsKeyed(g)) || (g.Holders != null && !g.Holders.Contains(HolderDef.GlobalId)))
                    Err($"{who}: {kind} entry {n} asks the side given by \"{e.AskSideFrom}\", which is not a global property");
                else
                {
                    var gName = string.IsNullOrWhiteSpace(g.Name) ? g.Id : g.Name;
                    if (!PropertyFacts.IsPublic(pack, g))
                        Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: {kind} entry {n} asks the side given by \"{gName}\", which is not Public: every player learns its value from who is asked");
                    // B20 review: a value names a side through the global's labels; without them it is a place in the Sides list, which
                    // moves when sides are added (an alliance pack splitting a side into role sides).
                    if (string.IsNullOrWhiteSpace(g.Labels) || pack.ById<TableDef>(g.Labels!) is not { } labels)
                    {
                        if (SideFacts.HasAlliances(pack))
                            Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: {kind} entry {n} asks the side given by \"{gName}\" by its place in the Sides list; give it a Labels table naming the sides, so adding or moving sides keeps the same side");
                    }
                    else
                        foreach (var cell in labels.Cells.SelectMany(r => r ?? new()).Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct())
                            if (SideFacts.Named(pack, cell) is null)
                                Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: {kind} entry {n} asks the side given by \"{gName}\", whose label \"{cell}\" names no side");
                }
            }
            if (e.AskOwner)
            {
                if (e.ForEach != ForEachMode.Units) Err($"{who}: {kind} entry {n} asks each unit's side, so it must run for each unit");
                if (!string.IsNullOrEmpty(ph.SideId)) Err($"{who}: {kind} entry {n} asks a side, but only a phase without a side may ask one");
                // Who is asked shows to every player (the phase panel, a refused press), so a filter over hidden values would tell which
                // sides have units it picks.
                if ((!string.IsNullOrWhiteSpace(e.UnitFilter) && FilterMayReadHidden(pack, e.UnitFilter!))
                    || (!string.IsNullOrWhiteSpace(f?.Precondition) && FilterMayReadHidden(pack, f!.Precondition!)))
                    Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: {kind} entry {n} asks each unit's side, but its filter reads values another side may not see: every player learns which sides have units it picks");
            }
            if (string.IsNullOrEmpty(e.AskSideId) && string.IsNullOrEmpty(e.AskSideFrom)) continue;
            if (!string.IsNullOrEmpty(e.AskSideId) && pack.ById<SideDef>(e.AskSideId!) is null) Err($"{who}: {kind} entry {n} asks side \"{e.AskSideId}\", which does not exist");
            if (e.ForEach != ForEachMode.Once) Err($"{who}: {kind} entry {n} asks a side, so it must run once, not for each unit");
            if (!string.IsNullOrEmpty(ph.SideId)) Err($"{who}: {kind} entry {n} asks a side, but only a phase without a side may ask one");
        }
    }

    /// <summary>B7: a sealed entry is a start entry that runs once, in a phase without a side, with no Asks side, and its formula asks and neither rolls dice nor picks a piece.</summary>
    private static void CheckSealedEntry(RulesPack pack, PhaseDef ph, StartEntry e, FormulaDef? f, int n, string kind, List<RulesIssue> issues)
    {
        string who = $"Phase \"{ph.Name}\"";
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, $"{who}: {m}");
        void Warn(string m) => Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: {m}");
        if (kind != "start") { Err($"{kind} entry {n} is sealed; only a start entry can be sealed"); return; }
        if (e.ForEach != ForEachMode.Once) Err($"start entry {n} is sealed, so it must run once, not for each unit");
        if (!string.IsNullOrEmpty(ph.SideId)) Err($"start entry {n} is sealed, but only a phase without a side may have one");
        if (!string.IsNullOrEmpty(e.AskSideId) || !string.IsNullOrEmpty(e.AskSideFrom) || e.AskOwner) Err($"start entry {n} is sealed, so it asks every side; leave Asks side empty");
        if (f is not null)
        {
            if (f.Bindings.Any(b => b.Kind == BindingKind.Roll) || FormulaCallsDice(f)) Err($"start entry {n} is sealed, but formula \"{f.Name}\" rolls dice");
            if (f.Bindings.Any(b => b.Kind == BindingKind.Piece)) Err($"start entry {n} is sealed, but formula \"{f.Name}\" picks a piece");
            if (f.Bindings.Any(b => b.Kind == BindingKind.Draw)) Err($"start entry {n} is sealed, but formula \"{f.Name}\" draws at random");
            if (!f.Bindings.Any(b => b.Kind == BindingKind.Input)) Warn($"start entry {n} is sealed, but formula \"{f.Name}\" asks for nothing");
        }
        if (pack.Sides.Count < 2) Warn($"start entry {n} is sealed, but the pack has fewer than two sides");
    }

    /// <summary>B22 #108: a sealed question asked on demand: no dice, no pick, no draw (a guest's answer is stored, not run, until the release);
    /// its sealed sides exist, one per alliance at most.</summary>
    private static void CheckSealedAsk(RulesPack pack, FormulaDef f, Action<string> err, Action<string> warn)
    {
        if (!f.SealedAsk)
        {
            if (f.SealedSides is { Count: > 0 }) err("lists sealed sides but is not a sealed question");
            return;
        }
        if (f.Bindings.Any(b => b.Kind == BindingKind.Roll) || FormulaCallsDice(f)) err("is a sealed question, but rolls dice");
        if (f.Bindings.Any(b => b.Kind == BindingKind.Piece)) err("is a sealed question, but picks a piece");
        if (f.Bindings.Any(b => b.Kind == BindingKind.Draw)) err("is a sealed question, but draws at random");
        if (!f.Bindings.Any(b => b.Kind == BindingKind.Input)) warn("is a sealed question, but asks for nothing");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in f.SealedSides ?? new())
        {
            if (pack.Sides.FirstOrDefault(x => x != null && x.Id == id) is not { } side) { err($"sealed side \"{id}\" does not exist"); continue; }
            var group = SideFacts.Alliance(side) ?? "\u0000" + side.Id;
            if (!seen.Add(group))
                err(SideFacts.Alliance(side) is { } a ? $"sealed sides list two sides of alliance \"{a}\"" : $"sealed sides list \"{id}\" twice");
        }
    }

    /// <summary>True when any expression of the formula (text, precondition, bindings, outputs) that parses calls dice().</summary>
    private static bool FormulaCallsDice(FormulaDef f) =>
        new[] { f.Text, f.Precondition }.Concat(f.Bindings.SelectMany(FormulaVariables.Sources)).Concat(FormulaVariables.OutputSources(f))
            .Any(src => !string.IsNullOrWhiteSpace(src) && ParseProblem(src!) is null && ExprFacts.CallsFunction(Parser.Parse(src!), "dice"));

    private static void WarnOutsidePhases(PhaseDef ph, FormulaDef? f, string kind, List<RulesIssue> issues)
    {
        if (f?.Phases is { Count: > 0 } allowed && !allowed.Contains(ph.Id))
            Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"Phase \"{ph.Name}\": {kind} entry runs \"{f.Name}\", which is limited to other phases");
    }

    /// <summary>The tail of the notice for a game-level warning or alert whose message names {unit}.</summary>
    internal const string ShowsOnceText = "shows once (its condition never reads the unit), so {unit} is left out";

    /// <summary>
    /// True when the condition parses and is game-level (<see cref="ExprFacts.IsGameLevel"/>: it is shown once, not once per unit) while
    /// the message uses {unit}, which is then left out.
    /// </summary>
    private static bool ShowsOnceWithUnit(RulesPack pack, string? condition, string? message)
    {
        if (string.IsNullOrWhiteSpace(condition) || message?.Contains("{unit}", StringComparison.Ordinal) != true) return false;
        try { return ExprFacts.IsGameLevel(Parser.Parse(condition), pack); }
        catch (ParseError) { return false; }
    }

    private static readonly string[] ForbiddenConditionFunctions = { "name", "marker", "layer", "has", "dice", "side", "alliance", "map", "holder", "runs", "row", "hexsum", "hexcount", "hexmax", "hexmin", "attachedsum", "attachedcount", "attachedmax", "attachedmin", "hex", "distance" };

    /// <summary>A phase's run condition reads only global properties, tables, turn()/stage(), constants and pure functions.</summary>
    private static void CheckPhaseCondition(RulesPack pack, PhaseDef ph, List<RulesIssue> issues)
    {
        string who = $"Phase \"{ph.Name}\"";
        CheckConditionExpr(pack, ph.Condition, who, m => Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, m),
            () => Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who} never runs (its condition is always false)"));
    }

    /// <summary>
    /// The phase-condition rules for any condition text (a phase's, a victory condition's); errors read "{who}: condition {problem}".
    /// <paramref name="neverTrue"/> is called when the condition reads nothing and is always false (null = not reported).
    /// </summary>
    /// <param name="allowHolder">B22 #107: a victory condition may read <c>holder(Holder, Prop)</c> (checked as everywhere else); a phase
    /// condition may not.</param>
    private static void CheckConditionExpr(RulesPack pack, string? text, string who, Action<string> Err, Action? neverTrue, bool allowHolder = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        AstExpr ast;
        try { ast = Parser.Parse(text!); }
        catch (ParseError e) { Err($"{who}: condition {e.Message}"); return; }

        var vars = new List<string>();
        var forbidden = new List<string>();
        bool dynamic = false;   // reads something that can change: turn(), stage() or a table
        var unknownTables = new List<string>();
        var aggregateProblems = new List<string>();
        Walk(ast);

        foreach (var fn in forbidden.Distinct()) Err($"{who}: condition may not use {fn}()");
        foreach (var t in unknownTables.Distinct(StringComparer.Ordinal)) Err($"{who}: condition refers to unknown table \"{t}\"");
        foreach (var m in aggregateProblems.Distinct(StringComparer.Ordinal)) Err($"{who}: condition {m}");
        foreach (var v in vars.Distinct(StringComparer.Ordinal))
        {
            var p = pack.PropertyByName(v);
            if (p is null || p.Scope is not (PropertyScope.Holders or PropertyScope.Both))
                Err($"{who}: condition uses \"{v}\", which is not a global property");
        }

        if (vars.Count == 0 && !dynamic && forbidden.Count == 0)
        {
            try
            {
                var r = Evaluator.Evaluate(ast, new ConstantContext());
                if (r.Kind != ValueKind.Text && !r.IsTruthy) neverTrue?.Invoke();
            }
            catch (EvalError) { }
        }

        void Walk(AstExpr e)
        {
            switch (e)
            {
                case VarRef v: vars.Add(v.Name); break;
                case Unary u: Walk(u.Operand); break;
                case Binary b: Walk(b.Left); Walk(b.Right); break;
                case Call c:
                    if (c.Function == "holder" && allowHolder)
                    {
                        dynamic = true;
                        if (c.Args is [VarRef hn, VarRef hp]) aggregateProblems.AddRange(HolderCallProblems(hn.Name, hp.Name, pack));
                        break;
                    }
                    if (ForbiddenConditionFunctions.Contains(c.Function)) forbidden.Add(c.Function);
                    if (c.Function == "keyed")
                    {
                        // keyed(P, key) reads P (a global property) at the key; the names are not variables, the key is an expression of its own
                        dynamic = true;
                        if (c.Args.Count > 0 && c.Args[0] is VarRef kv)
                        {
                            vars.Add(kv.Name);
                            if (pack.PropertyByName(kv.Name) is not null) aggregateProblems.AddRange(KeyedProblems(c, pack));
                        }
                        if (c.Args.Count > 1) Walk(c.Args[1]);
                        break;
                    }
                    if (c.Function == "keyed2")
                    {
                        // B21 #89: as keyed(), two keys
                        dynamic = true;
                        if (c.Args.Count > 0 && c.Args[0] is VarRef kv2)
                        {
                            vars.Add(kv2.Name);
                            if (pack.PropertyByName(kv2.Name) is not null) aggregateProblems.AddRange(Keyed2Problems(c, pack));
                        }
                        foreach (var a in c.Args.Skip(1).Take(2)) Walk(a);
                        break;
                    }
                    if (c.Function is "turn" or "stage" or "segment" or "lookup" or "lookuprange" || ExprFacts.IsAggregate(c.Function)) dynamic = true;
                    if (ExprFacts.IsAggregate(c.Function)) { aggregateProblems.AddRange(AggregateProblems(c, pack)); break; }
                    if (c.Function is "lookup" or "lookuprange" && c.Args.Count > 0 && c.Args[0] is VarRef tv)
                    {
                        if (pack.TableByName(tv.Name) is null) unknownTables.Add(tv.Name);
                        foreach (var a in c.Args.Skip(1)) Walk(a);
                    }
                    else if (c.Function != "holder") foreach (var a in c.Args) Walk(a);
                    break;
            }
        }
    }

    /// <summary>Context for evaluating a condition that reads nothing: any variable or table read is an <see cref="EvalError"/>.</summary>
    private sealed class ConstantContext : IEvalContext
    {
        public Value GetVariable(string name) => throw new EvalError($"No value for {name}");
        public Value Lookup(string tableName, Value row, Value? col) => throw new EvalError("No tables here");
        public Value LookupRange(string table, Value row, Value value) => throw new EvalError("No tables here");
        public IReadOnlyList<int> RollDice(int n, int sides) => throw new EvalError("No dice here");
        public bool Has(string property) => throw new EvalError("No pieces here");
        public Value PieceName() => throw new EvalError("No pieces here");
        public Value Marker(string key) => throw new EvalError("No pieces here");
        public double Turn() => throw new EvalError("No turn here");     // a key such as turn() - 5 has no constant value
        public double Stage() => throw new EvalError("No stage here");
        public Value AskSide() => throw new EvalError("No side here");   // a key such as askside() has no constant value
    }

    /// <summary>B9: a holder's owner expression parses, reads only Public values of this holder or the global holder, uses no piece function, and a constant result names a side.</summary>
    private static void CheckOwnerExprs(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var h in pack.Holders)
        {
            if (string.IsNullOrWhiteSpace(h.OwnerExpr)) continue;
            var holder = h;
            Guarded(issues, holder.Id, holder.Name, () =>
            {
                string who = $"Holder \"{holder.Name}\"";
                void Err(string m) => Add(issues, RulesIssueSeverity.Error, holder.Id, holder.Name, $"{who}: {m}");
                void Warn(string m) => Add(issues, RulesIssueSeverity.Warning, holder.Id, holder.Name, $"{who}: {m}");
                if (pack.Sides.Count == 0) Warn("the pack has no sides, so the owner expression is not used");
                AstExpr ast;
                try { ast = Parser.Parse(holder.OwnerExpr!); }
                catch (ParseError e) { Err($"owner expression {e.Message}"); return; }

                var forbidden = new List<string>();
                var problems = new List<string>();
                bool reads = false;   // reads a property, a table or turn()/stage()/segment(): not a constant
                void Prop(string n)
                {
                    reads = true;
                    var q = pack.PropertyByName(n);
                    if (q is null) problems.Add($"owner expression reads unknown property \"{n}\"");
                    else if (!PropertyFacts.IsPublic(pack, q)) problems.Add($"owner expression reads \"{n}\", which is not Public; every player must be able to tell who owns the holder");
                    else if (q.Scope == PropertyScope.Pieces) problems.Add($"owner expression reads \"{n}\", which is not a holder property");
                    else if (!PropertyFacts.KeptBy(q, holder.Id) && !PropertyFacts.KeptBy(q, HolderDef.GlobalId))
                        problems.Add($"owner expression reads \"{n}\", which neither this holder nor the global holder keeps");
                }
                void Walk(AstExpr e)
                {
                    switch (e)
                    {
                        case VarRef v: Prop(v.Name); break;
                        case Unary u: Walk(u.Operand); break;
                        case Binary b: Walk(b.Left); Walk(b.Right); break;
                        case Call c:
                            if (ForbiddenConditionFunctions.Contains(c.Function) || ExprFacts.IsAggregate(c.Function)) { forbidden.Add(c.Function); break; }
                            if (c.Function == "keyed")
                            {
                                reads = true;
                                if (c.Args.Count > 0 && c.Args[0] is VarRef kv) Prop(kv.Name);
                                if (c.Args.Count is 2 && c.Args[0] is VarRef kn && pack.PropertyByName(kn.Name) is not null)
                                    foreach (var tail in KeyedProblems(c, pack)) problems.Add($"owner expression {tail}");
                                if (c.Args.Count > 2) problems.Add("owner expression keyed() cannot name a holder");
                                if (c.Args.Count > 1) Walk(c.Args[1]);
                                break;
                            }
                            if (c.Function == "keyed2")
                            {
                                // B21 #89: as keyed(), two keys
                                reads = true;
                                if (c.Args.Count > 0 && c.Args[0] is VarRef kv2) Prop(kv2.Name);
                                if (c.Args.Count is 3 && c.Args[0] is VarRef kn2 && pack.PropertyByName(kn2.Name) is not null)
                                    foreach (var tail in Keyed2Problems(c, pack)) problems.Add($"owner expression {tail}");
                                if (c.Args.Count > 3) problems.Add("owner expression keyed2() cannot name a holder");
                                foreach (var a in c.Args.Skip(1).Take(2)) Walk(a);
                                break;
                            }
                            if (c.Function is "turn" or "stage" or "segment") reads = true;
                            if (c.Function is "lookup" or "lookuprange" && c.Args.Count > 0 && c.Args[0] is VarRef tv)
                            {
                                reads = true;
                                if (pack.TableByName(tv.Name) is null) problems.Add($"owner expression refers to unknown table \"{tv.Name}\"");
                                foreach (var a in c.Args.Skip(1)) Walk(a);
                            }
                            else foreach (var a in c.Args) Walk(a);
                            break;
                    }
                }
                Walk(ast);
                foreach (var fn in forbidden.Distinct(StringComparer.Ordinal)) Err($"owner expression cannot use {fn}()");
                foreach (var m in problems.Distinct(StringComparer.Ordinal)) Err(m);
                if (reads || forbidden.Count > 0 || problems.Count > 0 || pack.Sides.Count == 0) return;
                Value r;
                try { r = Evaluator.Evaluate(ast, new ConstantContext()); }
                catch (EvalError) { return; }
                if (r.Kind == ValueKind.Text)
                {
                    var t = r.Text.Trim();
                    if (t.Length > 0 && !pack.Sides.Any(sd => string.Equals(sd.Name?.Trim(), t, StringComparison.OrdinalIgnoreCase) || string.Equals(sd.Id, t, StringComparison.OrdinalIgnoreCase)
                            || (sd.FormerIds?.Contains(t, StringComparer.OrdinalIgnoreCase) ?? false)))
                        Warn($"owner expression gives \"{r.Text}\", which names no side");
                }
                else if (r.Kind == ValueKind.Number)
                {
                    if (r.Number != Math.Floor(r.Number) || r.Number < 0 || r.Number > pack.Sides.Count)
                        Warn($"owner expression gives \"{r.Display()}\", which names no side");
                }
                else Warn($"owner expression gives \"{r.Display()}\", which names no side");
            });
        }
    }

    private static void CheckOwners(RulesPack pack, IReadOnlyCollection<string>? knownMapIds, List<RulesIssue> issues)
    {
        foreach (var h in pack.Holders)
            if (!string.IsNullOrEmpty(h.SideId) && pack.ById<SideDef>(h.SideId!) is null)
                Add(issues, RulesIssueSeverity.Error, h.Id, h.Name, $"Holder \"{h.Name}\": side \"{h.SideId}\" does not exist");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in pack.MapOwners)
            Guarded(issues, m.MapId, m.MapId, () =>
            {
                void Err(string msg) => Add(issues, RulesIssueSeverity.Error, m.MapId, m.MapId, msg);
                string who = $"Map owner \"{m.MapId}\"";
                if (pack.ById<SideDef>(m.SideId) is null) Err($"{who}: side \"{m.SideId}\" does not exist");
                if (knownMapIds != null && !knownMapIds.Contains(m.MapId)) Err($"{who}: map does not exist in the module");
                if (!seen.Add(m.MapId)) Err($"{who}: map has more than one owner");
            });
    }

    private static void CheckAlerts(RulesPack pack, List<RulesIssue> issues)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in pack.Alerts)
            Guarded(issues, a.Id, a.Name, () =>
            {
                string who = $"Alert \"{a.Name}\"";
                void Err(string m) => Add(issues, RulesIssueSeverity.Error, a.Id, a.Name, m);
                if (!ids.Add(a.Id)) Err($"{who}: duplicate id \"{a.Id}\"");
                if (string.IsNullOrWhiteSpace(a.Name)) Err("Alert has no name");
                else if (!names.Add(a.Name)) Err($"Alert \"{a.Name}\": another alert already has this name");
                if (string.IsNullOrWhiteSpace(a.Condition)) Err($"{who}: condition is empty");
                else CheckPhaseExpr(pack, a.Condition, who, "condition", Err);
                if (ShowsOnceWithUnit(pack, a.Condition, a.Message))
                    Add(issues, RulesIssueSeverity.Warning, a.Id, a.Name, $"{who}: {ShowsOnceText}");
                if (!string.IsNullOrEmpty(a.SideId) && pack.ById<SideDef>(a.SideId!) is null)
                    Err($"{who}: side \"{a.SideId}\" does not exist");
            });
    }

    private static void CheckBlocks(RulesPack pack, List<RulesIssue> issues)
    {
        var valid = new List<(PhaseBlock B, int Lo, int Hi, string Label)>();
        foreach (var b in pack.Blocks)
            Guarded(issues, b.FirstPhaseId, b.Label, () =>
            {
                string label = string.IsNullOrEmpty(b.Label) ? "(unnamed)" : b.Label;
                string who = $"Block \"{label}\"";
                void Err(string m) => Add(issues, RulesIssueSeverity.Error, b.FirstPhaseId, b.Label, m);
                int lo = pack.Phases.FindIndex(p => p.Id == b.FirstPhaseId);
                int hi = pack.Phases.FindIndex(p => p.Id == b.LastPhaseId);
                if (lo < 0) Err($"{who}: phase \"{b.FirstPhaseId}\" does not exist");
                if (hi < 0) Err($"{who}: phase \"{b.LastPhaseId}\" does not exist");
                if (lo >= 0 && hi >= 0 && lo > hi) Err($"{who}: its first phase comes after its last phase");
                if (b.Count < 0) Err($"{who}: count cannot be negative");   // 0 = repeat until a player stops
                if (lo >= 0 && hi >= lo) valid.Add((b, lo, hi, label));
            });
        void BlockErr(int i, string m) => Add(issues, RulesIssueSeverity.Error, valid[i].B.FirstPhaseId, valid[i].B.Label, m);
        // Pairs: partial overlap and identical spans are errors; a block strictly inside another is nesting.
        var containers = new List<int>[valid.Count];
        for (int i = 0; i < valid.Count; i++) containers[i] = new();
        for (int i = 0; i < valid.Count; i++)
            for (int j = i + 1; j < valid.Count; j++)
            {
                var (a, b) = (valid[i], valid[j]);
                if (a.Lo > b.Hi || b.Lo > a.Hi) continue;
                if (a.Lo == b.Lo && a.Hi == b.Hi) { BlockErr(i, $"Block \"{a.Label}\" covers the same phases as block \"{b.Label}\""); continue; }
                bool aInB = b.Lo <= a.Lo && a.Hi <= b.Hi, bInA = a.Lo <= b.Lo && b.Hi <= a.Hi;
                if (!aInB && !bInA) { BlockErr(i, $"Block \"{a.Label}\" overlaps block \"{b.Label}\""); continue; }
                containers[aInB ? i : j].Add(aInB ? j : i);
                if (a.B.Count == 0 && b.B.Count == 0 && a.Hi == b.Hi)
                    BlockErr(i, $"Blocks \"{a.Label}\" and \"{b.Label}\" both end at phase \"{pack.Phases[a.Hi].Name}\" and both repeat until a player stops; give one of them a count");
            }
        for (int x = 0; x < valid.Count; x++)
        {
            if (containers[x].Count < 2) continue;
            // The immediate container is the smallest one; it is itself inside another block.
            int near = containers[x].OrderBy(k => valid[k].Hi - valid[k].Lo).First();
            BlockErr(x, $"Block \"{valid[x].Label}\" is inside block \"{valid[near].Label}\", which is itself inside another block; blocks nest one level only");
        }
    }

    private static void CheckReactors(RulesPack pack, PhaseDef ph, List<RulesIssue> issues)
    {
        if (ph.Reactors is not { Count: > 0 } reactors) return;
        string who = $"Phase \"{ph.Name}\"";
        foreach (var id in reactors.Distinct(StringComparer.Ordinal))
            if (pack.ById<SideDef>(id) is null)
                Add(issues, RulesIssueSeverity.Error, ph.Id, ph.Name, $"{who}: reacting side \"{id}\" does not exist");
        if (string.IsNullOrEmpty(ph.SideId))
            Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who} has reacting sides but no side of its own; every side may already act in it");
        else if (reactors.Contains(ph.SideId!))
            Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who} lists its own side as reacting");
        if (pack.ById<SideDef>(ph.SideId ?? "") is { } own && SideFacts.Alliance(own) is { } ownAlliance)
            foreach (var id in reactors.Distinct(StringComparer.Ordinal))
                if (id != own.Id && pack.ById<SideDef>(id) is { } ally && string.Equals(SideFacts.Alliance(ally), ownAlliance, StringComparison.OrdinalIgnoreCase))
                    Add(issues, RulesIssueSeverity.Warning, ph.Id, ph.Name, $"{who}: reacting side \"{ally.Name}\" is an ally of the phase's side, so it already acts in this phase");
    }

    /// <summary>A valid block (both phases found, in order, count not negative) that repeats: a count other than 1 (0 = until stopped).</summary>
    private static bool Repeats(PhaseBlock b, RulesPack pack)
    {
        int lo = pack.Phases.FindIndex(p => p.Id == b.FirstPhaseId), hi = pack.Phases.FindIndex(p => p.Id == b.LastPhaseId);
        return b.Count >= 0 && b.Count != 1 && lo >= 0 && hi >= lo;
    }

    /// <summary>The last turn and stage, and the victory conditions (each checked like a phase condition).</summary>
    private static void CheckGameEnd(RulesPack pack, List<RulesIssue> issues)
    {
        Guarded(issues, pack.Id, pack.Name, () =>
        {
            void PackErr(string m) => Add(issues, RulesIssueSeverity.Error, pack.Id, pack.Name, m);
            if (pack.LastTurn is < 1) PackErr("The last turn must be at least 1");
            if (pack.LastStage is < 1) PackErr("The last stage must be at least 1");
            if (pack.LastStage != null && pack.LastTurn == null) PackErr("A last stage needs a last turn");
            if (pack.LastStage != null && !pack.Blocks.Any(b => Repeats(b, pack)))
                Add(issues, RulesIssueSeverity.Warning, pack.Id, pack.Name, "The last stage is set but no block repeats");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            int n = 0;
            foreach (var v in pack.Victory ?? new())
            {
                n++;
                string who = $"Victory condition {n}";
                string eid = string.IsNullOrEmpty(v.Id) ? pack.Id : v.Id;
                string ename = string.IsNullOrEmpty(v.Id) ? pack.Name : v.Id;
                void Err(string m) => Add(issues, RulesIssueSeverity.Error, eid, ename, m);
                if (string.IsNullOrWhiteSpace(v.Id)) Err($"{who}: has no id");
                else if (!seen.Add(v.Id)) Err($"{who}: id \"{v.Id}\" is used twice");
                if (string.IsNullOrWhiteSpace(v.Condition)) Err($"{who}: has no condition");
                else CheckConditionExpr(pack, v.Condition, who, Err, null, allowHolder: true);   // B22 #107
                if (!string.IsNullOrEmpty(v.SideId) && pack.ById<SideDef>(v.SideId!) is null)
                    Err($"{who}: side \"{v.SideId}\" does not exist");
                foreach (var pid in (v.PhaseIds ?? new()).Distinct(StringComparer.Ordinal))
                    if (pack.ById<PhaseDef>(pid) is null) Err($"{who}: phase \"{pid}\" does not exist");
            }
        });
    }

    /// <summary>Functions a schedule row's counter filter may not call (a row is not run in a formula, has no row key, and must not roll).</summary>
    private static readonly string[] ScheduleForbiddenFunctions = { "runs", "row", "dice" };

    private static void CheckSchedule(RulesPack pack, List<RulesIssue> issues, IReadOnlyCollection<string>? knownMapIds)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int n = 0;
        foreach (var row in pack.Schedule ?? new())
        {
            int no = ++n;
            string eid = string.IsNullOrEmpty(row.Id) ? pack.Id : row.Id;
            string ename = string.IsNullOrEmpty(row.Id) ? pack.Name : row.Id;
            Guarded(issues, eid, ename, () =>
            {
                string who = $"Schedule row {no}";
                void Err(string m) => Add(issues, RulesIssueSeverity.Error, eid, ename, m);
                void Warn(string m) => Add(issues, RulesIssueSeverity.Warning, eid, ename, m);
                if (string.IsNullOrWhiteSpace(row.Id)) Err($"{who}: has no id");
                else if (!seen.Add(row.Id)) Err($"{who}: id \"{row.Id}\" is used twice");
                if (row.Turn < 1) Err($"{who}: turn must be at least 1");
                if (row.Stage is < 1) Err($"{who}: stage must be at least 1");
                if (string.IsNullOrEmpty(row.PhaseId)) Err($"{who}: has no phase");
                else if (pack.ById<PhaseDef>(row.PhaseId) is not { } phase) Err($"{who}: phase \"{row.PhaseId}\" does not exist");
                else if (row.Stage != null && !pack.Blocks.Any(b => InBlock(pack, b, row.PhaseId)))
                    Warn($"{who}: has a stage, but phase \"{phase.Name}\" is not in a block");

                if (string.IsNullOrWhiteSpace(row.Piece)) Err($"{who}: has no counter filter");
                else if (ParseProblem(row.Piece) is { } pe) Err($"{who}: counters {pe}");
                else
                {
                    var ast = Parser.Parse(row.Piece);
                    foreach (var fn in ScheduleForbiddenFunctions.Where(f => ExprFacts.CallsFunction(ast, f)))
                        Err($"{who}: counters {fn}() is not available in a schedule row");
                    foreach (var u in FilterRefProblems(row.Piece, pack))
                        if (u != RowOutsideFilterTail && !u.StartsWith("runs()", StringComparison.Ordinal)) Err($"{who}: counters {u}");
                }

                if (row.Action != ScheduleAction.Leave && string.IsNullOrEmpty(row.ZoneMapId)) Err($"{who}: needs a zone map to arrive from");
                if (!string.IsNullOrEmpty(row.ZoneMapId) && (_module is { } zm ? MapRefs.Find(zm.Maps, row.ZoneMapId) is null : knownMapIds != null && !knownMapIds.Contains(row.ZoneMapId!.Trim())))
                    Err($"{who}: zone map \"{row.ZoneMapId}\" was not found in the module");
                var runs = row.RunFormulaIds();
                foreach (var fid in runs.Distinct(StringComparer.Ordinal))
                    if (pack.ById<FormulaDef>(fid) is null) Err($"{who}: formula \"{fid}\" does not exist");
                if (!string.IsNullOrEmpty(row.FormulaId) && row.FormulaIds is { Count: > 0 } && row.FormulaIds.Any(x => !string.IsNullOrWhiteSpace(x)))
                    Err($"{who}: has both a formula and a formula list; the list is used");
                if (row.Action == ScheduleAction.Leave && string.IsNullOrEmpty(row.ZoneMapId) && runs.Count > 0)
                    Err($"{who}: deletes its counters, so it cannot run a formula on them; give it a zone map");
                if (!string.IsNullOrEmpty(row.CheckFormulaId))
                {
                    if (row.Action != ScheduleAction.Leave) Err($"{who}: only a Leave row can have a check formula");
                    if (pack.ById<FormulaDef>(row.CheckFormulaId!) is not { } check) Err($"{who}: check formula \"{row.CheckFormulaId}\" does not exist");
                    else if (string.IsNullOrWhiteSpace(check.Precondition))
                        Warn($"{who}: check formula \"{check.Name}\" has no precondition, so it never refuses a counter");
                    else if (CheckReadsHidden(pack, check))
                        Warn($"{who}: check formula \"{check.Name}\" reads a value some side cannot see; whether a counter leaves shows every player the check's result");
                }
                if (pack.LastTurn is { } last && row.Turn > last) Warn($"{who}: comes after the last turn");
            });
        }
    }

    /// <summary>
    /// B18 review M4: true when a Leave row's check formula may decide on a value some side cannot see, in a pack with two or more sides: its
    /// precondition reads one directly (as <see cref="FilterMayReadHidden"/>), or a binding reads a property that is not Public, or an aggregate
    /// reads hidden data. Whether the counter leaves is public, so that is a one-bit exposure of the value (a warning, not an error).
    /// </summary>
    private static bool CheckReadsHidden(RulesPack pack, FormulaDef check)
    {
        if (SideFacts.Groups(pack) < 2) return false;
        if (!string.IsNullOrWhiteSpace(check.Precondition) && FilterMayReadHidden(pack, check.Precondition)) return true;
        foreach (var b in check.Bindings ?? new List<VariableBinding>())
            if (b != null && !string.IsNullOrWhiteSpace(b.Property) && pack.PropertyByName(b.Property) is var named
                && (named ?? pack.Properties.FirstOrDefault(p => p != null && p.Id == b.Property)) is { } prop && !PropertyFacts.IsPublic(pack, prop))
                return true;
        return FormulaVariables.AggregateReadsHidden(pack, check, false);
    }

    private static bool InBlock(RulesPack pack, PhaseBlock b, string phaseId)
    {
        int lo = pack.Phases.FindIndex(p => p.Id == b.FirstPhaseId), hi = pack.Phases.FindIndex(p => p.Id == b.LastPhaseId);
        int at = pack.Phases.FindIndex(p => p.Id == phaseId);
        return lo >= 0 && hi >= lo && at >= lo && at <= hi;
    }

    private static void Add(List<RulesIssue> l, RulesIssueSeverity s, string id, string name, string msg) =>
        l.Add(new RulesIssue(msg.EndsWith(PrivateBeforeSideMarker, StringComparison.Ordinal) ? RulesIssueSeverity.Warning : s, id, name, msg));   // B11: AggregateHints reach every site through its Err

    /// <summary>
    /// True when a rule ref's document looks like a path on someone's computer (a drive like <c>C:</c>, a UNC or rooted path):
    /// rule refs name a module document or <c>scan:{file name}</c>, never a local path (the pack is shared with other players).
    /// </summary>
    public static bool IsLocalPath(string? entry)
    {
        if (string.IsNullOrEmpty(entry)) return false;
        var e = entry.Trim();
        if (e.Length >= 2 && char.IsAsciiLetter(e[0]) && e[1] == ':') return true;   // C:\…, C:/…, C:file
        if (e.StartsWith('\\') || e.StartsWith('/')) return true;                     // \\server\share, \x, /x
        try { return Path.IsPathRooted(e); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Rule refs whose document is a local path: an error on every item that uses them (or on the ref itself when none does).</summary>
    private static void CheckRuleRefPaths(RulesPack pack, List<RulesIssue> issues)
    {
        foreach (var r in pack.RuleRefs)
        {
            if (!IsLocalPath(r.DocumentEntry)) continue;
            string file;
            try { file = Path.GetFileName(r.DocumentEntry.Replace('\\', '/').TrimEnd('/')); }
            catch (ArgumentException) { file = ""; }
            var msg = $"rule reference points to a file on this computer (\"{file}\"); link it again to a module document or an opened scan";
            var users = pack.Formulas.Where(f => f.RuleRefId == r.Id).Select(f => (f.Id, f.Name, Who: $"Formula \"{f.Name}\""))
                .Concat(pack.Tables.Where(t => t.RuleRefId == r.Id).Select(t => (t.Id, t.Name, Who: $"Table \"{t.Name}\"")))
                .Concat(pack.Phases.Where(p => p.RuleRefId == r.Id).Select(p => (p.Id, p.Name, Who: $"Phase \"{p.Name}\"")))
                .Concat(pack.Properties.Where(p => p.RuleRefId == r.Id).Select(p => (p.Id, p.Name, Who: $"Property \"{p.Name}\"")))
                .Concat(pack.Holders.Where(h => h.RuleRefId == r.Id).Select(h => (h.Id, h.Name, Who: $"Holder \"{h.Name}\"")))
                .Concat(pack.Alerts.Where(a => a.RuleRefId == r.Id).Select(a => (a.Id, a.Name, Who: $"Alert \"{a.Name}\"")))
                .Concat(pack.Phases.SelectMany(p => p.Warnings.Select((w, i) => (p, w, i)).Where(x => x.w.RuleRefId == r.Id)
                    .Select(x => (x.p.Id, x.p.Name, Who: $"Phase \"{x.p.Name}\": warning {x.i + 1}"))))
                .Concat(pack.Phases.SelectMany(p => p.Checklist.Select((c, i) => (p, c, i)).Where(x => x.c?.RuleRefId == r.Id)
                    .Select(x => (x.p.Id, x.p.Name, Who: $"Phase \"{x.p.Name}\": checklist item {x.i + 1}"))))
                .ToList();
            if (users.Count == 0) Add(issues, RulesIssueSeverity.Error, r.Id, r.Label, $"Rule reference \"{r.Label}\": {msg}");
            foreach (var u in users) Add(issues, RulesIssueSeverity.Error, u.Id, u.Name, $"{u.Who}: {msg}");
        }
    }

    private static string? ParseProblem(string text)
    {
        try { Parser.Parse(text); return null; }
        catch (ParseError e) { return e.Message; }
    }

    private static void Duplicates(IEnumerable<(string Id, string Name)> items, string kind, List<RulesIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in items)
            if (!seen.Add(name ?? ""))
                Add(issues, RulesIssueSeverity.Error, id, name ?? "", $"{kind} \"{name}\": another {kind.ToLowerInvariant()} already has this name");
    }

    // ---- tables ----

    private static void CheckTable(RulesPack pack, TableDef t, List<RulesIssue> issues)
    {
        string who = $"Table \"{t.Name}\"";
        CheckKeys(t.RowKeys, "row", who, t, issues);
        if (t.Kind == TableKind.TwoD) CheckKeys(t.ColumnKeys, "column", who, t, issues);
        if (!string.IsNullOrEmpty(t.RuleRefId) && pack.ById<RuleRef>(t.RuleRefId) is null)
            Add(issues, RulesIssueSeverity.Error, t.Id, t.Name, $"{who}: rule reference \"{t.RuleRefId}\" does not exist");
    }

    private static void CheckKeys(List<string> keys, string axis, string who, TableDef t, List<RulesIssue> issues)
    {
        var parsed = new List<(string Raw, TableKey Key)>();
        foreach (var raw in keys)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                Add(issues, RulesIssueSeverity.Error, t.Id, t.Name, $"{who}: a {axis} key is empty");
                continue;
            }
            parsed.Add((raw, TableLookup.ParseKey(raw)));
        }
        for (int i = 0; i < parsed.Count; i++)
            for (int j = i + 1; j < parsed.Count; j++)
            {
                var a = parsed[i].Key; var b = parsed[j].Key;
                if (a.Kind == TableKeyKind.Text || b.Kind == TableKeyKind.Text) continue;
                if (a.Lo <= b.Hi && b.Lo <= a.Hi)
                    Add(issues, RulesIssueSeverity.Warning, t.Id, t.Name,
                        $"{who}: {axis} keys \"{parsed[i].Raw}\" and \"{parsed[j].Raw}\" overlap");
            }
    }

    // ---- formulas ----

    private static void CheckFormula(RulesPack pack, FormulaDef f, List<RulesIssue> issues, IReadOnlyCollection<string>? knownMapIds = null, IReadOnlyCollection<string>? knownSlots = null)
    {
        string who = $"Formula \"{f.Name}\"";
        void Err(string m) => Add(issues, RulesIssueSeverity.Error, f.Id, f.Name, $"{who}: {m}");
        void Warn(string m) => Add(issues, RulesIssueSeverity.Warning, f.Id, f.Name, $"{who}: {m}");

        foreach (var id in (f.Phases ?? new()).Distinct(StringComparer.Ordinal))
            if (pack.ById<PhaseDef>(id) is null) Err($"phase list names unknown phase \"{id}\"");

        AstExpr? ast = null;
        try { ast = Parser.Parse(f.Text ?? ""); }
        catch (ParseError e) { Err($"{e.Message}"); }

        if (ast is not null)
        {
            CheckLookups(ast, pack, Once(Err), f);
        }

        if (!string.IsNullOrWhiteSpace(f.AppliesTo))
        {
            if (ParseProblem(f.AppliesTo!) is { } ape) Err($"applies-to {ape}");
            else foreach (var u in FilterRefProblems(f.AppliesTo!, pack)) Err($"applies-to {u}");
        }
        // B17 #95: an explicit menu attachment with nothing to limit it reaches every counter (markers, terrain...)
        if (f.OnCounterMenu && string.IsNullOrWhiteSpace(f.AppliesTo)) Warn("is offered on every counter's menu; give it an applies-to");
        CheckSealedAsk(pack, f, Err, Warn);   // B22 #108
        if (!string.IsNullOrEmpty(f.RuleRefId) && pack.ById<RuleRef>(f.RuleRefId) is null)
            Err($"rule reference \"{f.RuleRefId}\" does not exist");

        var bindingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in f.Bindings)
        {
            if (!bindingNames.Add(b.Variable)) Err($"variable \"{b.Variable}\" is bound more than once");
            CheckBinding(pack, f, b, Err);
            if (!string.IsNullOrWhiteSpace(b.ChoicesFilter))
            {
                if (string.IsNullOrWhiteSpace(b.ChoicesTable)) Warn($"variable \"{b.Variable}\" has a choices filter but no choices table");
                if (ParseProblem(b.ChoicesFilter!) is { } cfe) Err($"variable \"{b.Variable}\" choices filter {cfe}");
                else
                {
                    foreach (var u in FilterRefProblems(b.ChoicesFilter!, pack, allowRow: true)) Err($"variable \"{b.Variable}\" choices filter {u}");
                    if (b.Kind == BindingKind.Input && FilterMayReadHidden(pack, b.ChoicesFilter!))
                        Warn($"variable \"{b.Variable}\": its choices filter reads values another side may not see; each player chooses from what they can see");
                }
            }
            if (b.Kind == BindingKind.Piece && !string.IsNullOrWhiteSpace(b.PieceFilter) && FilterMayReadHidden(pack, b.PieceFilter!))
                Warn($"variable \"{b.Variable}\": its piece filter reads values another side may not see; each player picks from what they can see");
            // B9 #55: a draw is not a pick; its pool is read on the whole game and masked by the same filter test the masking uses.
            if (b.Kind == BindingKind.Draw && !string.IsNullOrWhiteSpace(b.PieceFilter) && SideFacts.Groups(pack) >= 2
                && ParseProblem(b.PieceFilter!) is null && FormulaVariables.FilterMayHide(pack, b.PieceFilter))
                Warn($"variable \"{b.Variable}\": its draw filter reads values another side may not see; the draw is made from every matching counter, and players who cannot see those values see it masked");
            if (b.SameHex && b.Kind is not (BindingKind.Piece or BindingKind.Draw)) Warn($"variable \"{b.Variable}\" has \"same hex\" but is not a Piece binding");
            CheckHolderChoices(pack, b, Err, Warn);
            if (!string.IsNullOrWhiteSpace(b.DrawCount) && b.Kind != BindingKind.Draw) Err($"variable \"{b.Variable}\" has a draw count but is not a Draw binding");
            CheckWeightExpr(pack, b, Err, Warn);
            CheckSamePick(f, b, Err);
            if (b.Kind == BindingKind.Draw)
            {
                string dv = $"variable \"{b.Variable}\"";
                if (string.IsNullOrWhiteSpace(b.DrawCount)) Err($"{dv} draws at random but has no draw count");
                else if (ParseProblem(b.DrawCount!) is null)
                {
                    foreach (var u in FilterRefProblems(b.DrawCount!, pack))
                        if (!f.Bindings.Any(o => u == UnknownPropertyTail(o.Variable) || u.StartsWith($"reads keyed property \"{o.Variable}\"", StringComparison.Ordinal))) Err($"{dv} draw count {u}");
                    if (Parser.Variables(Parser.Parse(b.DrawCount!)).Contains(b.Variable)) Err($"{dv} draw count may not read \"{b.Variable}\"");
                }
                if (!f.Outputs.Any(o => o.Target == OutputTarget.Piece && o.PieceVariable == b.Variable))
                    Warn($"{dv} draws at random but no output acts on the drawn counters");
            }
            if (!string.IsNullOrWhiteSpace(b.AutoValue))
            {
                if (ParseProblem(b.AutoValue!) is { } ae) Err($"variable \"{b.Variable}\" auto value {ae}");
                else
                {
                    CheckLookups(Parser.Parse(b.AutoValue!), pack, Once(Err), f);
                }
            }
        }

        var noBinding = Once(Err);   // one message per name, however many expressions use it
        void CheckBound(AstExpr e)
        {
            foreach (var v in Parser.Variables(e))
                if (!bindingNames.Contains(v)) noBinding($"variable \"{v}\" has no binding");
        }
        // Guards: parsed and checked like the text (lookups, unknown variables); blank means none.
        AstExpr? ParseGuard(string? src, string what, bool allowResult = false)
        {
            if (string.IsNullOrWhiteSpace(src)) return null;
            if (ParseProblem(src!) is { } ge) { Err($"{what} {ge}"); return null; }
            var g = Parser.Parse(src!);
            CheckLookups(g, pack, Once(Err), f, allowResult);
            CheckBound(g);
            return g;
        }
        var pre = ParseGuard(f.Precondition, "precondition");
        if (ParseGuard(f.RunKey, "run key") is { } runKeyAst && ExprFacts.CallsFunction(runKeyAst, "dice"))   // B21 #96
            Err("run key cannot use dice()");   // worked out after the run's dice are drawn: its roll would be shown, pinned and grouped nowhere
        foreach (var b in f.Bindings) ParseGuard(b.When, $"variable \"{b.Variable}\" only-when");
        foreach (var b in f.Bindings.Where(b => b.Kind == BindingKind.Draw)) ParseGuard(b.DrawCount, $"variable \"{b.Variable}\" draw count");
        foreach (var b in f.Bindings.Where(b => b.Kind != BindingKind.Roll && !string.IsNullOrWhiteSpace(b.DiceCountExpr)))
            Warn($"variable \"{b.Variable}\" has a dice count but is not a roll");
        foreach (var b in f.Bindings)
            if (ParseGuard(b.DiceCountExpr, $"variable \"{b.Variable}\" dice count") is { } dc && Parser.Variables(dc).Contains(b.Variable))
                Err($"variable \"{b.Variable}\" dice count cannot use {b.Variable} itself");
        if (pre is not null)
        {
            // Everything the precondition reaches is resolved before it runs, so none of it may roll.
            var reached = FormulaVariables.Reach(f, Parser.Variables(pre));
            foreach (var v in reached)
                if (f.Bindings.Any(b => b.Variable == v && b.Kind == BindingKind.Roll))
                    Err($"the precondition cannot use the roll {v}");
            var reachedSources = new[] { f.Precondition! }.Concat(f.Bindings.Where(b => reached.Contains(b.Variable)).SelectMany(FormulaVariables.Sources));
            if (reachedSources.Any(src => ParseProblem(src) is null && ExprFacts.CallsFunction(Parser.Parse(src), "dice")))
                Err("the precondition cannot use dice()");
        }

        if (ast is not null) CheckBound(ast);
        // Variables used only inside table row/column expressions or auto values also need bindings.
        var used = new HashSet<string>(FormulaVariables.Used(f), StringComparer.Ordinal);
        foreach (var extra in used.Where(u => ast is null || !Parser.Variables(ast).Contains(u)))
            if (!bindingNames.Contains(extra)) noBinding($"variable \"{extra}\" has no binding");
        foreach (var b in f.Bindings)
            if (!used.Contains(b.Variable)) Warn($"variable \"{b.Variable}\" is bound but not used in the formula");

        if (f.GroupRoll && !f.Bindings.Any(b => b.Kind == BindingKind.Roll)
            && !new[] { f.Text }.Concat(f.Bindings.SelectMany(FormulaVariables.Sources)).Concat(FormulaVariables.OutputSources(f))
                    .Any(src => !string.IsNullOrWhiteSpace(src) && ParseProblem(src!) is null && ExprFacts.CallsFunction(Parser.Parse(src!), "dice")))
            Warn("rolls once for the group but has no dice");
        // B19: a skipped secret die is drawn for its group only with a fixed count (its count expression is never worked out when skipped)
        if (f.GroupRoll && f.PrivateRolls)
            foreach (var b in f.Bindings.Where(b => b.Kind == BindingKind.Roll && !string.IsNullOrWhiteSpace(b.When) && !string.IsNullOrWhiteSpace(b.DiceCountExpr)))
                Warn($"roll \"{b.Variable}\" has an \"Only when\" and a count expression; rolled once per group and secret, a unit that skips it cannot keep the group's die, so the number of dice lines other sides see can show which way it went");

        var outputNo = 0;
        var hasPlace = f.Outputs.Any(x => x.Action == OutputAction.Place);
        var placeSeen = false;
        foreach (var o in f.Outputs)
        {
            outputNo++;
            var secondPlace = o.Action == OutputAction.Place && placeSeen;
            if (o.Action == OutputAction.Place) placeSeen = true;
            CheckOutput(pack, f, o, outputNo, Err, knownMapIds, knownSlots, secondPlace, hasPlace);
            CheckHolderVariableOutput(pack, f, o, outputNo, Err, Warn);
            CheckDrawOutput(f, o, outputNo, Err, Warn);
            ParseGuard(o.Expr, $"output {outputNo} value");
            ParseGuard(o.Key, $"output {outputNo} key");
            ParseGuard(o.Key2, $"output {outputNo} second key");
            ParseGuard(o.Margin, $"output {outputNo} margin");
            ParseGuard(o.Stated, $"output {outputNo} stated value");      // B22 #112
            ParseGuard(o.StatedTo, $"output {outputNo} stated window end");
            // B17 #82: an effect's own condition (result() allowed here only)
            if (!string.IsNullOrWhiteSpace(o.When))
            {
                if (o.Action == OutputAction.Write)
                    Err($"output {outputNo} has a condition (When) but writes a value; only Place, Remove, SetLayer, SetMask and Reveal outputs take one");
                ParseGuard(o.When, $"output {outputNo} condition", allowResult: true);
            }
            if (o.Action == OutputAction.Write && o.PropertyChoice is { Count: > 0 })
            {
                if (string.IsNullOrWhiteSpace(o.PropertySelect)) Err($"output {outputNo} has a property list but no \"Pick by\"");
                else ParseGuard(o.PropertySelect, $"output {outputNo} pick-by");
            }
        }
        CheckLayerRefs(f, Once(Err), Once(Warn));
    }

    /// <summary>
    /// B17 #81: every layer a formula names (a SetLayer output's layer, the quoted name of each <c>layer("...")</c> in its expressions and
    /// filters): <c>#0</c> is an error; with the module, a reference no counter of the module has (<see cref="ModuleLayers.Has"/>: name,
    /// description or <c>#N</c>) is a warning.
    /// </summary>
    private static void CheckLayerRefs(FormulaDef f, Action<string> err, Action<string> warn)
    {
        var known = _module is { } m ? ModuleLayers.Of(m) : null;
        bool Zero(string t) => LayerRefs.IsNumber(t, out var n) && n < 1;
        var outputNo = 0;
        foreach (var o in f.Outputs)
        {
            outputNo++;
            if (o.Action != OutputAction.SetLayer || string.IsNullOrWhiteSpace(o.Layer)) continue;
            var t = o.Layer!.Trim();
            if (Zero(t)) err($"output {outputNo}: layer \"{t}\" must be #1 or more");
            else if (known != null && !known.Has(t)) warn($"output {outputNo}: no counter in the module has layer \"{t}\"");
        }
        var texts = new List<string?> { f.Text, f.Precondition, f.AppliesTo };
        foreach (var b in f.Bindings)
        {
            texts.AddRange(FormulaVariables.Sources(b));
            texts.Add(b.PieceFilter);
            texts.Add(b.ChoicesFilter);
            texts.Add(b.WeightExpr);
        }
        texts.AddRange(FormulaVariables.OutputSources(f));
        foreach (var src in texts)
        {
            if (string.IsNullOrWhiteSpace(src) || ParseProblem(src!) is not null) continue;
            foreach (var t in LayerNames(Parser.Parse(src!)))
            {
                if (Zero(t)) err($"layer \"{t}\" must be #1 or more");
                else if (known != null && !known.Has(t)) warn($"layer(\"{t}\"): no counter in the module has layer \"{t}\"");
            }
        }

        static IEnumerable<string> LayerNames(AstExpr e) => e switch
        {
            Unary u => LayerNames(u.Operand),
            Binary b => LayerNames(b.Left).Concat(LayerNames(b.Right)),
            Call { Function: "layer", Args: [TextLit lit] } => new[] { lit.Value.Trim() },
            Call c => c.Args.SelectMany(LayerNames),
            _ => Array.Empty<string>(),
        };
    }

    /// <summary>
    /// B7: true when a choices or piece filter may read a value another side may not see, in a pack with two or more sides: a property that is not
    /// Public (bare name or keyed()), holder() of a value that is not Public of a holder that has a side, or an aggregate over hidden data
    /// (<see cref="FormulaVariables.AggregateCallHidden"/> with <c>piecesMayHide: false</c>). A filter that does not parse reads nothing here (it is reported elsewhere).
    /// </summary>
    private static bool FilterMayReadHidden(RulesPack pack, string filter)
    {
        if (SideFacts.Groups(pack) < 2) return false;
        AstExpr e;
        try { e = Parser.Parse(filter); }
        catch (ParseError) { return false; }
        bool Sided(string? holderName) =>
            holderName != null && pack.HolderByName(holderName) is { } h && ((!string.IsNullOrWhiteSpace(h.SideId) && pack.Sides.Any(s => s.Id == h.SideId)) || !string.IsNullOrWhiteSpace(h.OwnerExpr));
        return Parser.Variables(e).Any(v => pack.PropertyByName(v) is { } p && !PropertyFacts.IsPublic(pack, p))
            || ExprFacts.HolderReads(e).Any(r => Sided(r.Holder) && !PropertyFacts.IsPublic(pack, pack.PropertyByName(r.Property ?? "")))
            // keyed(): an unknown property is reported by FilterRefProblems; a Public value is seen by every side, a sided holder's too (#74a).
            || ExprFacts.KeyedReads(e).Any(k => pack.PropertyByName(k.Property) is { } kp && !PropertyFacts.IsPublic(pack, kp))
            || ExprFacts.AggregateReads(e).Any(a => FormulaVariables.AggregateCallHidden(pack, a.Function, a.Property, a.Filter, false, a.Relation));
    }

    /// <summary>Reports each distinct message once (as <see cref="FilterRefProblems"/> does), so a repeated call is one issue.</summary>
    private static Action<string> Once(Action<string> err)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return m => { if (seen.Add(m)) err(m); };
    }

    /// <param name="allowResult">B17 #82: true only for an effect output's condition, where result() reads the formula's result.</param>
    private static void CheckLookups(AstExpr e, RulesPack pack, Action<string> err, FormulaDef? f = null, bool allowResult = false)
    {
        switch (e)
        {
            case Unary u: CheckLookups(u.Operand, pack, err, f, allowResult); break;
            case Binary b: CheckLookups(b.Left, pack, err, f, allowResult); CheckLookups(b.Right, pack, err, f, allowResult); break;
            case Call c:
                if (c.Function is "lookup" or "lookuprange" && c.Args.Count > 0 && c.Args[0] is VarRef tv && pack.TableByName(tv.Name) is null)
                    err($"no table named \"{tv.Name}\"");
                if (c.Function is "count" or "countpairs" && f is not null && c.Args.Count > 0 && c.Args[0] is VarRef rv)
                {
                    var rb = f.Bindings.FirstOrDefault(b => b.Variable == rv.Name && b.Kind == BindingKind.Roll);
                    if (rb is null) err($"{c.Function}() needs a roll binding, not {rv.Name}");
                    // B16 #87: pairs need an even number of dice; a fixed dice count is known now (an expression only when the formula runs)
                    else if (c.Function == "countpairs" && string.IsNullOrWhiteSpace(rb.DiceCountExpr) && (rb.DiceCount ?? 1) is var dn && dn > 0 && dn % 2 != 0)   // no count: one die, as the run reads it
                        err($"countpairs() needs an even number of dice, but roll {rv.Name} has {dn}");
                }
                if (c.Function == "holder" && c.Args is [VarRef hn, VarRef hp])
                    foreach (var u in HolderCallProblems(hn.Name, hp.Name, pack)) err(u);
                if (c.Function == "runs")
                {
                    foreach (var u in RunsProblems(c, pack)) err(u);
                    break;
                }
                if (c.Function == "row") err(RowOutsideFilterTail);
                if (c.Function == "result" && !allowResult) err(IEvalContext.ResultOutsideWhen);
                if (c.Function == "keyed") foreach (var u in KeyedProblems(c, pack)) err(u);
                if (c.Function == "keyed2") foreach (var u in Keyed2Problems(c, pack)) err(u);
                if (c.Function == "distance") foreach (var u in DistanceProblems(c)) err(u);
                if (c.Function == "concat") foreach (var u in ConcatProblems(c)) err(u);
                if (ExprFacts.IsAggregate(c.Function))
                {
                    foreach (var u in AggregateProblems(c, pack)) err(u);
                    break;
                }
                foreach (var a in c.Args) CheckLookups(a, pack, err, f, allowResult);
                break;
        }
    }

    private static void CheckBinding(RulesPack pack, FormulaDef f, VariableBinding b, Action<string> err)
    {
        string v = $"variable \"{b.Variable}\"";
        CheckKeyedBinding(pack, b, v, err);
        if (!string.IsNullOrWhiteSpace(b.ChoicesTable))
        {
            if (b.Kind != BindingKind.Input) err($"{v} has a choices table but is not an Input");
            else
            {
                if (b.Choices is { Count: > 0 }) err($"{v} has both choices and a choices table");
                if (pack.ById<TableDef>(b.ChoicesTable!) is not { } ct) err($"{v} draws its choices from unknown table \"{b.ChoicesTable}\"");
                else if (ct.RowKeys.Any(k => TableLookup.ParseKey(TableLookup.Normalise(k)).Kind is TableKeyKind.Range or TableKeyKind.AtLeast or TableKeyKind.AtMost))
                    err($"{v} draws its choices from table \"{ct.Name}\", whose row keys are ranges");
            }
        }
        switch (b.Kind)
        {
            case BindingKind.Unit:
                CheckProperty(pack, b.Property, v, err);
                break;
            case BindingKind.Global:
                CheckProperty(pack, b.Property, v, err);
                CheckKept(pack, b.Property, HolderDef.GlobalId, $"{v} reads", err);
                break;
            case BindingKind.Holder:
                CheckProperty(pack, b.Property, v, err);
                if (b.HolderChoices is { Count: > 0 }) { }   // a holder picker: its listed holders are checked by CheckHolderChoices
                else if (b.HolderId != HolderDef.GlobalId && pack.ById<HolderDef>(b.HolderId ?? "") is null)
                    err($"{v} refers to unknown holder \"{b.HolderId}\"");
                else CheckKept(pack, b.Property, b.HolderId!, $"{v} reads", err);
                break;
            case BindingKind.Table:
            {
                var t = pack.ById<TableDef>(b.TableId ?? "");
                if (t is null) err($"{v} refers to unknown table \"{b.TableId}\"");
                if (string.IsNullOrWhiteSpace(b.RowExpr)) err($"{v} needs a row expression");
                else CheckExpr(b.RowExpr!, "row expression", v, err);
                if (t?.Kind == TableKind.TwoD && string.IsNullOrWhiteSpace(b.ColExpr))
                    err($"{v} needs a column expression because table \"{t.Name}\" has two dimensions");
                else if (!string.IsNullOrWhiteSpace(b.ColExpr))
                    CheckExpr(b.ColExpr!, "column expression", v, err);
                break;
            }
            case BindingKind.Piece:
            case BindingKind.Draw:
            {
                if (string.IsNullOrWhiteSpace(b.Property)) { if (b.Kind == BindingKind.Piece) err($"{v} has no property chosen"); }   // a Draw's weight is optional
                else if (pack.ById<PropertyDef>(b.Property!) is not { } pp) err($"{v} reads unknown property \"{b.Property}\"");
                else if (pp.Scope == PropertyScope.Holders) err($"{v} reads holder property \"{pp.Name}\"");
                if (!string.IsNullOrWhiteSpace(b.PieceFilter))
                {
                    try { Parser.Parse(b.PieceFilter!); }
                    catch (ParseError e) { err($"{v} \"which pieces\" filter does not parse: {e.Message}"); }
                }
                break;
            }
            case BindingKind.Input:
                if (b.Min is { } lo && b.Max is { } hi && lo > hi)
                    err($"{v} has a minimum ({lo}) above its maximum ({hi})");
                break;
            case BindingKind.Roll:
                if (b.DiceCount is not { } n || n < 1) err($"{v} needs a dice count of at least 1");
                if (b.DiceSides is not { } s || s < 2) err($"{v} needs dice with at least 2 sides");
                break;
        }
    }

    /// <summary>B16 #80: "same pick as": Piece only; it names another Piece binding of the formula that picks itself; the reader has no
    /// piece filter or "same hex" of its own (its source's are used).</summary>
    private static void CheckSamePick(FormulaDef f, VariableBinding b, Action<string> err)
    {
        if (string.IsNullOrWhiteSpace(b.SamePickAs)) return;
        string v = $"variable \"{b.Variable}\"";
        if (b.Kind != BindingKind.Piece) { err($"{v} has \"same pick as\" but is not a Piece binding"); return; }
        var name = b.SamePickAs!.Trim();
        if (name == b.Variable) { err($"{v} reads its own pick"); return; }
        var src = f.Bindings.FirstOrDefault(x => x != null && x.Variable == name);
        if (src is not { Kind: BindingKind.Piece }) err($"{v} reads the pick of \"{name}\", which is not a Piece binding of this formula");
        else if (!FormulaVariables.PicksPiece(src)) err($"{v} reads the pick of \"{name}\", which reads another pick itself");
        if (!string.IsNullOrWhiteSpace(b.PieceFilter)) err($"{v} reads the pick of \"{name}\"; its own piece filter is not used, remove it");
        if (b.SameHex) err($"{v} reads the pick of \"{name}\"; its own \"same hex\" is not used, clear it");
    }

    /// <summary>B16 #83: a Draw binding's weight expression: Draw only, not with a weight property; it parses, names known properties and
    /// tables (as a unit filter), never calls dice(); with two or more sides one that may read hidden values warns, as a draw filter does.</summary>
    private static void CheckWeightExpr(RulesPack pack, VariableBinding b, Action<string> err, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(b.WeightExpr)) return;
        string v = $"variable \"{b.Variable}\"";
        if (b.Kind != BindingKind.Draw) { err($"{v} has a weight expression but is not a Draw binding"); return; }
        if (!string.IsNullOrWhiteSpace(b.Property)) err($"{v} has a weight property and a weight expression; remove one");
        if (ParseProblem(b.WeightExpr!) is { } pe) { err($"{v} weight expression does not parse: {pe}"); return; }
        foreach (var u in FilterRefProblems(b.WeightExpr!, pack)) err($"{v} weight expression {u}");
        if (ExprFacts.CallsFunction(Parser.Parse(b.WeightExpr!), "dice")) err($"{v} weight expression cannot use dice()");
        if (SideFacts.Groups(pack) >= 2 && FormulaVariables.FilterMayHide(pack, b.WeightExpr))
            warn($"{v}: its draw weight reads values another side may not see; the draw is made from every matching counter, and players who cannot see those values see it masked");
    }

    /// <summary>B9: the holder choices of a binding: Holder bindings only; each listed holder exists, is not Global and keeps the property.</summary>
    private static void CheckHolderChoices(RulesPack pack, VariableBinding b, Action<string> err, Action<string> warn)
    {
        if (b.HolderChoices is not { Count: > 0 } list) return;
        string v = $"variable \"{b.Variable}\"";
        if (b.Kind != BindingKind.Holder) { err($"{v} has holder choices but is not a Holder binding"); return; }
        if (!string.IsNullOrWhiteSpace(b.HolderId)) warn($"{v} has holder choices and a fixed holder; the fixed holder is not used");
        foreach (var id in list.Distinct(StringComparer.Ordinal))
        {
            if (id == HolderDef.GlobalId) { err($"{v} offers the global holder; use a Global binding"); continue; }
            if (pack.ById<HolderDef>(id) is not { } h) { err($"{v} offers unknown holder \"{id}\""); continue; }
            if (pack.ById<PropertyDef>(b.Property ?? "") is { } p && !PropertyFacts.KeptBy(p, id))
                err($"{v}: holder \"{h.Name}\" does not keep property \"{p.Name}\"");
        }
    }

    /// <summary>
    /// B9: an output on a draw's counters runs once per drawn counter, so it may not roll dice() (its value, key, margin or pick-by); and a
    /// SetLayer or SetMask needs the trait on every counter the draw can pick, else a run that draws one is refused. Only a filter that always
    /// reads <c>layer("name")</c> of the output's layer (a missing layer does not match) is known to leave such counters out; no filter can
    /// test for a mask, so a SetMask always warns.
    /// </summary>
    private static void CheckDrawOutput(FormulaDef f, FormulaOutput o, int outputNo, Action<string> err, Action<string> warn)
    {
        if (o.Target != OutputTarget.Piece || string.IsNullOrWhiteSpace(o.PieceVariable)) return;
        if (f.Bindings.FirstOrDefault(b => b.Variable == o.PieceVariable && b.Kind == BindingKind.Draw) is not { } draw) return;
        var own = new List<string?> { o.Expr, o.Key, o.Key2, o.Margin, o.Stated, o.StatedTo, o.When };
        if (o.PropertyChoice is { Count: > 0 }) own.Add(o.PropertySelect);
        if (own.Any(src => !string.IsNullOrWhiteSpace(src) && ParseProblem(src!) is null && ExprFacts.CallsFunction(Parser.Parse(src!), "dice")))
            err($"output {outputNo}: an output on the drawn counters cannot roll dice()");
        const string tail = "; a run that draws one is refused";
        if (o.Action == OutputAction.SetLayer && !string.IsNullOrWhiteSpace(o.Layer) && !FilterNeedsLayer(draw.PieceFilter, o.Layer!.Trim()))
            warn($"output {outputNo}: some counters the draw can pick may have no layer \"{o.Layer!.Trim()}\"{tail}");
        else if (o.Action == OutputAction.SetMask)
            warn($"output {outputNo}: some counters the draw can pick may have no mask{tail}");
    }

    /// <summary>
    /// True when the filter is sure to leave out a counter without the named layer: one of its top-level "and" terms reads
    /// <c>layer("name")</c> (trimmed, case-insensitive) on every evaluation, i.e. not under an "and", "or" or the branches of if(). Conservative:
    /// anything else (blank, unparsable, a short-circuit) is false.
    /// </summary>
    private static bool FilterNeedsLayer(string? filter, string layer)
    {
        if (string.IsNullOrWhiteSpace(filter) || ParseProblem(filter!) is not null) return false;
        static IEnumerable<AstExpr> Terms(AstExpr e) =>
            e is Binary { Op: "and" } b ? Terms(b.Left).Concat(Terms(b.Right)) : new[] { e };
        bool Always(AstExpr e) => e switch
        {
            Binary { Op: "and" or "or" } => false,
            Binary b => Always(b.Left) || Always(b.Right),
            Unary u => Always(u.Operand),
            Call { Function: "layer" } c => c.Args.Count == 1 && c.Args[0] is TextLit t && string.Equals(t.Value.Trim(), layer, StringComparison.OrdinalIgnoreCase),
            Call { Function: "if" } c => c.Args.Count > 0 && Always(c.Args[0]),
            Call c when ExprFacts.IsAggregate(c.Function) => false,   // its filter reads other counters, never the drawn one
            Call c => c.Args.Any(Always),
            _ => false,
        };
        return Terms(Parser.Parse(filter!)).Any(Always);
    }

    /// <summary>B9: an output's Holder variable names a Holder binding with holder choices, needs a Holder target, and every listed holder keeps the written property.</summary>
    private static void CheckHolderVariableOutput(RulesPack pack, FormulaDef f, FormulaOutput o, int outputNo, Action<string> err, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(o.HolderVariable)) return;
        if (o.Target != OutputTarget.Holder) { err($"output {outputNo} names a Holder variable but its target is not Holder"); return; }
        var b = f.Bindings.FirstOrDefault(x => x.Variable == o.HolderVariable && x.Kind == BindingKind.Holder && x.HolderChoices is { Count: > 0 });
        if (b is null) { err($"output {outputNo} names variable \"{o.HolderVariable}\", which is not a Holder binding with holder choices"); return; }
        if (!string.IsNullOrWhiteSpace(o.HolderId)) warn($"output {outputNo} names both a holder and a Holder variable; the holder is not used");
        var props = o.PropertyChoice is { Count: > 0 } ids ? ids : new List<string> { o.Property };
        foreach (var pid in props.Distinct(StringComparer.Ordinal))
        {
            if (pack.ById<PropertyDef>(pid ?? "") is not { } p) continue;
            foreach (var hid in b.HolderChoices!.Distinct(StringComparer.Ordinal))
                if (pack.ById<HolderDef>(hid) is { } h && !PropertyFacts.KeptBy(p, hid))
                    err($"output {outputNo}: holder \"{h.Name}\" chosen by \"{o.HolderVariable}\" does not keep property \"{p.Name}\"");
        }
    }

    /// <summary>An error when the property (by id) exists but the holder does not keep it. Message: "{lead} \"{property}\", which holder \"{holder}\" does not keep".</summary>
    private static void CheckKept(RulesPack pack, string? propertyId, string holderId, string lead, Action<string> err)
    {
        if (pack.ById<PropertyDef>(propertyId ?? "") is { } p && !PropertyFacts.KeptBy(p, holderId))
            err($"{lead} \"{p.Name}\", which holder \"{HolderLabel(pack, holderId)}\" does not keep");
    }

    private static void CheckExpr(string text, string what, string v, Action<string> err)
    {
        try { Parser.Parse(text); }
        catch (ParseError e) { err($"{v} {what}: {e.Message}"); }
    }

    private static void CheckProperty(RulesPack pack, string? name, string v, Action<string> err)
    {
        if (string.IsNullOrWhiteSpace(name)) err($"{v} has no property chosen");
        else if (pack.ById<PropertyDef>(name!) is null) err($"{v} refers to a property that no longer exists");
    }

    private static bool TargetAllowed(OutputAction a, OutputTarget t) => a switch
    {
        OutputAction.Write or OutputAction.Reveal => true,
        OutputAction.Place or OutputAction.Remove => t is OutputTarget.Unit or OutputTarget.Piece,
        _ => t is OutputTarget.Unit or OutputTarget.Piece or OutputTarget.Placed,
    };

    private static void CheckOutput(RulesPack pack, FormulaDef f, FormulaOutput o, int outputNo, Action<string> err,
        IReadOnlyCollection<string>? knownMapIds, IReadOnlyCollection<string>? knownSlots, bool secondPlace, bool formulaPlaces)
    {
        var gone = Once(err);   // one "no longer exists" per output, however many of its ids are gone
        if (o.Target == OutputTarget.Holder && string.IsNullOrWhiteSpace(o.HolderVariable) && o.HolderId != HolderDef.GlobalId && pack.ById<HolderDef>(o.HolderId ?? "") is null)
            err($"output refers to unknown holder \"{o.HolderId}\"");

        if (!TargetAllowed(o.Action, o.Target)) err($"output {outputNo}: {o.Action} cannot target {o.Target}");
        if (o.Target == OutputTarget.Piece)
        {
            if (string.IsNullOrWhiteSpace(o.PieceVariable)) err($"output {outputNo} acts on another piece but names no Piece variable");
            else if (!f.Bindings.Any(b => b.Variable == o.PieceVariable && b.Kind is BindingKind.Piece or BindingKind.Draw))
                err($"output {outputNo} names variable \"{o.PieceVariable}\", which is not a Piece binding");
            else if (o.Action is OutputAction.Place or OutputAction.Reveal && f.Bindings.Any(b => b.Variable == o.PieceVariable && b.Kind == BindingKind.Draw))
                err($"output {outputNo}: {o.Action} cannot act on the counters of draw \"{o.PieceVariable}\"");
        }
        else if (!string.IsNullOrWhiteSpace(o.PieceVariable)) err($"output {outputNo} names a Piece variable but its target is not Piece");

        if (o.Action == OutputAction.Place)
        {
            if (string.IsNullOrWhiteSpace(o.Slot)) err($"output {outputNo} places a piece but names no palette entry");
            else if (knownSlots != null && !knownSlots.Contains(o.Slot!))
                err($"output {outputNo} places palette entry \"{o.Slot}\", which does not exist in the module");
            if (secondPlace) err($"output {outputNo} places a second piece; only one output may place a piece");
        }
        else if (!string.IsNullOrWhiteSpace(o.Slot)) err($"output {outputNo} names a palette entry but does not place a piece");

        if (o.Target == OutputTarget.Placed && o.Action != OutputAction.Reveal)
        {
            if (!formulaPlaces) err($"output {outputNo} writes the placed piece, but no output places one");
            if (o.Action == OutputAction.Write && o.Op != OutputOp.Set) err($"output {outputNo} writes the placed piece, so its operation must be Set");
        }

        if (o.Action == OutputAction.SetLayer)
        {
            if (string.IsNullOrWhiteSpace(o.Layer)) err($"output {outputNo} sets a layer but names none");
        }
        else if (!string.IsNullOrWhiteSpace(o.Layer)) err($"output {outputNo} names a layer but does not set one");

        if (o.Action == OutputAction.Remove)
        {
            if (!string.IsNullOrWhiteSpace(o.ToMapId) && (_module is { } mod ? MapRefs.Find(mod.Maps, o.ToMapId) is null : knownMapIds != null && !knownMapIds.Contains(o.ToMapId!.Trim())))
                err($"output {outputNo} moves the piece to map \"{o.ToMapId}\", which does not exist in the module");
        }
        else if (!string.IsNullOrWhiteSpace(o.ToMapId)) err($"output {outputNo} names a map but does not remove a piece");

        CheckKeyedOutput(pack, o, outputNo, err);

        if (o.Action == OutputAction.Reveal)
        {
            // B22 review I2: a stated value checked against a margin over hidden data would probe it through previews.
            if (!string.IsNullOrWhiteSpace(o.Stated) && !FormulaVariables.StatedMarginSafe(pack, f, o.Margin))
                err($"output {outputNo} states a value, so its margin may read only numbers, typed Inputs, Global values and the counter's own values");
            CheckRevealOutput(pack, o, outputNo, err, gone);
            return;
        }
        if (!string.IsNullOrWhiteSpace(o.Margin)) err($"output {outputNo} has a margin but does not reveal");
        if (!string.IsNullOrWhiteSpace(o.Stated) || !string.IsNullOrWhiteSpace(o.StatedTo)) err($"output {outputNo} states a value but does not reveal");
        if (o.Action != OutputAction.Write)
        {
            if (o.PropertyChoice is { Count: > 0 }) err($"output {outputNo} has a property list but does not write a value");
            return;
        }
        // With a property list the fixed Property is not used; every listed id must suit the target as Property must.
        if (o.PropertyChoice is { Count: > 0 } ids) foreach (var id in ids) CheckOutputProperty(pack, o, id, outputNo, err, gone);
        else CheckOutputProperty(pack, o, o.Property, outputNo, err, gone);
    }

    /// <summary>B7: a Reveal output shows one property value and writes nothing: no value, no property list, no keyed property, not the placed counter; a constant margin is a whole number from 0 to 1000; the property is checked as a Write's is.</summary>
    private static void CheckRevealOutput(RulesPack pack, FormulaOutput o, int outputNo, Action<string> err, Action<string> gone)
    {
        if (o.Target == OutputTarget.Placed) { err($"output {outputNo} cannot reveal a value of the placed counter"); return; }
        if (!string.IsNullOrWhiteSpace(o.Expr)) err($"output {outputNo} reveals a value, so it takes no value expression");
        if (string.IsNullOrWhiteSpace(o.Stated) && !string.IsNullOrWhiteSpace(o.StatedTo)) err($"output {outputNo} has a window end but no stated value");
        if (!string.IsNullOrWhiteSpace(o.Margin) && ParseProblem(o.Margin!) is null && Fold(Parser.Parse(o.Margin!)) is { } m
            && (m.Kind != ValueKind.Number || m.Number != Math.Floor(m.Number) || m.Number < 0 || m.Number > 1000))
            err($"output {outputNo} margin must be a whole number from 0 to 1000");
        if (o.PropertyChoice is { Count: > 0 }) { err($"output {outputNo} reveals one property; a property list cannot be revealed"); return; }
        if (string.IsNullOrWhiteSpace(o.Property)) { err($"output {outputNo} reveals no property"); return; }
        if (pack.ById<PropertyDef>(o.Property) is { } p && KeyedFacts.IsKeyed(p)) { err($"output {outputNo} reveals keyed property \"{p.Name}\"; a reveal shows one value"); return; }
        CheckOutputProperty(pack, o, o.Property, outputNo, err, gone, reveal: true);
    }

    private static void CheckOutputProperty(RulesPack pack, FormulaOutput o, string? id, int outputNo, Action<string> err, Action<string> gone, bool reveal = false)
    {
        var p = pack.ById<PropertyDef>(id ?? "");
        if (p is null) { gone($"output {outputNo} refers to a property that no longer exists"); return; }
        bool onPiece = o.Target is OutputTarget.Unit or OutputTarget.Piece or OutputTarget.Placed;
        bool ok = onPiece
            ? p.Scope is PropertyScope.Pieces or PropertyScope.Both
            : p.Scope is PropertyScope.Holders or PropertyScope.Both;
        if (!reveal && PropertyFacts.IsComputed(p)) { err($"output {outputNo} writes computed property \"{p.Name}\""); return; }
        if (o.Target == OutputTarget.Global) CheckKept(pack, id, HolderDef.GlobalId, $"output {outputNo} writes", err);
        else if (o.Target == OutputTarget.Holder && string.IsNullOrWhiteSpace(o.HolderVariable) && (o.HolderId == HolderDef.GlobalId || pack.ById<HolderDef>(o.HolderId ?? "") is not null))
            CheckKept(pack, id, o.HolderId!, $"output {outputNo} writes", err);
        if (!ok)
            err($"output property \"{p.Name}\" cannot be written to {(o.Target == OutputTarget.Unit ? "a unit" : onPiece ? "a piece" : "a holder")} (its scope is {p.Scope})");
    }
}
