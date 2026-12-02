using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Quartermaster.Desktop.Workbench;
using Quartermaster.Render;
using Quartermaster.Render.Workbench;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Desktop.Tests;

/// <summary>B17: the Workbench editors for an effect output's condition (82), the counter-menu flag (95) and "default when" (97). Headless, invented data.</summary>
[Collection("MacFlag")]
public sealed class B17WorkbenchTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b17wb-" + Guid.NewGuid().ToString("N"));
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

    static void Toggle(EditGrid g, int row, int col)
    {
        g.SelectCell(row, col);
        g.Focus();
        var w = (Window)TopLevel.GetTopLevel(g)!;
        w.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, (Avalonia.Input.PhysicalKey)0, null);
        Pump();
    }

    static void Pick(EditGrid g, int row, int col, string item)
    {
        g.BeginEdit(row, col);
        ((ComboBox)g.Editor!).SelectedItem = item;
        g.CommitEdit();
        Pump();
    }

    static FormulaDef Reveal(OutputAction action = OutputAction.Remove, string? when = null) => new()
    {
        Id = "f-rev", Name = "Show", Text = "a",
        Bindings = new() { new() { Variable = "a", Kind = BindingKind.Input } },
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "p-str", Action = action, When = when } },
    };

    ModuleSession Session(FormulaDef? formula = null, bool phases = false)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.NewRules("Invented");
        var fp = PhaseFixture.Pack("x");
        s.UpdateRules(p => p with
        {
            Properties = new() { new PropertyDef { Id = "p-str", Name = "Strength", Scope = PropertyScope.Both } },
            Sides = fp.Sides,
            Formulas = formula == null ? fp.Formulas : new() { formula },
            Phases = phases ? fp.Phases : p.Phases,
            Blocks = phases ? fp.Blocks : p.Blocks,
        });
        return s;
    }

    T Host<T>(T tab) where T : Control
    {
        var win = new Window { Width = 1100, Height = 800, Content = tab };
        _windows.Add(win);
        win.Show();
        Pump();
        return tab;
    }

    FormulasTab Formulas(ModuleSession s) => Host(new FormulasTab(s, _dialogs, _ => null, null));
    PhasesTab Phases(ModuleSession s) => Host(new PhasesTab(s, _dialogs, _ => null, null));

    static FormulaOutput Out(ModuleSession s, string id = "f-rev") => s.Rules!.Formulas.Single(f => f.Id == id).Outputs[0];

    [AvaloniaFact]
    public void Outputs_key2_column_commits_and_closes_for_other_actions()
    {
        // B21 #89: the second key of a Write to a property keyed by two parts; the last column
        var s = Session(Reveal(OutputAction.Write));
        var tab = Formulas(s);
        Assert.Equal("Key 2", tab.Outputs.HeaderText(16));
        Assert.Equal(FormulasTab.Key2Hint, tab.Outputs.HeaderToolTip(16));
        Assert.False(tab.Outputs.IsCellReadOnly(0, 16));
        Type(tab.Outputs, 0, 16, " \"Barge\" ");
        Assert.Equal("\"Barge\"", Out(s).Key2);
        Assert.Equal("\"Barge\"", tab.Outputs.Cell(0, 16));
        Pick(tab.Outputs, 0, 7, "Remove");   // only a Write takes a key: it is dropped and the cell closes
        Assert.Null(Out(s).Key2);
        Assert.True(tab.Outputs.IsCellReadOnly(0, 16));
    }

    [AvaloniaFact]
    public void Outputs_when_column_commits_and_closes_for_write()
    {
        var s = Session(Reveal());
        var tab = Formulas(s);
        Assert.Equal("When", tab.Outputs.HeaderText(15));
        Assert.Equal(FormulasTab.WhenHint, tab.Outputs.HeaderToolTip(15));
        Assert.False(tab.Outputs.IsCellReadOnly(0, 15));
        Type(tab.Outputs, 0, 15, " result() == 0 ");
        Assert.Equal("result() == 0", Out(s).When);
        Assert.Equal("result() == 0", tab.Outputs.Cell(0, 15));
        Type(tab.Outputs, 0, 15, "  ");
        Assert.Null(Out(s).When);
        Type(tab.Outputs, 0, 15, "a > 1");
        Pick(tab.Outputs, 0, 7, "Write");   // a Write takes no condition: it is dropped and the cell closes
        Assert.Null(Out(s).When);
        Assert.True(tab.Outputs.IsCellReadOnly(0, 15));
    }

    [AvaloniaFact]
    public void On_counter_menus_checkbox_commits()
    {
        var s = Session(Reveal());
        var tab = Formulas(s);
        Assert.Equal("On counter menus", (string)tab.OnMenuCheck.Content!);
        Assert.Equal(FormulasTab.OnMenuTip, ToolTip.GetTip(tab.OnMenuCheck));
        Assert.NotEqual(true, tab.OnMenuCheck.IsChecked);
        tab.OnMenuCheck.IsChecked = true;
        Pump();
        Assert.True(s.Rules!.Formulas.Single(f => f.Id == "f-rev").OnCounterMenu);
        tab.OnMenuCheck.IsChecked = false;
        Pump();
        Assert.False(s.Rules!.Formulas.Single(f => f.Id == "f-rev").OnCounterMenu);
    }

    [AvaloniaFact]
    public void Default_when_column_commits()
    {
        var s = Session(Reveal());
        var tab = Host(new PropertiesTab(s, _dialogs));
        var g = tab.PropertyGrid;
        Assert.Equal(18, PropertiesTab.DefaultWhenColumn);
        Assert.Equal("Default when", g.HeaderText(PropertiesTab.DefaultWhenColumn));
        Assert.Equal(PropertiesTab.DefaultWhenTip, g.HeaderToolTip(PropertiesTab.DefaultWhenColumn));
        Assert.Equal(PropertiesTab.DefaultWhenTip, g.CellToolTip(0, PropertiesTab.DefaultWhenColumn));
        Assert.Equal("", g.Cell(0, PropertiesTab.DefaultWhenColumn));
        Type(g, 0, PropertiesTab.DefaultWhenColumn, " Strength > 1 ");
        Assert.Equal("Strength > 1", s.Rules!.Properties[0].DefaultWhen);
        Type(g, 0, PropertiesTab.DefaultWhenColumn, "1 +");
        Assert.Equal("1 +", s.Rules!.Properties[0].DefaultWhen);   // kept as typed, shown as a problem
        Assert.StartsWith("Default when: ", tab.Status.Text);
        Type(g, 0, PropertiesTab.DefaultWhenColumn, " ");
        Assert.Null(s.Rules!.Properties[0].DefaultWhen);
    }
}
