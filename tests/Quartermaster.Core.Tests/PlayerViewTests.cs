using System.Diagnostics;
using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;
using Xunit.Abstractions;

namespace Quartermaster.Core.Tests;

public class PlayerViewTests(ITestOutputHelper output)
{
    private const string Main = "Main Map";
    private const string RedHq = "Red HQ";
    private const string HideTrait = "hide;I;Hide it;;;0.3;;false";
    private const string ObsTrait = "obs;M;m.png;Mask it;I;?";
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Both = new HashSet<string> { "red", "blue" };

    private static ModuleModel Model => RunnerFx.Model;

    private static RulesPack Pack() => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "red", Name = "Red", UnitFilter = "marker(\"Side\") == \"Red\"" },
            new SideDef { Id = "blue", Name = "Blue", UnitFilter = "marker(\"Side\") == \"Blue\"" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "fuel", Name = "Fuel", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            new PropertyDef { Id = "morale", Name = "Morale", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            // Private (B7 #74a): a Public value of the red depot would be every player's; these tests pin what a sided holder hides
            new PropertyDef { Id = "supply", Name = "Supply", Scope = PropertyScope.Holders, Visibility = Visibility.Private },
        },
        Holders = new()
        {
            new HolderDef { Id = "reddepot", Name = "Red Depot", SideId = "red" },
            new HolderDef { Id = "pool", Name = "Pool" },
        },
        MapOwners = new() { new MapOwner { MapId = RedHq, SideId = "red" } },
        Phases = new()
        {
            new PhaseDef { Id = "rm", Name = "Red Movement", SideId = "red" },
            new PhaseDef { Id = "bm", Name = "Blue Movement", SideId = "blue" },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f-secret", Name = "Secret Attack", Text = "R", PrivateRolls = true,
                Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 10000 } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "fuel", Op = OutputOp.Add } },
            },
            new FormulaDef
            {
                Id = "f-stock", Name = "Secret Stock", Text = "S", PrivateRolls = true,
                Bindings = new() { new VariableBinding { Variable = "S", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 10000 } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Holder, HolderId = "reddepot", Property = "supply", Op = OutputOp.Add } },
            },
            new FormulaDef
            {
                Id = "f-peek", Name = "Secret Peek", Text = "R", PrivateRolls = true,
                Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 10000 } },
            },
            new FormulaDef
            {
                Id = "f-pool", Name = "Pool Roll", Text = "R", PrivateRolls = true,
                Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 10000 } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Holder, HolderId = "pool", Property = "supply", Op = OutputOp.Set } },
            },
            new FormulaDef
            {
                Id = "f-open", Name = "Open Attack", Text = "R", PrivateRolls = false,
                Bindings = new() { new VariableBinding { Variable = "R", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 10000 } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Add } },
            },
        },
    };

    private static string Type(string name, params string[] extra)
    {
        var layers = extra.ToList();
        layers.Add("mark;Side");
        layers.Add("piece;;;unit.svg;" + name);
        return PieceTypeParser.EncodeState(layers);
    }

    private static string State(string side, params string[] extraStates)
    {
        var layers = extraStates.ToList();
        layers.Add(side);
        layers.Add("");
        return PieceTypeParser.EncodeState(layers);
    }

    private static void Add(GameState s, string id, string name, string side, string map = Main, string[]? traits = null, string[]? states = null) =>
        s.Apply(new AddPiece(id, Type(name, traits ?? Array.Empty<string>()), State(side, states ?? Array.Empty<string>()), map,
            new PointD(50, 50), null, $"{name} placed", Who: side + " player"));

    private static GameState NewState()
    {
        var s = new GameState { GameId = "g1" };
        s.Apply(new SetPlayers(new[] { new PlayerDef("p1", "Ann", new[] { "red" }), new PlayerDef("p2", "Bob", new[] { "blue" }) }));
        return s;
    }

    private static void Delta(GameState s, string key, string prop, double before, double after, string? note = null) =>
        s.Apply(new LedgerDelta(key, prop, before, after, "manual", null, null, note, null));

    private static void RunFormula(GameState s, RulesPack pack, string formulaId, string? pieceId, int roll, string? subject, string? sideId = null)
    {
        var runner = new FormulaRunner(pack, Model, (n, sides) => Enumerable.Repeat(roll, n).ToList());
        var t = runner.Run(s, new RunRequest(formulaId, pieceId, new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Error);
        Assert.NotNull(t.Result);
        foreach (var c in runner.Commands(t, null, subject == null ? null : "auto", subject, sideId)) s.Apply(c);
    }

    private static void EnterPhase(GameState s, RulesPack pack, string phaseId)
    {
        var idx = pack.Phases.FindIndex(p => p.Id == phaseId);
        s.Apply(new AdvancePhase(s.Position, new PhasePosition(1, 1, phaseId, idx), "", pack.Phases[idx].Name));
    }

    [Fact]
    public void PrivateRoll_NoOutputs_NotCreditedToNextLine()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        RunFormula(s, pack, "f-peek", "r1", 8461, null);           // FormulaDialog style: no subject, only a RollDice
        Delta(s, LedgerKey.Piece("b1"), "fuel", 0, 3);             // an unrelated Blue line follows
        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.DoesNotContain("8461", Json(blue));
        Assert.Contains(blue.Log, l => l.Text == "Red rolled dice");
        Assert.Contains("8461", Json(PlayerView.For(s, pack, Model, Red)));
    }

    [Fact]
    public void DuplicatePhaseNames_UnitlessRun_Hidden()
    {
        var pack = Pack() with
        {
            Phases = new()
            {
                new PhaseDef { Id = "rm", Name = "Movement", SideId = "red" },
                new PhaseDef { Id = "bm", Name = "Movement", SideId = "blue" },
            },
        };
        var s = NewState();
        EnterPhase(s, pack, "bm");
        RunFormula(s, pack, "f-pool", null, 7243, null);           // unit-less, unstamped: the phase name maps to two sides
        foreach (var held in new[] { Blue, Red })
        {
            var v = PlayerView.For(s, pack, Model, held);
            var json = Json(v);
            Assert.DoesNotContain("7243 ", json);                  // the working line ("7243 → Supply = 7243") and the roll
            Assert.DoesNotContain("= 7243", json);
            Assert.Empty(v.DiceHistory[0].Results);
            Assert.Contains(v.Log, l => l.Text == "Another side rolled dice");
            Assert.Contains(v.Log, l => l.Text == "Another side ledger changed");
            Assert.Equal(7243, Ledger.Get(v, LedgerKey.Holder("pool"), "supply"));   // the value itself stays: the pool has no side
        }
    }

    [Fact]
    public void EmptyHeldSet_HidesEveryPrivateValue()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 4242);
        Delta(s, LedgerKey.Piece("b1"), "fuel", 0, 3131);
        RunFormula(s, pack, "f-secret", "r1", 8461, null);
        var v = PlayerView.For(s, pack, Model, new HashSet<string>());
        var json = Json(v);
        Assert.DoesNotContain("4242", json);
        Assert.DoesNotContain("3131", json);
        Assert.DoesNotContain("8461", json);
    }

    [Fact]
    public void OutOfPhase_UnitlessRun_FollowsSideStamp()
    {
        var pack = Pack();
        var s = NewState();
        EnterPhase(s, pack, "bm");                                 // Blue's phase...
        RunFormula(s, pack, "f-pool", null, 6911, null, "red");    // ...but Red runs a unit-less formula (stamped)
        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.DoesNotContain("= 6911", Json(blue));
        Assert.Empty(blue.DiceHistory[0].Results);
        Assert.Contains(blue.Log, l => l.Text == "Red rolled dice");
        Assert.Contains(blue.Log, l => l.Text == "Red ledger changed");
        Assert.Null(blue.LedgerHistory.Single(e => e.Key == LedgerKey.Holder("pool")).Working);
        var red = PlayerView.For(s, pack, Model, Red);
        Assert.Equal(new[] { 6911 }, red.DiceHistory[0].Results);
        Assert.NotNull(red.LedgerHistory.Single(e => e.Key == LedgerKey.Holder("pool")).Working);
    }

    [Fact]
    public void PlayerView_redacts_aggregate_working()
    {
        // Blue units whose working reads every piece: the sum of the private Fuel (Red's included), a count, and the public Morale.
        FormulaDef F(string id, string name, string text) => new()
        {
            Id = id, Name = name, Text = text,
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Set } },
        };
        var pack = Pack() with
        {
            Formulas = Pack().Formulas.Concat(new[]
            {
                F("f-fuelsum", "Fuel census", "sum(Fuel, \"Fuel >= 0\") + 1"),
                F("f-count", "Unit census", "countof(\"Morale >= 0\") + 1"),
                F("f-moralesum", "Morale census", "sum(Morale, \"Morale >= 0\") + 1"),
            }).ToList(),
        };
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 4242);
        Delta(s, LedgerKey.Piece("b1"), "fuel", 0, 3131);
        foreach (var id in new[] { "f-fuelsum", "f-count", "f-moralesum" }) RunFormula(s, pack, id, "b1", 1, null, "blue");
        Assert.All(s.LedgerHistory.Where(e => e.FormulaId != null), e => Assert.NotNull(e.Working));

        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-fuelsum").Working);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-count").Working);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-moralesum").Working);   // Red's HQ map may hold pieces Blue cannot see
        Assert.DoesNotContain("7373", Json(blue));   // the sum of Fuel (the Morale result is 7374)
        Assert.DoesNotContain(blue.Log, l => l.Text != null && (l.Text.Contains("sum(Fuel") || l.Text.Contains("countof(")));

        // With no owned map and no hide or mask trait in the module, the public Morale sum keeps its working.
        var open = PlayerView.For(s, pack with { MapOwners = new() }, Model, Blue);
        Assert.NotNull(open.LedgerHistory.Single(e => e.FormulaId == "f-moralesum").Working);
        Assert.Null(open.LedgerHistory.Single(e => e.FormulaId == "f-fuelsum").Working);
        Assert.Contains(open.Log, l => l.Text != null && l.Text.Contains("sum(Morale"));

        var both = PlayerView.For(s, pack, Model, Both);
        Assert.NotNull(both.LedgerHistory.Single(e => e.FormulaId == "f-fuelsum").Working);
    }

    /// <summary>The fixture module with a Hideable trait in its prototype "Proto": any piece may be hidden.</summary>
    private static readonly Lazy<ModuleModel> LazyHideModel = new(() =>
    {
        var proto = "+/null/" + PieceTypeParser.EncodeState(new[] { HideTrait, "mark;Side" }) + "/null";
        var xml = FixtureModule.MinimalBuildFile().Replace("+/null/mark;Side/null", proto);
        using var fx = new FixtureModule().WithBuildFile(xml).AddImage("board.png", 200, 100).AddSvg("unit.svg");
        using var arch = VmodArchive.Open(fx.Build());
        return ModuleModelBuilder.Build(arch, new DiagnosticLog());
    });

    [Fact]
    public void PlayerView_public_aggregate_redacted_when_pieces_may_hide()
    {
        // A public sum over the Red HQ map: Blue cannot see that map, so the result would tell it what is there.
        var pack = Pack() with
        {
            MapOwners = new(),
            Formulas = Pack().Formulas.Append(new FormulaDef
            {
                Id = "f-hq", Name = "HQ morale", Text = "sum(Morale, \"map() == \\\"" + RedHq + "\\\"\") + 1",
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Set } },
            }).ToList(),
        };
        var s = NewState();
        Add(s, "r1", "Rifle", "Red", RedHq);
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 4242);
        RunFormula(s, pack, "f-hq", "b1", 1, null, "blue");
        Assert.Contains("4243", s.LedgerHistory.Single(e => e.FormulaId == "f-hq").Working);

        Assert.NotNull(PlayerView.For(s, pack, Model, Blue).LedgerHistory.Single(e => e.FormulaId == "f-hq").Working);   // nothing can hide
        var owned = pack with { MapOwners = new() { new MapOwner { MapId = RedHq, SideId = "red" } } };
        var blue = PlayerView.For(s, owned, Model, Blue);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-hq").Working);
        Assert.DoesNotContain("4242", Json(blue));
        Assert.Null(PlayerView.For(s, pack, LazyHideModel.Value, Blue).LedgerHistory.Single(e => e.FormulaId == "f-hq").Working);
    }

    /// <summary>The pack with one extra computed property and one Blue formula "G * 0 + 1" whose G is bound (Global or Unit) to it.</summary>
    private static RulesPack ComputedBindingPack(PropertyDef computed, BindingKind kind) => Pack() with
    {
        Properties = Pack().Properties.Append(computed).ToList(),
        Formulas = Pack().Formulas.Append(new FormulaDef
        {
            Id = "f-g", Name = "Fuel watch", Text = "G * 0 + 1",
            Bindings = new() { new VariableBinding { Variable = "G", Kind = kind, Property = computed.Id } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Set } },
        }).ToList(),
    };

    [Fact]
    public void PlayerView_hides_working_of_computed_global_over_private()
    {
        // RedFuel is a Public global computed from Red's Private Fuel; a Blue formula binds it as a Global.
        var pack = ComputedBindingPack(new PropertyDef
        {
            Id = "redfuel", Name = "RedFuel", Scope = PropertyScope.Holders, Visibility = Visibility.Public,
            Expr = "sum(Fuel, \"side() == \\\"Red\\\"\")",
        }, BindingKind.Global);
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 4242);
        RunFormula(s, pack, "f-g", "b1", 1, null, "blue");
        Assert.Contains("4242", s.LedgerHistory.Single(e => e.FormulaId == "f-g").Working);

        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-g").Working);
        Assert.DoesNotContain("4242", Json(blue));
    }

    [Fact]
    public void PlayerView_hides_working_of_own_piece_computed_sum()
    {
        // Census is a Public unit property computed from every piece's Private Fuel; Blue binds it on its own unit.
        var pack = ComputedBindingPack(new PropertyDef
        {
            Id = "census", Name = "Census", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "sum(Fuel, \"\")",
        }, BindingKind.Unit);
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 4242);
        RunFormula(s, pack, "f-g", "b1", 1, null, "blue");
        Assert.Contains("4242", s.LedgerHistory.Single(e => e.FormulaId == "f-g").Working);

        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.Null(blue.LedgerHistory.Single(e => e.FormulaId == "f-g").Working);
        Assert.DoesNotContain("4242", Json(blue));
    }

    /// <summary>The pack with "Boost" (Private unless <paramref name="vis"/>) overriding Units/Speed and "Speed watch": T * 0 + 1 with T = Units[name(), Speed].</summary>
    private static RulesPack OverridePack(Visibility vis = Visibility.Private) => Pack() with
    {
        Properties = Pack().Properties.Append(new PropertyDef
            { Id = "boost", Name = "Boost", Scope = PropertyScope.Pieces, Visibility = vis, OverridesTable = "tu", OverridesColumn = "Speed" }).ToList(),
        Tables = new()
        {
            new TableDef
            {
                Id = "tu", Name = "Units", Kind = TableKind.TwoD, RowKeys = new() { "Rifle", "Lancer" }, ColumnKeys = new() { "Speed" },
                Cells = new() { new() { "3" }, new() { "5" } },
            },
        },
        Formulas = Pack().Formulas.Append(new FormulaDef
        {
            Id = "f-sp", Name = "Speed watch", Text = "T * 0 + 1",
            Bindings = new() { new VariableBinding { Variable = "T", Kind = BindingKind.Table, TableId = "tu", RowExpr = "name()", ColExpr = "\"Speed\"" } },
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "morale", Op = OutputOp.Set } },
        }).ToList(),
    };

    [Fact]
    public void PlayerView_redacts_private_override_working()
    {
        // Red's Rifle has a Private Boost of 4242 overriding its printed Speed 3; Blue's Lancer has its own Boost of 77.
        var pack = OverridePack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "boost", 0, 4242);
        Delta(s, LedgerKey.Piece("b1"), "boost", 0, 77);
        RunFormula(s, pack, "f-sp", "r1", 1, null, "red");
        RunFormula(s, pack, "f-sp", "b1", 1, null, "blue");
        Assert.Contains("4242", s.LedgerHistory.Single(e => e.FormulaId == "f-sp" && e.Key == LedgerKey.Piece("r1")).Working);

        var blue = PlayerView.For(s, pack, Model, Blue);
        var redEntry = blue.LedgerHistory.Single(e => e.Source == "formula" && e.Key == LedgerKey.Piece("r1"));
        Assert.Null(redEntry.Working);   // run on Red's piece
        Assert.Equal(LogKind.NoWorking, redEntry.FormulaId);   // B15 #84: its line is redacted, so it names no formula
        Assert.DoesNotContain("4242", Json(blue));
        Assert.Contains("77", blue.LedgerHistory.Single(e => e.FormulaId == "f-sp" && e.Key == LedgerKey.Piece("b1")).Working);   // its own piece
        Assert.Contains("4242", PlayerView.For(s, pack, Model, Red).LedgerHistory.Single(e => e.FormulaId == "f-sp" && e.Key == LedgerKey.Piece("r1")).Working);

        // The host-side view path agrees: in Blue's view the Rifle's Boost is hidden, so the binding is missing (the host calculates).
        var runner = new FormulaRunner(pack, Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(blue, new RunRequest("f-sp", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Result);
        Assert.Equal("Boost of Rifle reads data this player cannot see", t.Variables.Single().MissingReason);
    }

    [Fact]
    public void Private_computed_from_public_missing_on_other_sides_piece_and_holder_in_view()
    {
        // Might is Private, computed from the Public Morale; Stock is a Private holder property a constant.
        var pack = Pack() with
        {
            Properties = Pack().Properties.Concat(new[]
            {
                new PropertyDef { Id = "might", Name = "Might", Scope = PropertyScope.Pieces, Visibility = Visibility.Private, Expr = "Morale * 2" },
                new PropertyDef { Id = "stock", Name = "Stock", Scope = PropertyScope.Holders, Visibility = Visibility.Private, Expr = "7" },
            }).ToList(),
        };
        var might = pack.Properties.Single(p => p.Id == "might");
        var stock = pack.Properties.Single(p => p.Id == "stock");
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 21);
        Delta(s, LedgerKey.Piece("b1"), "morale", 0, 5);

        Assert.Equal(42, PropertyValues.Get(s, pack, Model, LedgerKey.Piece("r1"), might));   // full state
        Assert.Equal(7, PropertyValues.Get(s, pack, Model, LedgerKey.Holder("reddepot"), stock));

        var blue = PlayerView.For(s, pack, Model, Blue);
        var ex = Assert.Throws<EvalError>(() => PropertyValues.Get(blue, pack, Model, LedgerKey.Piece("r1"), might));
        Assert.True(ex.MissingValue);
        Assert.Equal("Might has no value on this piece", ex.Message);
        Assert.Equal(10, PropertyValues.Get(blue, pack, Model, LedgerKey.Piece("b1"), might));   // its own piece
        Assert.False(PieceFilter.Matches("Might > 0", blue.Pieces["r1"], blue, Model, pack));
        var hex = Assert.Throws<EvalError>(() => PropertyValues.Get(blue, pack, Model, LedgerKey.Holder("reddepot"), stock));
        Assert.True(hex.MissingValue);
        Assert.Equal(7, PropertyValues.Get(blue, pack, Model, LedgerKey.Holder("pool"), stock));   // a holder of no side

        var red = PlayerView.For(s, pack, Model, Red);
        Assert.Equal(42, PropertyValues.Get(red, pack, Model, LedgerKey.Piece("r1"), might));
        Assert.Equal(7, PropertyValues.Get(red, pack, Model, LedgerKey.Holder("reddepot"), stock));
    }

    [Fact]
    public void PlayerView_redacts_public_computed_from_private()
    {
        // Range is declared Public but computed from the Private Fuel; Spirit is computed from the Public Morale. Values stored under them
        // (written before the pack made them computed) follow the effective visibility: Range's is Private.
        var pack = Pack() with
        {
            Properties = Pack().Properties.Concat(new[]
            {
                new PropertyDef { Id = "range", Name = "Range", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "Fuel * 2" },
                new PropertyDef { Id = "spirit", Name = "Spirit", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "Morale + 1" },
            }).ToList(),
        };
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 3131);
        Delta(s, LedgerKey.Piece("r1"), "range", 0, 4242);
        Delta(s, LedgerKey.Piece("r1"), "spirit", 0, 5353);

        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.Null(Ledger.Get(blue, LedgerKey.Piece("r1"), "range"));
        Assert.DoesNotContain(blue.LedgerHistory, e => e.PropertyId == "range");
        Assert.DoesNotContain("4242", Json(blue));
        Assert.Equal(5353, Ledger.Get(blue, LedgerKey.Piece("r1"), "spirit"));
        Assert.Equal(4242, Ledger.Get(PlayerView.For(s, pack, Model, Red), LedgerKey.Piece("r1"), "range"));
    }

    [Fact]
    public void StampAndPieceSide_BothMustBeHeld()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        RunFormula(s, pack, "f-peek", "r1", 5317, null, "blue");   // stamped Blue, but on a Red unit
        foreach (var held in new[] { Blue, Red })
        {
            var v = PlayerView.For(s, pack, Model, held);
            Assert.DoesNotContain("5317", Json(v));
            Assert.Empty(v.DiceHistory[0].Results);
        }
        Assert.Contains("5317", Json(PlayerView.For(s, pack, Model, Both)));
    }

    [Fact]
    public void DeletedPiece_LogLinesHidden()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "RedGoneUnit", "Red");
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 2);
        s.Apply(new RemovePiece("r1", "RedGoneUnit removed"));
        var blue = PlayerView.For(s, pack, Model, Blue);
        Assert.DoesNotContain("RedGoneUnit", Json(blue));
        Assert.Contains(blue.Log, l => l.Text == "Another side ledger changed");
    }

    [Fact]
    public void FilterError_Lockdown_WithDiagnostic()
    {
        var pack = Pack();
        var s = Seeded(pack);
        PlayerView.FailForTest = true;
        GameState v;
        try { v = PlayerView.For(s, pack, Model, Blue); }
        finally { PlayerView.FailForTest = false; }
        Assert.Empty(v.Pieces);
        Assert.Empty(v.Ledgers);
        Assert.Empty(v.LedgerHistory);
        Assert.Empty(v.DiceHistory);
        Assert.Empty(v.Pending);
        var line = Assert.Single(v.Log);
        Assert.Equal((LogKind.System, PlayerView.FilterErrorText), (line.Kind, line.Text));
        Assert.Equal("g1", v.GameId);
    }

    [Fact]
    public void Filtered_view_is_marked_and_full_state_is_not()
    {
        var pack = Pack();
        var full = NewState();
        Assert.True(PlayerView.For(full, pack, Model, Red).IsPlayerView);
        Assert.False(PlayerView.For(full, pack, Model, Both).IsPlayerView);
        Assert.False(full.IsPlayerView);
        PlayerView.FailForTest = true;
        try { Assert.True(PlayerView.For(full, pack, Model, Red).IsPlayerView); }
        finally { PlayerView.FailForTest = false; }
    }

    [Fact]
    public void Player_view_flag_is_written_only_when_set()
    {
        var full = NewState();
        Assert.DoesNotContain("\"isPlayerView\"", Json(full));
        var json = Json(PlayerView.For(full, Pack(), Model, Red));
        Assert.Contains("\"isPlayerView\"", json);
        Assert.True(JsonSerializer.Deserialize<GameState>(json, QuartermasterJson.Options)!.IsPlayerView);
    }

    private static string Json(GameState s) => JsonSerializer.Serialize(s, QuartermasterJson.Options);

    [Fact]
    public void AllSidesHeld_ReturnsEqualClone()
    {
        var pack = Pack();
        var s = Seeded(pack);
        var before = Json(s);
        var v = PlayerView.For(s, pack, Model, Both);
        Assert.NotSame(s, v);
        Assert.Equal(before, Json(v));
        Assert.Equal(before, Json(s));
        var noPack = PlayerView.For(s, null, Model, Blue);
        Assert.Equal(before, Json(noPack));
    }

    [Fact]
    public void Ownership_FirstMatchingSide_HolderAndMap()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Add(s, "n1", "Marker", "Neutral");
        Assert.Equal("red", Ownership.SideOfPiece(s.Pieces["r1"], s, pack));
        Assert.Equal("blue", Ownership.SideOfPiece(s.Pieces["b1"], s, pack));
        Assert.Null(Ownership.SideOfPiece(s.Pieces["n1"], s, pack));
        Assert.Equal("red", Ownership.SideOfHolder("reddepot", pack));
        Assert.Null(Ownership.SideOfHolder("pool", pack));
        Assert.Null(Ownership.SideOfHolder("global", pack));
        Assert.Equal("red", Ownership.SideOfMap(RedHq, pack));
        Assert.Null(Ownership.SideOfMap(Main, pack));
        var bulk = Ownership.PieceSides(s, pack);
        Assert.Equal("blue", bulk(s.Pieces["b1"]));
    }

    [Fact]
    public void OwnedMap_PiecesRemovedForOtherSide()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "HqGuard", "Red", RedHq);
        Add(s, "b1", "Lancer", "Blue", RedHq);
        Add(s, "b2", "Scout", "Blue");
        s.MapOrder.AddRange(new[] { Main, RedHq });
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.Equal(new[] { "b2" }, v.Pieces.Keys.ToArray());
        Assert.All(v.Stacks.Values, st => Assert.Equal(Main, st.MapId));
        Assert.DoesNotContain(RedHq, v.MapOrder);
        Assert.DoesNotContain(v.Log, l => l.PieceId == "r1" || l.PieceId == "b1" || l.MapId == RedHq);
        var r = PlayerView.For(s, pack, Model, Red);
        Assert.Equal(3, r.Pieces.Count);
        Assert.Equal(3, s.Pieces.Count);
    }

    [Fact]
    public void PrivateLedger_RemovedForOtherSide_PublicKept()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 0, 77.25);
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 3.5);
        Delta(s, LedgerKey.Piece("b1"), "fuel", 0, 12.75);
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.Null(Ledger.Get(v, LedgerKey.Piece("r1"), "fuel"));
        Assert.Equal(3.5, Ledger.Get(v, LedgerKey.Piece("r1"), "morale"));
        Assert.Equal(12.75, Ledger.Get(v, LedgerKey.Piece("b1"), "fuel"));
        Assert.DoesNotContain(v.LedgerHistory, e => e.Key == LedgerKey.Piece("r1") && e.PropertyId == "fuel");
        Assert.Contains(v.LedgerHistory, e => e.Key == LedgerKey.Piece("r1") && e.PropertyId == "morale");
        Assert.Contains(v.Log, l => l.Text == "Red ledger changed");
        Assert.DoesNotContain(v.Log, l => l.Text.Contains("77.25"));
        Assert.Contains(v.Log, l => l.Text.Contains("12.75"));
        // Red sees its own values.
        Assert.Equal(77.25, Ledger.Get(PlayerView.For(s, pack, Model, Red), LedgerKey.Piece("r1"), "fuel"));
    }

    [Fact]
    public void PrivateHolder_Removed()
    {
        var pack = Pack();
        var s = NewState();
        Delta(s, LedgerKey.Holder("reddepot"), "supply", 0, 640.5);
        Delta(s, LedgerKey.Holder("pool"), "supply", 0, 21.5);
        Delta(s, LedgerKey.Holder("global"), "supply", 0, 9.5);
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.False(v.Ledgers.ContainsKey(LedgerKey.Holder("reddepot")));
        Assert.Equal(21.5, Ledger.Get(v, LedgerKey.Holder("pool"), "supply"));
        Assert.Equal(9.5, Ledger.Get(v, LedgerKey.Holder("global"), "supply"));
        Assert.DoesNotContain(v.LedgerHistory, e => e.Key == LedgerKey.Holder("reddepot"));
        Assert.DoesNotContain(v.Log, l => l.Text.Contains("640.5"));
        Assert.Contains(v.Log, l => l.Text == "Red ledger changed");
    }

    [Fact]
    public void PrivateRolls_ResultsRemoved_LogRedacted()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        RunFormula(s, pack, "f-secret", "r1", 8191, "Rifle");
        RunFormula(s, pack, "f-secret", "b1", 6007, "Lancer");
        RunFormula(s, pack, "f-open", "r1", 4093, "Rifle");
        Assert.Equal(3, s.DiceHistory.Count);

        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.Equal(3, v.DiceHistory.Count);
        Assert.Empty(v.DiceHistory[0].Results);
        Assert.Equal("Red rolled dice", v.DiceHistory[0].Purpose);
        Assert.Equal(new[] { 6007 }, v.DiceHistory[1].Results);
        Assert.Equal(new[] { 4093 }, v.DiceHistory[2].Results);
        var dice = v.Log.Where(l => l.Kind == LogKind.Dice).ToList();
        Assert.Equal("Red rolled dice", dice[0].Text);
        Assert.Contains("6007", dice[1].Text);
        Assert.Contains("4093", dice[2].Text);
        Assert.DoesNotContain("8191", Json(v));

        var r = PlayerView.For(s, pack, Model, Red);
        Assert.Equal(new[] { 8191 }, r.DiceHistory[0].Results);
        Assert.Empty(r.DiceHistory[1].Results);
        Assert.Equal("Blue rolled dice", r.Log.Where(l => l.Kind == LogKind.Dice).ElementAt(1).Text);
    }

    [Fact]
    public void Mask_ShowsMaskedState()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "RedMaskedUnit", "Red", traits: new[] { ObsTrait }, states: new[] { "red" });
        Add(s, "b1", "BlueMaskedUnit", "Blue", traits: new[] { ObsTrait }, states: new[] { "blue" });
        Add(s, "r2", "RedBareUnit", "Red", traits: new[] { ObsTrait }, states: new[] { "null" });
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 2.5);
        var v = PlayerView.For(s, pack, Model, Blue);

        var m = v.Pieces["r1"];
        Assert.Equal("", PieceInfo.Name(m));
        Assert.DoesNotContain("RedMaskedUnit", m.TypeString);
        var type = PieceInfo.TypeOf(m);
        var obsIndex = type.Traits.ToList().FindIndex(t => t is ObscurableDef);
        Assert.True(obsIndex >= 0);
        Assert.True(TraitState.IsObscured((ObscurableDef)type.Traits[obsIndex], m.TraitStates[obsIndex]));
        Assert.Equal(s.Pieces["r1"].Pos, m.Pos);
        Assert.Equal(s.Pieces["r1"].StackId, m.StackId);
        Assert.False(v.Ledgers.ContainsKey(LedgerKey.Piece("r1")));
        Assert.DoesNotContain("RedMaskedUnit", Json(v));

        Assert.Equal("BlueMaskedUnit", PieceInfo.Name(v.Pieces["b1"]));
        Assert.Equal("RedBareUnit", PieceInfo.Name(v.Pieces["r2"]));
        Assert.Equal("RedMaskedUnit", PieceInfo.Name(PlayerView.For(s, pack, Model, Red).Pieces["r1"]));
    }

    [Fact]
    public void Masked_placeholder_does_not_default_public_values()
    {
        var pack = Pack();
        var i = pack.Properties.FindIndex(x => x.Id == "morale");
        pack.Properties[i] = pack.Properties[i] with { Default = 4 };
        var s = NewState();
        Add(s, "r1", "RedMaskedUnit", "Red", traits: new[] { ObsTrait }, states: new[] { "red" });
        Add(s, "b1", "BlueMaskedUnit", "Blue", traits: new[] { ObsTrait }, states: new[] { "blue" });
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.True(PlayerView.IsPlaceholder(v.Pieces["r1"]));
        Assert.False(PlayerView.IsPlaceholder(v.Pieces["b1"]));
        Assert.False(PieceFilter.Matches("Morale == 4", v.Pieces["r1"], v, Model, pack));
        Assert.True(PieceFilter.Matches("Morale == 4", v.Pieces["b1"], v, Model, pack));
        Assert.True(PieceFilter.Matches("Morale == 4", s.Pieces["r1"], s, Model, pack));   // the full state still defaults
    }

    [Fact]
    public void Hide_Removed()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "RedSecretUnit", "Red", traits: new[] { HideTrait }, states: new[] { "red" });
        Add(s, "r2", "RedShownUnit", "Red", traits: new[] { HideTrait }, states: new[] { "null" });
        s.Apply(new MovePieces(new[] { "r2" }, Main, new PointD(50, 50), s.Pieces["r1"].StackId));
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.False(v.Pieces.ContainsKey("r1"));
        Assert.True(v.Pieces.ContainsKey("r2"));
        Assert.All(v.Stacks.Values, st => Assert.DoesNotContain("r1", st.PieceIds));
        Assert.DoesNotContain("RedSecretUnit", Json(v));
        Assert.True(PlayerView.For(s, pack, Model, Red).Pieces.ContainsKey("r1"));
    }

    [Fact]
    public void PendingRuns_FilteredBySide()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Rifle", "Red");
        Add(s, "b1", "Lancer", "Blue");
        s.Apply(new QueueRuns(new[]
        {
            new PendingRun("run1", "f-secret", "Secret Attack", "start",
                new[] { new PendingUnit("r1", "Rifle", null, false), new PendingUnit("b1", "Lancer", null, false) }, false),
            new PendingRun("run2", "f-secret", "Secret Attack", "start", new[] { new PendingUnit("r1", "Rifle", null, false) }, false),
            new PendingRun("run3", "f-secret", "Secret Attack", "start", new[] { new PendingUnit("b1", "Lancer", null, false) }, false),
        }));
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.Equal(new[] { "run1", "run3" }, v.Pending.Select(r => r.Id).ToArray());
        Assert.Equal(new[] { "b1" }, v.Pending[0].Units.Select(u => u.PieceId).ToArray());
        Assert.Equal(3, s.Pending.Count);
        Assert.Equal(2, s.Pending[0].Units.Count);
    }

    [Fact]
    public void PlayerView_LogTextWithHiddenName_Redacted()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "Panzer Lehr", "Red", traits: new[] { HideTrait }, states: new[] { "red" });
        Add(s, "b1", "Lancer", "Blue");
        Add(s, "r2", "Pa", "Red", traits: new[] { HideTrait }, states: new[] { "red" });
        s.Apply(new AddLogLine(LogKind.System, "Spotted panzer lehr near the river"));
        s.Apply(new AddLogLine(LogKind.System, "Panzer Lehrgang is a different word"));
        s.Apply(new AddLogLine(LogKind.System, "Lancer reached the ford"));
        s.Apply(new AddLogLine(LogKind.System, "Papa bear woke up"));
        var v = PlayerView.For(s, pack, Model, Blue);
        var texts = v.Log.Select(l => l.Text).ToList();
        Assert.DoesNotContain(texts, t => t.Contains("panzer lehr near", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texts, t => t.StartsWith("Panzer Lehr placed"));
        Assert.Contains("Panzer Lehrgang is a different word", texts);
        Assert.Contains("Lancer reached the ford", texts);
        Assert.Contains("Papa bear woke up", texts);
    }

    [Fact]
    public void PlayerView_PieceMovesOntoOwnedMap_Disappears()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "RedMover", "Red");
        Delta(s, LedgerKey.Piece("r1"), "morale", 0, 4.5);
        Assert.True(PlayerView.For(s, pack, Model, Blue).Pieces.ContainsKey("r1"));
        s.Apply(new MovePieces(new[] { "r1" }, RedHq, new PointD(10, 10), null, "RedMover moved to HQ"));
        var v = PlayerView.For(s, pack, Model, Blue);
        Assert.False(v.Pieces.ContainsKey("r1"));
        Assert.Empty(v.Stacks);
        Assert.False(v.Ledgers.ContainsKey(LedgerKey.Piece("r1")));
        Assert.DoesNotContain(v.LedgerHistory, e => e.Key == LedgerKey.Piece("r1"));
        Assert.DoesNotContain("RedMover", Json(v));
    }

    /// <summary>A Red-heavy game with secrets everywhere; used by the leak test and the equality test.</summary>
    private static GameState Seeded(RulesPack pack)
    {
        var s = NewState();
        s.Apply(new AdvancePhase(null, new PhasePosition(1, 1, "rm", 0), "", "Red Movement"));
        Add(s, "r1", "RedOpenUnit", "Red");
        Add(s, "r2", "RedMaskedUnit", "Red", traits: new[] { ObsTrait }, states: new[] { "red" });
        Add(s, "r3", "RedSecretUnit", "Red", traits: new[] { HideTrait }, states: new[] { "red" });
        Add(s, "r4", "RedMapUnit", "Red", RedHq);
        Add(s, "b1", "BlueLancer", "Blue");
        s.MapOrder.AddRange(new[] { Main, RedHq });
        s.Apply(new SeedLedger(new[]
        {
            new LedgerSeed(LedgerKey.Piece("r1"), "fuel", 9137.5),
            new LedgerSeed(LedgerKey.Piece("r2"), "morale", 7311.75),
            new LedgerSeed(LedgerKey.Piece("r3"), "morale", 7322.75),
            new LedgerSeed(LedgerKey.Piece("r4"), "morale", 5555.125),
            new LedgerSeed(LedgerKey.Piece("b1"), "fuel", 1234.5),
        }));
        Delta(s, LedgerKey.Holder("reddepot"), "supply", 0, 4242.25, "RedDepotNote");
        Delta(s, LedgerKey.Piece("r1"), "fuel", 9137.5, 9138.5, "RedFuelNote");
        Delta(s, LedgerKey.Piece("r2"), "morale", 7311.75, 7312.75);
        RunFormula(s, pack, "f-secret", "r1", 8191, "RedOpenUnit");
        RunFormula(s, pack, "f-stock", null, 6143, null);
        RunFormula(s, pack, "f-secret", "r2", 7919, "RedMaskedUnit");
        s.Apply(new AddLogLine(LogKind.Calc, "RedOpenUnit: 31337 × 2 = 62674 (auto)"));
        s.Apply(new AddLogLine(LogKind.System, "RedSecretUnit spotted by nobody"));
        s.Apply(new AddLogLine(LogKind.Move, "RedMapUnit regrouped", "r4"));
        s.Apply(new RollDice("RedSecretUnit check", 1, 6, new[] { 3 }));
        s.Apply(new QueueRuns(new[]
        {
            new PendingRun("run1", "f-secret", "Secret Attack", "start", new[]
            {
                new PendingUnit("r1", "RedOpenUnit", null, false), new PendingUnit("r3", "RedSecretUnit", null, false),
                new PendingUnit("b1", "BlueLancer", null, false),
            }, false),
            new PendingRun("run2", "f-secret", "Secret Attack", "start", new[] { new PendingUnit("r2", "RedMaskedUnit", null, false) }, false),
        }));
        return s;
    }

    [Fact]
    public void Leak_SerialisedBlueView_ContainsNoRedPrivateData()
    {
        var pack = Pack();
        var s = Seeded(pack);
        var full = Json(s);
        string[] secrets =
        {
            "9137.5", "9138.5", "17329.5", "8191", "7919", "6143", "4242.25", "10385.25", "7311.75", "7312.75", "7322.75", "5555.125",
            "31337", "62674", "RedMaskedUnit", "RedSecretUnit", "RedMapUnit", "RedDepotNote", "RedFuelNote",
        };
        foreach (var x in secrets) Assert.Contains(x, full);   // the fixture really holds every secret

        var blue = Json(PlayerView.For(s, pack, Model, Blue));
        foreach (var x in secrets) Assert.DoesNotContain(x, blue);
        Assert.Contains("1234.5", blue);                        // Blue's own values survive
        Assert.Contains("BlueLancer", blue);
        Assert.Contains("RedOpenUnit", blue);                   // an unmasked Red unit on a public map is visible
        Assert.Contains("Red rolled dice", blue);
        Assert.Contains("Red ledger changed", blue);
        Assert.DoesNotContain("Another side", blue);            // every redaction was attributed (unit, subject or phase)
        Assert.Equal(full, Json(s));                            // input untouched

        var red = Json(PlayerView.For(s, pack, Model, Red));   // the unit-less private roll (linked by phase) is Red's own
        Assert.Contains("6143", red);
        Assert.Contains("RedSecretUnit", red);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void Perf_1200Pieces()
    {
        var pack = Pack();
        var s = NewState();
        for (var i = 0; i < 1200; i++)
        {
            var side = i % 3 == 0 ? "Red" : i % 3 == 1 ? "Blue" : "Neutral";
            var traits = i % 7 == 0 ? new[] { ObsTrait } : Array.Empty<string>();
            var states = i % 7 == 0 ? new[] { "x" } : Array.Empty<string>();
            Add(s, "p" + i, "Unit " + i, side, i % 5 == 0 ? RedHq : Main, traits, states);
            Delta(s, LedgerKey.Piece("p" + i), "fuel", 0, i);
        }
        PlayerView.For(s, pack, Model, Blue);   // warm-up
        var sw = Stopwatch.StartNew();
        var v = PlayerView.For(s, pack, Model, Blue);
        sw.Stop();
        output.WriteLine($"PlayerView.For, 1200 pieces, 1200 ledger lines: {sw.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.True(v.Pieces.Count < 1200);
        var budgetMs = Environment.GetEnvironmentVariable("CI") == "true" ? 2000 : 500;   // shared CI runners are slower and noisier
        Assert.True(sw.ElapsedMilliseconds < budgetMs, $"took {sw.ElapsedMilliseconds} ms, budget {budgetMs} ms");   // generous: the full suite runs assemblies in parallel
    }
    [Fact]
    public void OwnersNamingADeletedSide_AreIgnored_VisibleToAll()
    {
        var pack = Pack() with
        {
            Holders = new() { new HolderDef { Id = "ghostdepot", Name = "Ghost Depot", SideId = "ghost" } },
            MapOwners = new() { new MapOwner { MapId = RedHq, SideId = "ghost" } },
        };
        Assert.Null(Ownership.SideOfHolder("ghostdepot", pack));
        Assert.Null(Ownership.SideOfMap(RedHq, pack));
        var s = NewState();
        Add(s, "n1", "NeutralUnit", "Neutral", RedHq);
        Delta(s, LedgerKey.Holder("ghostdepot"), "supply", 0, 37);
        foreach (var held in new[] { Red, Blue, new HashSet<string>() })
        {
            var v = PlayerView.For(s, pack, Model, held);
            Assert.Contains("n1", v.Pieces.Keys);
            Assert.Equal(37, Ledger.Get(v, LedgerKey.Holder("ghostdepot"), "supply"));
            Assert.Contains(v.LedgerHistory, e => e.Key == LedgerKey.Holder("ghostdepot"));
            Assert.True(new PieceAccess(s, pack, Model, held).CanSee("n1"));
        }
    }

    [Fact]
    public void PieceAccess_MatchesPlayerView()
    {
        var pack = Pack();
        var s = NewState();
        Add(s, "r1", "RedOpen", "Red");
        Add(s, "r2", "RedHidden", "Red", traits: new[] { HideTrait }, states: new[] { "red" });
        Add(s, "r3", "RedMasked", "Red", traits: new[] { ObsTrait }, states: new[] { "red" });
        Add(s, "r4", "RedAtHq", "Red", RedHq);
        Add(s, "b1", "BlueOpen", "Blue");
        Add(s, "b2", "BlueHidden", "Blue", traits: new[] { HideTrait }, states: new[] { "blue" });
        Add(s, "b3", "BlueMasked", "Blue", traits: new[] { ObsTrait }, states: new[] { "blue" });
        Add(s, "b4", "BlueAtHq", "Blue", RedHq);
        Add(s, "n1", "NeutralOpen", "Neutral");
        var sides = Ownership.PieceSides(s, pack);
        foreach (var held in new[] { Red, Blue, Both, new HashSet<string>() })
        {
            var view = PlayerView.For(s, pack, Model, held);
            var access = new PieceAccess(s, pack, Model, held);
            foreach (var id in s.Pieces.Keys.Append("gone"))
            {
                var seen = view.Pieces.ContainsKey(id);
                Assert.Equal(seen, access.CanSee(id));
                var side = s.Pieces.TryGetValue(id, out var p) ? sides(p) : null;
                Assert.Equal(seen && (side == null || held.Contains(side)), access.CanAct(id));
            }
        }
        PlayerView.FailForTest = true;
        try { Assert.False(new PieceAccess(s, pack, Model, Blue).CanSee("r1")); }   // fails closed, like the view
        finally { PlayerView.FailForTest = false; }
    }
}
