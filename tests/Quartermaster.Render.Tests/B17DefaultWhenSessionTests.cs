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

    private ModuleSession Bare()
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        return s;
    }

    private static void Rules(ModuleSession s, bool withWhen = true)
    {
        s.NewRules("t");
        s.UpdateRules(p => p with
        {
            Properties = new()
            {
                new PropertyDef { Id = "launched", Name = "Launched", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
                new PropertyDef { Id = "drill", Name = "Drill", Scope = PropertyScope.Pieces, Default = 5, DefaultWhen = withWhen ? "Launched == 1" : null },
            },
        });
    }

    private ModuleSession Open(bool withWhen = true, PlayerDef[]? players = null)
    {
        var s = Bare();
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto, players);
        Rules(s, withWhen);
        return s;
    }

    private static double? Drill(GameSession g) => Ledger.Get(g.State, LedgerKey.Piece(PhaseFixture.RedOne), "drill");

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

    [Fact]
    public void Redo_replays_the_recorded_seed_without_asking_again()
    {
        var s = Open();
        var g = s.Game!;
        g.Execute(Launch());
        g.Undo();
        var asked = 0;
        var hook = g.ActionClosing!;
        g.ActionClosing = st => { asked++; return hook(st); };
        g.Redo();
        Assert.Equal(0, asked);
        Assert.Equal(5, Drill(g));
        Assert.Single(g.Log.OfType<SeedLedger>(), x => x.Seeds.Any(e => e.PropertyId == "drill"));
    }

    [Fact]
    public void A_guest_never_seeds()
    {
        var host = Open();
        var guest = Bare();
        Rules(guest);
        guest.EnterGuestMode();
        guest.ApplySnapshot(host.Game!.State.DeepClone());
        Assert.True(guest.IsGuest);
        Assert.NotNull(guest.Rules);
        var g = guest.Game!;
        var n = g.Log.Count;
        g.Execute(Launch());   // a guest never executes; if anything did, it would not seed: the host's action carries the seed
        Assert.Equal(n + 1, g.Log.Count);
        Assert.Null(Drill(g));
    }

    [Fact]
    public void A_replayed_turn_keeps_the_senders_seed()
    {
        PlayerDef alice = new("p1", "Alice", new[] { "red" }), bob = new("p2", "Bob", new[] { "blue" });
        var a = Open(players: new[] { alice, bob });
        var ga = a.Game!;
        using (ga.BeginAction()) ga.Execute(Launch());
        Assert.Equal(5, Drill(ga));
        var t = TurnSender.Build(a, bob.Id, Identity("alice", ga.State.GameId!, alice.Id));

        var b = Bare();
        Rules(b);
        var model = b.OpenTurn(t, bob.Id, Identity("bob", t.GameId));
        Assert.True(b.IsReplaying);
        Assert.NotNull(b.Rules);
        var seeded = 0;   // each step runs as its own action on the receiver: only the sender's recorded seed may run
        b.Game!.Changed += c => { if (c is SeedLedger sl && sl.Seeds.Any(e => e.PropertyId == "drill")) seeded++; };
        model.PlayAll();
        Assert.True(model.Done);
        Assert.True(model.EndMatches);
        Assert.Equal(5, Drill(b.Game!));
        Assert.Equal(1, seeded);
        Assert.Equal(StateHash.Of(ga.State), StateHash.Of(b.Game!.State));
    }

    private sealed class FakeProtector : IPasswordProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(x => (byte)(x ^ 0x5A)).Prepend((byte)0xEE).ToArray();
        public byte[] Unprotect(byte[] p) => p[0] == 0xEE ? p.Skip(1).Select(x => (byte)(x ^ 0x5A)).ToArray() : throw new InvalidDataException();
    }

    private TurnIdentity Identity(string who, string gameId, string? player = null)
    {
        var id = TurnIdentity.Load(gameId, Path.Combine(_tmp, "turns-" + who), new FakeProtector());
        if (player != null) id.LocalPlayerId = player;
        return id;
    }
}
