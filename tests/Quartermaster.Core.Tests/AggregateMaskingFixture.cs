using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B11: the invented Riverland fixture of the aggregate masking tests (global constraints of the batch). Sides in pack order: north
/// (Northern League, "NL"), north-boats (Northern Boats, "NB") in Northern Pact; south (Southern Compact, "SC"), south-carts (Southern Carts,
/// "SK") in Southern Pact. Maps: Riverland (public, a grid with locations A1, B2, C3), North Chart (org display, owned by north), South Chart
/// (org display, owned by south). Trucks is Public (Default 0), Reserve Private (Default 1), Tally Private (formula output); holder Depot
/// (north) with Stores (Private). Variants: full, captive (+ NL 9 on South Chart), owned-only (no Obscurable trait in the module, SC 2
/// plain), no-hide (no map owners, no Obscurable).
/// </summary>
public static class AggregateMaskingFixture
{
    public enum Variant { Full, Captive, OwnedOnly, NoHide }

    public const string ObsTrait = "obs;M;m.png;Mask it;I;?";
    public const string P = "side() == \"Northern League\" or side() == \"Northern Boats\"";
    public static readonly IReadOnlySet<string> North = new HashSet<string>(StringComparer.Ordinal) { "north", "north-boats" };
    public static readonly IReadOnlySet<string> South = new HashSet<string>(StringComparer.Ordinal) { "south", "south-carts" };

    private const string GridPrefix = "VASSAL.build.module.map.boardPicker.board.";
    private const string Unit = "piece;;;unit.svg;";
    public static string SendTo(string map) => $"sendto;Go;K;{map};;0;0;;;0;0;1;1;;L;;;;";

    /// <summary>Riverland (square grid, letter columns and numbered rows) and two organisation displays; with <paramref name="obscurable"/>
    /// the prototype carries an Obscurable trait, so the module may mask pieces.</summary>
    private static ModuleModel BuildModel(bool obscurable)
    {
        var xml = FixtureModule.MinimalBuildFile()
            .Replace("mapName=\"Main Map\"", "mapName=\"Riverland\"")
            .Replace("y0=\"25\"/>",
                $"y0=\"25\"><{GridPrefix}mapgrid.SquareGridNumbering first=\"H\" hType=\"A\" vType=\"N\" sep=\"\" hLeading=\"0\" vLeading=\"0\" hOff=\"0\" vOff=\"1\"/></{GridPrefix}SquareGrid>")
            .Replace("</VASSAL.build.GameModule>",
                "<VASSAL.build.module.WidgetMap mapName=\"North Chart\"/><VASSAL.build.module.WidgetMap mapName=\"South Chart\"/></VASSAL.build.GameModule>");
        if (obscurable)
            xml = xml.Replace("+/null/mark;Side/null", "+/null/" + PieceTypeParser.EncodeState(new[] { ObsTrait, "mark;Side" }) + "/null");
        using var fx = new FixtureModule().WithBuildFile(xml).AddImage("board.png", 200, 200).AddSvg("unit.svg");
        using var arch = VmodArchive.Open(fx.Build());
        return ModuleModelBuilder.Build(arch, new DiagnosticLog());
    }

    private static readonly Lazy<ModuleModel> LazyMasking = new(() => BuildModel(true));
    private static readonly Lazy<ModuleModel> LazyPlain = new(() => BuildModel(false));

    public static ModuleModel Model(Variant v) => v is Variant.Full or Variant.Captive ? LazyMasking.Value : LazyPlain.Value;

    /// <summary>The centre of a grid location of Riverland (columns A.., rows 1..; 50 px squares from 25, 25).</summary>
    public static PointD At(string location) => new(25 + 50 * (location[0] - 'A'), 25 + 50 * (location[1] - '1'));

    public static FormulaDef Formula(string id, string name, string text) => new()
    {
        Id = id, Name = name, Text = text,
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "tally", Op = OutputOp.Set } },
    };

    public static RulesPack Pack(Variant v) => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "north", Name = "Northern League", UnitFilter = "startsWith(name(), \"NL\")", AllianceId = "Northern Pact" },
            new SideDef { Id = "north-boats", Name = "Northern Boats", UnitFilter = "startsWith(name(), \"NB\")", AllianceId = "Northern Pact" },
            new SideDef { Id = "south", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"SC\")", AllianceId = "Southern Pact" },
            new SideDef { Id = "south-carts", Name = "Southern Carts", UnitFilter = "startsWith(name(), \"SK\")", AllianceId = "Southern Pact" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "trucks", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Default = 0 },
            new PropertyDef { Id = "reserve", Name = "Reserve", Scope = PropertyScope.Pieces, Visibility = Visibility.Private, Default = 1 },
            new PropertyDef { Id = "tally", Name = "Tally", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            new PropertyDef { Id = "stores", Name = "Stores", Scope = PropertyScope.Holders, Visibility = Visibility.Private },
        },
        Holders = new() { new HolderDef { Id = "depot", Name = "Depot", SideId = "north" } },
        // Addendum 2: a side's alliance number by side name, for packs that test sides through a table
        Tables = new()
        {
            new TableDef
            {
                Id = "t-alliance", Name = "SideAlliance", Kind = TableKind.TwoD,
                RowKeys = new() { "Northern League", "Northern Boats", "Southern Compact", "Southern Carts" }, ColumnKeys = new() { "Alliance" },
                Cells = new() { new() { "1" }, new() { "1" }, new() { "2" }, new() { "2" } },
            },
        },
        MapOwners = v == Variant.NoHide ? new() : new()
        {
            new MapOwner { MapId = "North Chart", SideId = "north" },
            new MapOwner { MapId = "South Chart", SideId = "south" },
        },
        Phases = new() { new PhaseDef { Id = "P", Name = "Supply" } },
        Formulas = new()
        {
            Formula("pact", "Pact trucks", "sum(Trucks, \"" + Esc(P) + "\")"),
            Formula("enemy", "Enemy trucks", "sum(Trucks, \"side() == \\\"Southern Compact\\\"\")"),
            Formula("reserve-check", "Reserve check", "countof(\"Reserve > 4\")"),
            Formula("hex-pact", "Hex pact", "hexsum(Trucks, \"" + Esc(P) + "\")"),
        },
    };

    /// <summary>Escapes a filter text for use inside an expression's string literal.</summary>
    public static string Esc(string filter) => filter.Replace("\\", "\\\\").Replace("\"", "\\\"");

    public static void Add(GameState s, string id, string name, string map, string? hex, double? trucks, double? reserve, params string[] traits) =>
        Add(s, id, name, map, hex, trucks, reserve, traits, traits.Select(_ => "").ToArray());

    public static void Add(GameState s, string id, string name, string map, string? hex, double? trucks, double? reserve, string[] traits, string[] states)
    {
        var layers = traits.Concat(new[] { Unit + name }).ToArray();
        s.Pieces[id] = new PieceInstance
        {
            Id = id, MapId = map, Pos = hex == null ? new PointD(60, 60) : At(hex),
            TraitStates = states.Concat(new[] { "" }).ToList(),
            TypeString = PieceTypeParser.EncodeState(layers),
        };
        var values = new OrderedDictionary<string, double>();
        if (trucks != null) values["trucks"] = trucks.Value;
        if (reserve != null) values["reserve"] = reserve.Value;
        if (values.Count > 0) s.Ledgers[LedgerKey.Piece(id)] = values;
    }

    /// <summary>The fixture's state for a variant (pieces in the table's order; two players: north's pact and south's pact).</summary>
    public static GameState State(Variant v)
    {
        var s = new GameState
        {
            Players = new()
            {
                new PlayerDef("p1", "North player", new[] { "north", "north-boats" }),
                new PlayerDef("p2", "South player", new[] { "south", "south-carts" }),
            },
        };
        Add(s, "nl1", "NL 1", "Riverland", "A1", 3, 5, SendTo("North Chart"));
        Add(s, "nl2", "NL 2", "Riverland", "B2", 2, null);
        Add(s, "nb1", "NB 1", "Riverland", "A1", 4, null);
        Add(s, "nl5", "NL 5", "North Chart", null, 2, 3);
        Add(s, "sc1", "SC 1", "Riverland", "A1", 6, 9);
        if (v is Variant.Full or Variant.Captive) Add(s, "sc2", "SC 2", "Riverland", "B2", 7, null, new[] { ObsTrait }, new[] { "south" });
        else Add(s, "sc2", "SC 2", "Riverland", "B2", 7, null);
        Add(s, "sk1", "SK 1", "South Chart", null, 8, null);
        Add(s, "crate", "Loose crate", "Riverland", "A1", 1, null);
        if (v == Variant.Captive) Add(s, "nl9", "NL 9", "South Chart", null, 10, null);
        return s;
    }

    /// <summary>The call's (function, property, filter) as the evaluator passes it.</summary>
    public static (string Fn, string? Property, string? Filter) Call(string expr)
    {
        var call = Assert.IsType<Call>(Parser.Parse(expr));
        var (property, filter) = ExprFacts.AggregateArgs(call);
        return (call.Function, property, filter);
    }

    /// <summary>The aggregate's value on a state (full or view) as every evaluation context computes it.</summary>
    public static Value Value(GameState s, Variant v, string expr, string? self)
    {
        var (fn, p, f) = Call(expr);
        return PieceAggregates.Evaluate(fn, p, f, self == null ? null : s.Pieces[self], new AggregateFilters(s, Pack(v), Model(v)));
    }
}
