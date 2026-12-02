using System.Text.Json.Serialization;

namespace Quartermaster.Rules;

public enum PropertyScope { Pieces, Holders, Both }

public enum OutlinerAggregate { None, Sum, Min, Average }

/// <summary>Whether every player sees a property's value (Public) or only the players holding the owning side (Private).</summary>
public enum Visibility { Private, Public }

public enum AlertSeverity { Info, Warning, Critical }

public sealed record AlertDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Condition { get; init; } = "";
    public string Message { get; init; } = "";
    public AlertSeverity Severity { get; init; } = AlertSeverity.Warning;
    public string? SideId { get; init; }
    public string? Notes { get; init; }
    /// <summary>Id of the rule reference this alert cites. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RuleRefId { get; init; }
}

/// <summary>What a copy of a counter (the Clone command) gets for a property: the source's current value, or what a new counter starts with.</summary>
public enum CloneValue { Copy, Default }

public sealed record PropertyDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public PropertyScope Scope { get; init; }
    public double Default { get; init; }
    /// <summary>Names a VASSAL property-sheet row to seed from.</summary>
    public string? SheetField { get; init; }
    /// <summary>Optional boolean expression limiting which pieces get the property.</summary>
    public string? AppliesTo { get; init; }
    public string? Notes { get; init; }
    /// <summary>
    /// When set, the property is computed: its value is this expression, evaluated on read (never stored), and its Default and SheetField are ignored.
    /// Omitted from the pack JSON when null or empty.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Expr { get; init; }
    /// <summary>Id of a table whose cell this property replaces for the piece that holds it. Omitted from the pack JSON when null or empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OverridesTable { get; init; }
    /// <summary>Column key of <see cref="OverridesTable"/> (null for a 1-D table). Omitted from the pack JSON when null or empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OverridesColumn { get; init; }
    /// <summary>How the outliner aggregates this property per group.</summary>
    public OutlinerAggregate Outliner { get; init; } = OutlinerAggregate.None;
    /// <summary>New properties are Private; packs of format 1-3 load with every property Public.</summary>
    public Visibility Visibility { get; init; } = Visibility.Private;
    /// <summary>Id of the rule reference this property cites. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RuleRefId { get; init; }
    /// <summary>Id of a one-column table whose row for a value gives the text shown next to it. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Labels { get; init; }
    /// <summary>Ids of the holders that keep this property (a holder property only); null = every holder. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Holders { get; init; }
    /// <summary>What a Clone copy gets for this property. Omitted from the pack JSON when Copy.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CloneValue CloneAs { get; init; } = CloneValue.Copy;
    /// <summary>An expression worked out once for each piece that gets this property and has no sheet value; blank = <see cref="Default"/>. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultExpr { get; init; }
    /// <summary>B17 #97: a condition on the piece (read as a starting value is: no dice(), holder(), runs() or piece sums); the starting value
    /// (sheet value, <see cref="DefaultExpr"/> or <see cref="Default"/>) is stored the first time it holds, at the end of the action that makes
    /// it true (or at the game's start or load). Until then the piece has no stored value. Null = seeded as before. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultWhen { get; init; }
    /// <summary>Ids of the phases that clear this property's values when they begin. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ResetAt { get; init; }
    /// <summary>B15: what a reset at a <see cref="ResetAt"/> phase sets instead of deleting: an expression (a number, or the piece's own values,
    /// globals and tables, as a starting value) worked out on every piece the property applies to, on the state before the reset. A piece
    /// property only; blank = the reset deletes. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResetTo { get; init; }
    /// <summary>
    /// Keeps one value per key instead of one value: <c>table:{table id}</c> (per row key of that table), <c>turn</c> (per turn number; keys of past turns are dropped
    /// when a new turn's phase is entered) or <c>hex</c> (per hex name, kept by the Global holder only: place values). Matched case-insensitively after trimming
    /// (see <see cref="KeyedFacts"/>). Omitted from the pack JSON when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KeyedBy { get; init; }
    /// <summary>
    /// B19 #91: the side that owns a place property (<see cref="KeyedBy"/> <c>hex</c>). A place that is not Public and has an owner is seen by
    /// the players holding that side (and so its allies, whose held set holds it) and hidden from everyone else; a Public place is public
    /// whatever its owner. Null = no owner (a Private place is then seen only in a full view). Omitted from the pack JSON when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaceSideId { get; init; }
}

/// <summary>Marks a map as belonging to one side; other players do not see its pieces.</summary>
public sealed record MapOwner
{
    public string MapId { get; init; } = "";
    public string SideId { get; init; } = "";
}

public sealed record HolderDef
{
    /// <summary>The built-in holder; always exists and is never stored in a pack.</summary>
    public const string GlobalId = "global";
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Notes { get; init; }
    /// <summary>Side that owns this holder's ledger; null = public.</summary>
    public string? SideId { get; init; }
    /// <summary>The holder's owner as play goes on: an expression giving a side's name or id, or a number N for the Nth side (0 = no owner). It may read this holder's and the global holder's Public values. Null = the fixed <see cref="SideId"/> (never ""). Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnerExpr { get; init; }
    /// <summary>Id of the rule reference this holder cites. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RuleRefId { get; init; }
}

public sealed record RuleRef
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string DocumentEntry { get; init; } = "";
    public int Page { get; init; }
}

public sealed record RulesPack
{
    public int Format { get; init; } = 1;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ModuleSha256 { get; init; } = "";
    public List<PropertyDef> Properties { get; init; } = new();
    public List<HolderDef> Holders { get; init; } = new();
    public List<TableDef> Tables { get; init; } = new();
    public List<FormulaDef> Formulas { get; init; } = new();
    public List<RuleRef> RuleRefs { get; init; } = new();
    public List<SideDef> Sides { get; init; } = new();
    public List<PhaseDef> Phases { get; init; } = new();
    public List<PhaseBlock> Blocks { get; init; } = new();
    public List<AlertDef> Alerts { get; init; } = new();
    public List<MapOwner> MapOwners { get; init; } = new();
    /// <summary>Counters arriving, leaving or returning on set turns. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ScheduleRow>? Schedule { get; init; }
    /// <summary>The game ends after this turn. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LastTurn { get; init; }
    /// <summary>The game ends after this stage of the last turn. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LastStage { get; init; }
    /// <summary>Conditions that end the game. Omitted from the pack JSON when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<VictoryCondition>? Victory { get; init; }
    /// <summary>B12 #114: the game ends only after a player confirms it (a victory condition met or the last turn played proposes the end;
    /// Cancel undoes the proposal), so a mistaken end reveals nothing. Omitted from the pack JSON when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ConfirmEnd { get; init; }

    public TableDef? TableByName(string name) => Tables.FirstOrDefault(t => Eq(t.Name, name));
    public PropertyDef? PropertyByName(string name) => Properties.FirstOrDefault(p => Eq(p.Name, name));
    public HolderDef? HolderByName(string name) => Holders.FirstOrDefault(h => Eq(h.Name, name));
    /// <summary>B14: the holder a keyed() holder argument names: the holder of that display name (any case, as <see cref="HolderByName"/>),
    /// else the holder of that exact id. Name first, so a pack written for the bare-name form reads what it always read.</summary>
    public HolderDef? HolderByRef(string nameOrId) => HolderByName(nameOrId) ?? Holders.FirstOrDefault(h => h.Id == nameOrId);

    /// <summary>Finds an entity by exact id. Supported: PropertyDef, HolderDef, TableDef, FormulaDef, RuleRef, SideDef, PhaseDef, AlertDef, ScheduleRow, VictoryCondition.</summary>
    public T? ById<T>(string id) where T : class
    {
        if (typeof(T) == typeof(PropertyDef)) return Properties.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(HolderDef)) return Holders.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(TableDef)) return Tables.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(FormulaDef)) return Formulas.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(RuleRef)) return RuleRefs.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(SideDef)) return Sides.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(PhaseDef)) return Phases.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(AlertDef)) return Alerts.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(ScheduleRow)) return Schedule?.FirstOrDefault(x => x.Id == id) as T;
        if (typeof(T) == typeof(VictoryCondition)) return Victory?.FirstOrDefault(x => x.Id == id) as T;
        return null;
    }

    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
