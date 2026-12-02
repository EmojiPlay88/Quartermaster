using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B19 #91: a place owned by Red in the formula masking, the host's check of a guest's keyed edit and the Workbench edit. Invented
/// Red/Blue names only.</summary>
public class B19PlaceOwnerRenderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b19place-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();
    private static readonly PlayerDef Alice = new("p1", "Alice", new[] { "red" });
    private static readonly PlayerDef Bob = new("p2", "Bob", new[] { "blue" });
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };
    private const string Global = "h:global";

    public B19PlaceOwnerRenderTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static VariableBinding W => new() { Variable = "W", Kind = BindingKind.Unit, Property = "water" };
    private static FormulaOutput ToWater => new() { Target = OutputTarget.Unit, Property = "water", Op = OutputOp.Set };

    /// <summary>"Snags" (a Private place owned by Red) and formulas reading, filtering on and writing it.</summary>
    private static RulesPack Pack(string sha)
    {
        var p = PhaseFixture.Pack(sha);
        return p with
        {
            Format = 4,
            Properties = p.Properties.Concat(new[]
            {
                new PropertyDef { Id = "snags", Name = "Snags", Scope = PropertyScope.Holders, KeyedBy = "hex", Visibility = Visibility.Private, PlaceSideId = "red" },
            }).ToList(),
            Formulas = p.Formulas.Concat(new[]
            {
                new FormulaDef { Id = "f-read", Name = "Snags here", Text = "keyed(Snags, hex()) + W", Bindings = new() { W }, Outputs = new() { ToWater } },
                new FormulaDef
                {
                    Id = "f-set", Name = "Set snags", Text = "W", Bindings = new() { W },
                    Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "snags", Op = OutputOp.Set, Key = "hex()" } },
                },
                new FormulaDef
                {
                    Id = "f-pick", Name = "Snagged pick", Text = "P + W",
                    Bindings = new() { W, new VariableBinding { Variable = "P", Kind = BindingKind.Piece, Property = "water", PieceFilter = "keyed(Snags, hex()) > 0" } },
                    Outputs = new() { ToWater },
                },
            }).ToList(),
        };
    }

    private (ModuleSession S, IntentExecutor X) Open()
    {
        var fx = PhaseFixture.Module(numbered: true);
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(4, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto, new[] { Alice, Bob });
        s.NewRules("t");
        s.UpdateRules(_ => Pack(s.Archive.Sha256));
        var c = new PhaseController(s, (cmd, st) => CommandLog.Prepare(cmd, st, s));
        return (s, new IntentExecutor(s, c));
    }

    private static string Hex(ModuleSession s, string pieceId) => PieceInfo.Location(s.Game!.State.Pieces[pieceId], s.Model)!;

    private static HashSet<string> Hidden(ModuleSession s, string formulaId, string pieceId, IReadOnlySet<string> sides) =>
        FormulaMasking.HiddenVariables(s.Rules!, s.Model, s.Game!.State, s.Rules!.ById<FormulaDef>(formulaId)!, pieceId, sides);

    [Fact]
    public void Masking_of_keyed_reads_place_outputs_and_filters_follows_the_owner()
    {
        var (s, _) = Open();
        foreach (var f in new[] { "f-read", "f-pick" })
        {
            Assert.DoesNotContain(FormulaMasking.KeyedCallInput, Hidden(s, f, PhaseFixture.RedOne, Red));
            Assert.Contains(FormulaMasking.KeyedCallInput, Hidden(s, f, PhaseFixture.BlueOne, Blue));
        }
        Assert.DoesNotContain(FormulaMasking.PlaceOutputInput, Hidden(s, "f-set", PhaseFixture.RedOne, Red));
        Assert.Contains(FormulaMasking.PlaceOutputInput, Hidden(s, "f-set", PhaseFixture.BlueOne, Blue));
    }

    [Fact]
    public void Guest_edit_of_an_owned_place_needs_the_owner()
    {
        var (s, x) = Open();
        var hex = Hex(s, PhaseFixture.RedOne);
        var before = JsonSerializer.Serialize(s.Game!.State, QuartermasterJson.Options);
        var refused = x.Execute("p2", Blue, new KeyedEditIntent(Global, "snags", hex, 3, "n"));
        Assert.False(refused.Ok);
        Assert.Equal("That value " + ModuleSession.OtherSideText + ".", refused.Message);
        Assert.Equal(before, JsonSerializer.Serialize(s.Game.State, QuartermasterJson.Options));
        var done = x.Execute("p1", Red, new KeyedEditIntent(Global, "snags", hex, 3, "n"));
        Assert.True(done.Ok, done.Message);
        Assert.Equal(3, KeyedValues.Get(s.Game.State, Global, "snags", hex));
        // the owner's snapshot keeps the value; the other side's does not
        Assert.Equal(3, KeyedValues.Get(PlayerView.For(s.Game.State, s.Rules, s.Model, Red), Global, "snags", hex));
        Assert.Null(KeyedValues.Get(PlayerView.For(s.Game.State, s.Rules, s.Model, Blue), Global, "snags", hex));
    }

    [Fact]
    public void WithPlaceSide_sets_and_clears()
    {
        var p = new PropertyDef { Id = "snags", Name = "Snags", KeyedBy = "hex" };
        Assert.Equal("red", PropertyEdit.WithPlaceSide(p, " red ").PlaceSideId);
        Assert.Null(PropertyEdit.WithPlaceSide(p with { PlaceSideId = "red" }, "  ").PlaceSideId);
    }
}
