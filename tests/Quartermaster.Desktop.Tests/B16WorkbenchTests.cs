using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Quartermaster.Desktop.Workbench;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Desktop.Tests;

/// <summary>B16: the Workbench columns for a Draw binding's weight expression (#83) and a Piece binding's "same pick as" (#80). Headless,
/// invented Riverland data.</summary>
[Collection("MacFlag")]
public sealed class B16WorkbenchTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b16wb-" + Guid.NewGuid().ToString("N"));
    readonly List<FixtureModule> _fixtures = new();
    readonly List<ModuleSession> _sessions = new();
    readonly List<Window> _windows = new();
    readonly FakeDialogs _dialogs = new();

    public void Dispose()
    {
        foreach (var w in _windows) w.Close();
        Dispatcher.UIThread.RunJobs();
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static void Pump() => Dispatcher.UIThread.RunJobs();

    static void Type(EditGrid g, int row, int col, string text) { g.BeginEdit(row, col, text); g.CommitEdit(); Pump(); }

    static void Pick(EditGrid g, int row, int col, string item)
    {
        g.BeginEdit(row, col);
        ((ComboBox)g.Editor!).SelectedItem = item;
        g.CommitEdit();
        Pump();
    }

    /// <summary>Rows: 0 Shots (Input), 1 Hits (Draw, weight Boats), 2 Foe (Piece, Boats), 3 FoeCrates (Piece, Crates).</summary>
    static FormulaDef Battery() => new()
    {
        Id = "f-battery", Name = "Shore battery", Text = "Shots + Hits + Foe + FoeCrates",
        Bindings = new()
        {
            new() { Variable = "Shots", Kind = BindingKind.Input, Min = 0, Max = 6 },
            new() { Variable = "Hits", Kind = BindingKind.Draw, Property = "p-boats", DrawCount = "Shots" },
            new() { Variable = "Foe", Kind = BindingKind.Piece, Property = "p-boats" },
            new() { Variable = "FoeCrates", Kind = BindingKind.Piece, Property = "p-crates" },
        },
        Outputs = new() { new() { Target = OutputTarget.Piece, PieceVariable = "Hits", Property = "p-boats", Op = OutputOp.Subtract, Expr = "Hits" } },
    };

    ModuleSession Session()
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.NewRules("Invented");
        s.UpdateRules(p => p with
        {
            Properties = new()
            {
                new PropertyDef { Id = "p-boats", Name = "Boats", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
                new PropertyDef { Id = "p-crates", Name = "Crates", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            },
            Formulas = new() { Battery() },
        });
        return s;
    }

    FormulasTab Formulas(ModuleSession s)
    {
        var tab = new FormulasTab(s, _dialogs, _ => null, null);
        var win = new Window { Width = 1600, Height = 900, Content = tab };
        _windows.Add(win);
        win.Show();
        Pump();
        return tab;
    }

    static VariableBinding B(ModuleSession s, string v) => s.Rules!.Formulas.Single().Bindings.Single(b => b.Variable == v);

    [AvaloniaFact]
    public void Weight_column_edits_a_draw_weight_expression()
    {
        var s = Session();
        var tab = Formulas(s);
        var g = tab.Bindings;
        Assert.Equal("Weight", g.HeaderText(12));
        Assert.False(g.IsCellReadOnly(1, 12));   // Draw
        Assert.True(g.IsCellReadOnly(0, 12));    // Input
        Assert.True(g.IsCellReadOnly(2, 12));    // Piece
        Assert.Equal(FormulasTab.WeightHint, g.CellToolTip(1, 12));
        Type(g, 1, 12, "  Crates - 1 ");
        Assert.Equal("Crates - 1", B(s, "Hits").WeightExpr);
        Assert.Null(B(s, "Hits").Property);            // the weight property is cleared
        Assert.Equal("(one each)", g.Cell(1, 2));
        Assert.Equal("Crates - 1", g.Cell(1, 12));
        Type(g, 1, 12, "1 +");                         // a syntax error is refused
        Assert.Equal("Crates - 1", B(s, "Hits").WeightExpr);
        Assert.StartsWith("Weight: ", tab.ErrorLabel);
        Pick(g, 1, 2, "Boats");                        // choosing a weight property clears the expression
        Assert.Equal("p-boats", B(s, "Hits").Property);
        Assert.Null(B(s, "Hits").WeightExpr);
        Type(g, 1, 12, "Crates");
        Pick(g, 1, 1, "Piece");                        // another kind drops it
        Assert.Null(B(s, "Hits").WeightExpr);
    }

    [AvaloniaFact]
    public void Same_pick_as_column_names_another_picking_piece_binding()
    {
        var s = Session();
        s.UpdateRules(p => p with { Formulas = new() { Battery() with { Bindings = Battery().Bindings.Select(b => b.Variable == "FoeCrates" ? b with { PieceFilter = "1 == 1", SameHex = true } : b).ToList() } } });
        var tab = Formulas(s);
        var g = tab.Bindings;
        Assert.Equal("Same pick as", g.HeaderText(13));
        Assert.True(g.IsCellReadOnly(1, 13));    // Draw
        Assert.False(g.IsCellReadOnly(3, 13));   // Piece
        Assert.Equal(FormulasTab.SamePickHint, g.CellToolTip(3, 13));
        Assert.Equal(new[] { "", "Foe" }, g.CellItems(3, 13));
        Pick(g, 3, 13, "Foe");
        var b = B(s, "FoeCrates");
        Assert.Equal("Foe", b.SamePickAs);
        Assert.Null(b.PieceFilter);              // the source's filter and hex are used
        Assert.False(b.SameHex);
        Assert.Equal("Foe", g.Cell(3, 13));
        Assert.True(g.IsCellReadOnly(3, 3));     // no filter of its own
        Assert.True(g.IsCellReadOnly(3, 7));     // no "same hex" of its own
        Assert.Equal(new[] { "" }, g.CellItems(2, 13));   // FoeCrates no longer picks
        Pick(g, 3, 13, "");
        Assert.Null(B(s, "FoeCrates").SamePickAs);
        Pick(g, 3, 13, "Foe");
        Pick(g, 3, 1, "Unit");                   // another kind drops it
        Assert.Null(B(s, "FoeCrates").SamePickAs);
    }
}
