using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Quartermaster.Desktop.Workbench;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Desktop.Tests;

/// <summary>B19 #91: the Workbench's "Place side" column of the Properties grid. Headless, invented data.</summary>
[Collection("MacFlag")]
public sealed class B19WorkbenchTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b19wb-" + Guid.NewGuid().ToString("N"));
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

    static void Pick(EditGrid g, int row, int col, string item)
    {
        g.BeginEdit(row, col);
        ((ComboBox)g.Editor!).SelectedItem = item;
        g.CommitEdit();
        Pump();
    }

    ModuleSession Session(bool twinNames = false)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.NewRules("Invented");
        var fp = PhaseFixture.Pack("x");
        s.UpdateRules(p => p with
        {
            Properties = new()
            {
                new PropertyDef { Id = "p-snags", Name = "Snags", Scope = PropertyScope.Holders, KeyedBy = "hex", Holders = new() { HolderDef.GlobalId } },
            },
            Sides = twinNames ? fp.Sides.Append(new SideDef { Id = "crimson", Name = "Red", UnitFilter = "false" }).ToList() : fp.Sides,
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

    [AvaloniaFact]
    public void Place_side_column_commits()
    {
        var s = Session();
        var tab = Host(new PropertiesTab(s, _dialogs));
        var g = tab.PropertyGrid;
        Assert.Equal(19, PropertiesTab.PlaceSideColumn);
        Assert.Equal("Place side", g.HeaderText(PropertiesTab.PlaceSideColumn));
        Assert.Equal(PropertiesTab.PlaceSideTip, g.HeaderToolTip(PropertiesTab.PlaceSideColumn));
        Assert.Equal(PropertiesTab.PlaceSideTip, g.CellToolTip(0, PropertiesTab.PlaceSideColumn));
        Assert.Equal("", g.Cell(0, PropertiesTab.PlaceSideColumn));
        Pick(g, 0, PropertiesTab.PlaceSideColumn, "Red");
        Assert.Equal("red", s.Rules!.Properties[0].PlaceSideId);
        Assert.Equal("Red", g.Cell(0, PropertiesTab.PlaceSideColumn));
        Pick(g, 0, PropertiesTab.PlaceSideColumn, "");
        Assert.Null(s.Rules!.Properties[0].PlaceSideId);
    }

    [AvaloniaFact]
    public void Place_side_tells_sides_of_one_name_apart_by_id()
    {
        var s = Session(twinNames: true);
        var tab = Host(new PropertiesTab(s, _dialogs));
        var g = tab.PropertyGrid;
        Pick(g, 0, PropertiesTab.PlaceSideColumn, "Red (crimson)");
        Assert.Equal("crimson", s.Rules!.Properties[0].PlaceSideId);
        Assert.Equal("Red (crimson)", g.Cell(0, PropertiesTab.PlaceSideColumn));
        Pick(g, 0, PropertiesTab.PlaceSideColumn, "Red (red)");
        Assert.Equal("red", s.Rules!.Properties[0].PlaceSideId);
    }
}
