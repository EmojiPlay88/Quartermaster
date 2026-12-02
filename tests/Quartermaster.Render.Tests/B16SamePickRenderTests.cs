using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>B16 (wishlist 80): in the formula dialog and the masking rules, a Piece binding reading another binding's pick is one pick, an
/// automatic read-only box and never a typed value. Invented "Rifle" pieces.</summary>
public class B16SamePickRenderTests
{
    private static readonly Lazy<ModuleModel> LazyModel = new(() =>
    {
        using var fx = new FixtureModule().WithBuildFile(FixtureModule.MinimalBuildFile()).AddImage("board.png", 200, 100).AddSvg("unit.svg");
        using var arch = VmodArchive.Open(fx.Build());
        return ModuleModelBuilder.Build(arch, new DiagnosticLog());
    });

    private static RulesPack Pack(Visibility ammo = Visibility.Public) => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "fuel", Name = "Fuel", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Public },
            new PropertyDef { Id = "ammo", Name = "Ammo", Scope = PropertyScope.Pieces, Default = 0, Visibility = ammo },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "fp", Name = "Resupply", Text = "P + A",
                Bindings = new()
                {
                    new VariableBinding { Variable = "P", Kind = BindingKind.Piece, Property = "fuel" },
                    new VariableBinding { Variable = "A", Kind = BindingKind.Piece, Property = "ammo", SamePickAs = "P" },
                },
            },
        },
    };

    private static GameState Rifles()
    {
        var s = new GameState();
        foreach (var (id, fuel, ammo, x) in new[] { ("a1", 1.0, 10.0, 60.0), ("a2", 2.0, 20.0, 160.0) })
        {
            s.Pieces[id] = new PieceInstance { Id = id, TypeString = "piece;;;unit.svg;Rifle " + id, MapId = "Main Map", Pos = new PointD(x, 40), TraitStates = new() { "" } };
            s.Ledgers[LedgerKey.Piece(id)] = new() { ["fuel"] = fuel, ["ammo"] = ammo };
        }
        return s;
    }

    [Fact]
    public void One_pick_box_and_a_read_only_value_box()
    {
        var pack = Pack();
        var s = Rifles();
        var m = new FormulaDialogModel(new FormulaRunner(pack, LazyModel.Value, (n, _) => Enumerable.Repeat(1, n).ToList()), pack.Formulas[0], null);
        var v = m.Evaluate(s);
        var a = v.Boxes.Single(b => b.Variable == "A");
        Assert.False(a.Enabled);
        Assert.Null(a.Choices);
        Assert.Equal("Waiting for P", a.Tooltip);
        Assert.Equal(2, v.Boxes.Single(b => b.Variable == "P").Choices!.Count);
        var label = Quartermaster.Core.PieceChoices.For(s, pack, LazyModel.Value, pack.Formulas[0].Bindings[0], null).Single(c => c.PieceId == "a2").Label;
        m.SetBoxText("P", label);
        v = m.Evaluate(s);
        Assert.Equal("22", v.ResultText);
        Assert.Equal("20", v.Boxes.Single(b => b.Variable == "A").Text);
        var intent = m.Intent(null, false);
        Assert.Equal(label, intent.Typed["P"]);
        Assert.False(intent.Typed.ContainsKey("A"));
    }

    [Fact]
    public void Masking_judges_the_reader_by_its_own_property()
    {
        Assert.Equal(new[] { "A" }, FormulaVariables.PieceBindingsHidden(Pack(Visibility.Private), Pack(Visibility.Private).Formulas[0], false));
        Assert.Empty(FormulaVariables.PieceBindingsHidden(Pack(), Pack().Formulas[0], false));
        Assert.Equal(new[] { "P", "A" }, FormulaVariables.PieceBindingsHidden(Pack(), Pack().Formulas[0], true));
    }

    [Fact]
    public void Used_counts_the_source_of_a_reader()
    {
        var f = Pack().Formulas[0] with { Text = "A" };
        Assert.Contains("P", FormulaVariables.Used(f));
    }
}
