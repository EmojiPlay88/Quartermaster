using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B17 #97: a live session seeds a "default when" property at the end of the action that makes its condition true. Invented data.</summary>
public class B17DefaultWhenSessionTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b17dw-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public B17DefaultWhenSessionTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private ModuleSession Open(bool withWhen = true)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto);
        s.NewRules("t");
        s.UpdateRules(p => p with
        {
            Properties = new()
            {
                new PropertyDef { Id = "launched", Name = "Launched", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
                new PropertyDef { Id = "drill", Name = "Drill", Scope = PropertyScope.Pieces, Default = 5, DefaultWhen = withWhen ? "Launched == 1" : null },
            },
        });
        return s;
    }

    private static LedgerDelta Launch() => new(LedgerKey.Piece(PhaseFixture.RedOne), "launched", 0, 1, "manual", null, null, null, null);

    [Fact]
    public void The_action_that_makes_it_true_carries_the_seed()
    {
        var s = Open();
        var g = s.Game!;
        Assert.Null(Ledger.Get(g.State, LedgerKey.Piece(PhaseFixture.RedOne), "drill"));
        var before = g.Actions.Count;
        g.Execute(Launch());
        Assert.Equal(5, Ledger.Get(g.State, LedgerKey.Piece(PhaseFixture.RedOne), "drill"));
        Assert.Equal(before + 1, g.Actions.Count);
        var seed = Assert.IsType<SeedLedger>(g.Log[^1]);
        Assert.Equal(new[] { (LedgerKey.Piece(PhaseFixture.RedOne), "drill", 5.0) }, seed.Seeds.Select(x => (x.Key, x.PropertyId, x.Value)).ToArray());
        g.Undo();
        Assert.Null(Ledger.Get(g.State, LedgerKey.Piece(PhaseFixture.RedOne), "drill"));
    }

    [Fact]
    public void A_pack_without_it_logs_nothing_more()
    {
        var s = Open(withWhen: false);
        var g = s.Game!;
        var n = g.Log.Count;
        g.Execute(Launch());
        Assert.Equal(n + 1, g.Log.Count);
    }
}
