using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B16 review I1: in Fully automatic, whether a phase-start unit is applied or queued never depends on an "Only when" that reads
/// data hidden from a side: the Input it decides stays needed either way. Invented Red/Blue data (the B7 fixture).</summary>
[Collection(AppDataRootEnv.Name)]
public class B16AutoPassGuardTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b16auto-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public B16AutoPassGuardTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static readonly VariableBinding W = new() { Variable = "W", Kind = BindingKind.Unit, Property = "water" };
    private static readonly VariableBinding A = new() { Variable = "A", Kind = BindingKind.Holder, HolderId = "reddepot", Property = "plans" };

    /// <summary>#100: N feeds only Salvo's dice count; Salvo is used only when Red's Private plans exceed 5.</summary>
    private static FormulaDef FedOnly => new()
    {
        Id = "f-auto", Name = "Plans salvo", Text = "W + if(A > 5, Salvo, 0)",
        Bindings = new()
        {
            W, A, new VariableBinding { Variable = "N", Kind = BindingKind.Input, Min = 1, Max = 6 },
            new VariableBinding { Variable = "Salvo", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "N", When = "A > 5" },
        },
        Outputs = new() { B7FormulaMaskingTests.ToWater },
    };

    /// <summary>Before B16: G's own "Only when" reads the Private plans.</summary>
    private static FormulaDef OwnGuard => new()
    {
        Id = "f-auto", Name = "Plans guard", Text = "W + if(A > 5, G, 0)",
        Bindings = new() { W, A, new VariableBinding { Variable = "G", Kind = BindingKind.Input, When = "A > 5" } },
        Outputs = new() { B7FormulaMaskingTests.ToWater },
    };

    private ModuleSession Open(FormulaDef f, double plans)
    {
        var fx = PhaseFixture.Module(numbered: true);
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto, new[] { new PlayerDef("p1", "Alice", new[] { "red" }), new PlayerDef("p2", "Bob", new[] { "blue" }) });
        s.NewRules("t");
        var p = B7FormulaMaskingTests.Pack(s.Archive.Sha256, f);
        s.UpdateRules(_ => p with
        {
            Phases = p.Phases.Select(x => x.Id == "ph-supply"
                ? x with { OnStart = new() { new StartEntry { FormulaId = "f-auto", ForEach = ForEachMode.Units } } }
                : x).ToList(),
        });
        s.Game!.Execute(new LedgerDelta(B7FormulaMaskingTests.Depot, "plans", 0, plans, "manual", null, null, null, null));
        return s;
    }

    /// <summary>Runs the game to the Supply phase and says, for the formula, which units were queued and whether any water changed.</summary>
    private string Outcome(FormulaDef f, double plans)
    {
        var s = Open(f, plans);
        var c = new PhaseController(s, (cmd, st) => CommandLog.Prepare(cmd, st, s));
        c.Start();
        while (s.Game!.State.Position!.PhaseId != "ph-supply") c.Advance();
        var queued = s.Game.State.Pending.Where(r => r.FormulaId == "f-auto").SelectMany(r => r.Units).Select(u => u.PieceId).OrderBy(x => x);
        var water = s.Game.State.Ledgers.Where(kv => kv.Value.ContainsKey("water")).Select(kv => kv.Key).OrderBy(x => x);
        return "queued:" + string.Join(",", queued) + " written:" + string.Join(",", water);
    }

    [Fact]
    public void An_input_fed_by_a_hidden_guarded_binding_is_queued_either_way()
    {
        var held = Outcome(FedOnly, 9);
        Assert.StartsWith("queued:r", held);
        Assert.Equal(held, Outcome(FedOnly, 1));
    }

    [Fact]
    public void An_input_with_its_own_hidden_guard_is_queued_either_way()
    {
        var held = Outcome(OwnGuard, 9);
        Assert.StartsWith("queued:r", held);
        Assert.Equal(held, Outcome(OwnGuard, 1));
    }
}
