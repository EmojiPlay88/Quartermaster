using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B22 #106: a choices filter that reads nothing hidden is judged on the full state (no chooser view), with the view's rule for a missing
/// value; a caller's ready view (<see cref="RunRequest.ChooserState"/>) is used instead of a new one. Results equal the view's. Invented data.
/// </summary>
public class B22ChooserViewTests
{
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };

    private static readonly Lazy<ModuleModel> LazyModel = new(() =>
    {
        var xml = System.Text.RegularExpressions.Regex.Replace(FixtureModule.MinimalBuildFile(),
            @"<VASSAL\.build\.module\.map\.boardPicker\.board\.SquareGrid[^>]*/>", "");
        using var fx = new FixtureModule().WithBuildFile(xml).AddImage("board.png", 200, 100).AddSvg("unit.svg");
        using var arch = VmodArchive.Open(fx.Build());
        return ModuleModelBuilder.Build(arch, new DiagnosticLog());
    });

    private static ModuleModel Model => LazyModel.Value;

    private static List<string> Keys(int n) => Enumerable.Range(1, n).Select(i => $"Kind {i:00}").ToList();

    private static RulesPack Pack(string filter, int keys = 6, List<MapOwner>? owners = null, string? blueFilter = null) => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "blue", Name = "Blue", UnitFilter = blueFilter ?? "startsWith(name(), \"Blue\")" },
            new SideDef { Id = "red", Name = "Red", UnitFilter = "startsWith(name(), \"Red\")" },
        },
        MapOwners = owners ?? new(),
        Properties = new()
        {
            new PropertyDef { Id = "grade", Name = "Grade", Scope = PropertyScope.Pieces, Default = 3, Visibility = Visibility.Public },
            new PropertyDef { Id = "secret", Name = "Secret", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Private },
            new PropertyDef { Id = "range", Name = "Range", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, AppliesTo = "startsWith(name(), \"Red\")" },
        },
        Tables = new()
        {
            new TableDef
            {
                Id = "t-kinds", Name = "Kinds", Kind = TableKind.OneD, RowKeys = Keys(keys), ColumnKeys = new() { "Need" },
                Cells = Enumerable.Range(1, keys).Select(i => new List<string> { (i % 5).ToString() }).ToList(),
            },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f-pick", Name = "Pick kind", Text = "lookup(Kinds, K)",
                Bindings = new() { new VariableBinding { Variable = "K", Kind = BindingKind.Input, ChoicesTable = "t-kinds", ChoicesFilter = filter } },
            },
        },
    };

    private static GameState State()
    {
        var s = new GameState();
        s.Pieces["b1"] = new PieceInstance
        {
            Id = "b1", MapId = "Main Map", Pos = new PointD(60, 40), TypeString = PieceTypeParser.EncodeState(new[] { "piece;;;unit.svg;Blue Scout" }),
            TraitStates = new() { "" },
        };
        s.Pieces["r1"] = new PieceInstance
        {
            Id = "r1", MapId = "Main Map", Pos = new PointD(160, 40), TypeString = PieceTypeParser.EncodeState(new[] { "piece;;;unit.svg;Red Guard" }),
            TraitStates = new() { "" },
        };
        s.Ledgers[LedgerKey.Piece("b1")] = new() { ["secret"] = 2 };
        return s;
    }

    private static FormulaTrace Run(RulesPack pack, GameState s, string? typed, IReadOnlySet<string>? sides, GameState? chooser = null) =>
        new FormulaRunner(pack, Model, (n, _) => Enumerable.Repeat(1, n).ToList()).Run(s, new RunRequest("f-pick", "b1",
            typed == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["K"] = typed },
            new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>(), PickSides: sides) { ChooserState = chooser });

    private static string? Reason(FormulaTrace t) => t.Variables.Single(v => v.Variable == "K").MissingReason;

    [Theory]
    [InlineData("lookup(Kinds, row(), \"Need\") <= Grade", false)]
    [InlineData("row() != \"Kind 02\" and startsWith(name(), \"Blue\")", false)]
    [InlineData("lookup(Kinds, row(), \"Need\") <= Secret", true)]        // a Private value
    [InlineData("runs(\"f-pick\") == 0", true)]                             // a view's log is redacted
    [InlineData("holder(Dump, Grade) > 0", true)]
    [InlineData("row() != \"Kind 02\" and Grade >", true)]                 // does not parse: fail closed
    public void Needed_follows_the_filter(string filter, bool needed) =>
        Assert.Equal(needed, ChooserViews.Needed(Pack(filter), Model, filter, Blue));

    [Fact]
    public void Needed_when_pieces_may_hide_or_side_filters_may_hide()
    {
        const string filter = "row() != \"Kind 02\"";
        Assert.False(ChooserViews.Needed(Pack(filter), Model, filter, Blue));
        Assert.True(ChooserViews.Needed(Pack(filter, owners: new() { new MapOwner { MapId = "Main Map", SideId = "red" } }), Model, filter, Blue));
        const string bySide = "side() == \"Blue\"";
        Assert.False(ChooserViews.Needed(Pack(bySide), Model, bySide, Blue));
        Assert.True(ChooserViews.Needed(Pack(bySide, blueFilter: "Secret > 0"), Model, bySide, Blue));
    }

    [Theory]
    [InlineData("lookup(Kinds, row(), \"Need\") <= Grade")]
    [InlineData("row() != \"Kind 02\" and startsWith(name(), \"Blue\")")]
    [InlineData("lookup(Kinds, row(), \"Need\") <= Secret")]
    [InlineData("Range > 0 or row() == \"Kind 03\"")]                       // b1 has no Range (applies to Red only): a missing value
    [InlineData("row() == \"Kind 99\"")]                                     // no choice at all
    public void Results_equal_the_view(string filter)
    {
        var pack = Pack(filter);
        var full = State();
        var view = PlayerView.For(full, pack, Model, Blue);
        foreach (var typed in new[] { "Kind 01", "Kind 02", "Kind 03", "Kind 04", "Kind 06", "Nope", null })
        {
            var shortcut = Run(pack, full, typed, Blue);
            var viaView = Run(pack, full, typed, Blue, chooser: view);
            Assert.Equal(Reason(viaView), Reason(shortcut));
            Assert.Equal(viaView.Result?.Display(), shortcut.Result?.Display());
            Assert.Equal(viaView.Error, shortcut.Error);
        }
    }

    [Fact]
    public void Public_filter_builds_no_view()
    {
        var pack = Pack("lookup(Kinds, row(), \"Need\") <= Grade");
        PieceChoices.ViewBuilds = 0;
        Assert.Null(Reason(Run(pack, State(), "Kind 01", Blue)));
        Assert.Equal(InputChoices.NotOneText, Reason(Run(pack, State(), "Kind 04", Blue)));   // Need 4 > Grade 3
        Assert.Equal(0, PieceChoices.ViewBuilds);
    }

    [Fact]
    public void Given_chooser_state_is_used_and_nothing_is_built()
    {
        var pack = Pack("lookup(Kinds, row(), \"Need\") <= Secret");
        var full = State();
        var view = PlayerView.For(full, pack, Model, Blue);
        PieceChoices.ViewBuilds = 0;
        var t = Run(pack, full, "Kind 04", Blue, chooser: view);
        Assert.Equal(InputChoices.NotOneText, Reason(t));   // Blue's own counter: its Secret (2) is Blue's to see, and Need 4 > 2
        Assert.Equal(0, PieceChoices.ViewBuilds);
        Run(pack, full, "Kind 04", Blue);
        Assert.Equal(1, PieceChoices.ViewBuilds);   // without it, one build for the run
    }

    [Fact]
    public void Eighty_choices_hidden_filter_one_build_per_run()
    {
        var pack = Pack("lookup(Kinds, row(), \"Need\") <= Secret", keys: 80);
        PieceChoices.ViewBuilds = 0;
        Run(pack, State(), "Kind 40", Blue);
        Assert.Equal(1, PieceChoices.ViewBuilds);
    }
}
