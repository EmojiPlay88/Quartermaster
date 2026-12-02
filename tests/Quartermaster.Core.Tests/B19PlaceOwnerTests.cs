using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.TestFixtures;

namespace Quartermaster.Core.Tests;

/// <summary>B19 #91: a place value owned by one side (and its allies). Invented data on the Places fixture, its place p-mines renamed Snags
/// here (a Private place) and owned by Red; a third side Green allied with Red; Blue is the other side.</summary>
public class B19PlaceOwnerTests
{
    /// <summary>The fixture with Snags owned by <paramref name="owner"/> (and Public when asked), and Green in Red's alliance.</summary>
    private static RulesPack Pack(string? owner = "red", bool publicSnags = false, params FormulaDef[] formulas)
    {
        var pack = PlacesKit.Pack(formulas);
        var sides = pack.Sides.Select(s => s.Id == "red" ? s with { AllianceId = "West" } : s).ToList();
        sides.Add(new SideDef { Id = "green", Name = "Green", UnitFilter = "marker(\"Side\") == \"Green\"", AllianceId = "West" });
        var props = pack.Properties.Select(p => p.Id == "p-mines"
            ? p with { Name = "Snags", PlaceSideId = owner, Visibility = publicSnags ? Visibility.Public : Visibility.Private } : p).ToList();
        return pack with { Sides = sides, Properties = props };
    }

    private static IReadOnlySet<string> Held(RulesPack pack, params string[] sides) => SideFacts.Held(pack, sides)!;

    private static GameState View(GameState full, RulesPack pack, params string[] sides) =>
        PlayerView.For(full, pack, PlacesKit.Model, Held(pack, sides));

    private static double? Snags(GameState s) => KeyedValues.Get(s, PlacesKit.Global, "p-mines", "0505");

    [Fact]
    public void PlaceHidden_follows_the_owner_and_its_allies()
    {
        var pack = Pack();
        var snags = pack.ById<PropertyDef>("p-mines")!;
        Assert.False(HiddenValues.PlaceHidden(pack, snags, Held(pack, "red").Contains));
        Assert.False(HiddenValues.PlaceHidden(pack, snags, Held(pack, "green").Contains));   // an ally holds the owner (B8 closure)
        Assert.True(HiddenValues.PlaceHidden(pack, snags, Held(pack, "blue").Contains));
        Assert.True(HiddenValues.HolderValueHidden(pack, HolderDef.GlobalId, snags, Held(pack, "blue").Contains));
        Assert.False(HiddenValues.HolderValueHidden(pack, HolderDef.GlobalId, snags, Held(pack, "red").Contains));
        // not a place, or a Public place: never hidden by this rule; an unowned Private place: hidden from every player view
        Assert.False(HiddenValues.PlaceHidden(pack, pack.ById<PropertyDef>("p-str"), _ => false));
        Assert.False(HiddenValues.PlaceHidden(Pack(publicSnags: true), Pack(publicSnags: true).ById<PropertyDef>("p-mines"), _ => false));
        var unowned = Pack(owner: null);
        Assert.True(HiddenValues.PlaceHidden(unowned, unowned.ById<PropertyDef>("p-mines"), Held(unowned, "red").Contains));
        // an owner the pack lacks: no player holds it (fail closed)
        var ghost = Pack(owner: "nobody");
        Assert.True(HiddenValues.PlaceHidden(ghost, ghost.ById<PropertyDef>("p-mines"), Held(ghost, "red").Contains));
    }

    [Fact]
    public void Owner_and_ally_views_keep_values_history_and_log()
    {
        var pack = Pack();
        var full = PlacesKit.State();
        foreach (var side in new[] { "red", "green" })
        {
            var v = View(full, pack, side);
            Assert.Equal(2, Snags(v));
            Assert.Contains(v.LedgerHistory, e => e.PropertyId == "p-mines" && e.ValueKey == "0505");
            Assert.Contains(v.Log, l => l.Text.Contains("[0505] 0 → 2"));
            Assert.Equal("Snags 2", KeyedValues.PlaceText(pack, KeyedValues.PlacesAt(v, pack, "0505")));
            Assert.Contains(KeyedTable.Places(v, pack, "").Rows, r => r.Hex == "0505");
        }
    }

    [Fact]
    public void Other_side_view_drops_values_history_and_redacts_log()
    {
        var pack = Pack();
        var v = View(PlacesKit.State(), pack, "blue");
        Assert.Null(Snags(v));
        Assert.DoesNotContain(v.LedgerHistory, e => e.PropertyId == "p-mines");
        Assert.DoesNotContain(v.Log, l => l.Text.Contains("Snags") || l.Text.Contains("0505"));
        Assert.Equal("", KeyedValues.PlaceText(pack, KeyedValues.PlacesAt(v, pack, "0505")));
        Assert.DoesNotContain(KeyedTable.Places(v, pack, "").Rows, r => r.Hex == "0505");
        // the Public place is kept as before
        Assert.Equal(3, KeyedValues.Get(v, PlacesKit.Global, "p-ford", "0412"));
    }

    [Fact]
    public void Public_owned_place_is_public_and_unknown_owner_is_hidden()
    {
        var full = PlacesKit.State();
        Assert.Equal(2, Snags(View(full, Pack(publicSnags: true), "blue")));
        var ghost = Pack(owner: "nobody");
        Assert.Null(Snags(View(full, ghost, "red")));
        Assert.Null(Snags(View(full, ghost, "blue")));
        Assert.Equal(2, Snags(View(full, ghost, "red", "blue", "green")));   // a full view
    }

    [Fact]
    public void Keyed_read_on_a_view_follows_the_owner()
    {
        var pack = Pack();
        var full = PlacesKit.State();
        var red = View(full, pack, "red");
        Assert.Equal(2, PlacesKit.Run(red, Pack(formulas: PlacesKit.F("keyed(Snags, \"0505\")")), "r1").Result!.Value.Number);
        var blue = View(full, pack, "blue");
        var t = PlacesKit.Run(blue, Pack(formulas: PlacesKit.F("keyed(Snags, \"0505\")")), "b1");
        Assert.Equal("keyed() reads data this player cannot see", t.Error);
        var ctx = new PieceFilter.FilterContext(blue.Pieces["b1"], blue, pack, PieceFilter.SideMap(blue, pack), new AggregateFilters(blue, pack, PlacesKit.Model));
        Assert.True(Assert.Throws<EvalError>(() => Evaluator.Evaluate(Parser.Parse("keyed(Snags, \"0505\")"), ctx)).HiddenData);
    }

    [Fact]
    public void Edit_and_hidden_for_follow_the_owner()
    {
        var pack = Pack();
        var full = PlacesKit.State();
        var snags = pack.ById<PropertyDef>("p-mines")!;
        Assert.False(KeyedValues.HiddenFor(full, pack, Held(pack, "red"), PlacesKit.Global, snags));
        Assert.False(KeyedValues.HiddenFor(full, pack, Held(pack, "green"), PlacesKit.Global, snags));
        Assert.True(KeyedValues.HiddenFor(full, pack, Held(pack, "blue"), PlacesKit.Global, snags));
        Assert.False(KeyedValues.HiddenForEdit(full, pack, Held(pack, "red"), PlacesKit.Global, snags));
        Assert.True(KeyedValues.HiddenForEdit(full, pack, Held(pack, "blue"), PlacesKit.Global, snags));
        Assert.False(KeyedValues.HiddenIn(View(full, pack, "red"), pack, PlacesKit.Global, snags));
        Assert.True(KeyedValues.HiddenIn(View(full, pack, "blue"), pack, PlacesKit.Global, snags));
    }

    [Fact]
    public void Formula_working_of_an_owned_place_shows_to_the_owner_only()
    {
        var lay = new FormulaDef
        {
            Id = "f-lay", Name = "Lay snags", Text = "2",
            Outputs = new()
            {
                new FormulaOutput { Target = OutputTarget.Unit, Property = "p-str", Op = OutputOp.Set },
                new FormulaOutput { Target = OutputTarget.Global, Property = "p-mines", Op = OutputOp.Add, Key = "\"0303\"" },
            },
        };
        var check = new FormulaDef
        {
            Id = "f-chk", Name = "Snag check", Text = "keyed(Snags, \"0505\") + 1",
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "p-str", Op = OutputOp.Set } },
        };
        var pack = Pack(formulas: new[] { lay, check });
        var full = PlacesKit.State();
        var runner = new FormulaRunner(pack, PlacesKit.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        foreach (var id in new[] { "f-lay", "f-chk" })
        {
            var t = runner.Run(full, new RunRequest(id, "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, IReadOnlyList<int>>()));
            Assert.Null(t.Error);
            foreach (var c in runner.Commands(t, null, sideId: "red")) full.Apply(c);
        }
        var red = View(full, pack, "red");
        Assert.Contains(red.Log, l => l.Text.Contains("Snags[0303] 0 + 2 = 2"));
        Assert.Contains(red.Log, l => l.Text.Contains("keyed(Snags"));
        Assert.NotNull(red.LedgerHistory.Last(e => e.PropertyId == "p-str").Working);
        var blue = View(full, pack, "blue");
        Assert.DoesNotContain(blue.Log, l => l.Text.Contains("Snags") || l.Text.Contains("0303") || l.Text.Contains("keyed("));
        Assert.DoesNotContain(blue.LedgerHistory, e => e.PropertyId == "p-mines" || (e.Working?.Contains("Snags") ?? false));
        // a preview on the owner's view adds to the value it holds; on another side's view the run waits for the host
        var onRed = runner.Run(red, new RunRequest("f-lay", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(onRed.Error);
        Assert.Contains(onRed.Outputs, o => o.PropertyId == "p-mines" && o.After == 4);
        var onBlue = runner.Run(blue, new RunRequest("f-lay", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Empty(onBlue.Outputs);
    }

    [Fact]
    public void Pack_without_owner_is_unchanged()
    {
        var full = PlacesKit.State();
        var plain = PlacesKit.Pack();
        foreach (var side in new[] { "red", "blue" })
            Assert.Null(KeyedValues.Get(PlayerView.For(full, plain, PlacesKit.Model, new HashSet<string> { side }), PlacesKit.Global, "p-mines", "0505"));
    }
}
