using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.TestFixtures;

namespace Quartermaster.Core.Tests;

/// <summary>B21 #89: keyed values with a key of two parts (invented Riverland data: barges planned per turn and hull type).</summary>
public class PairKeyValuesTests
{
    private const string Sep = "\u001F";
    private static string K(string a, string b) => a + Sep + b;

    [Fact]
    public void Typed_pair_key_tries_every_comma()
    {
        // B21 fix M2: a row key may hold a comma
        var pack = Pack();
        pack = pack with
        {
            Tables = pack.Tables.Select(t => t.Id == "t-hulls" ? t with { RowKeys = new() { "Barge, large", "Raft", "Keelboat" } } : t)
                .Append(new TableDef { Id = "t-a", Name = "A", Kind = TableKind.OneD, RowKeys = new() { "x", "x, y" }, Cells = new() { new() { "1" }, new() { "2" } } })
                .Append(new TableDef { Id = "t-b", Name = "B", Kind = TableKind.OneD, RowKeys = new() { "y, z", "z" }, Cells = new() { new() { "1" }, new() { "2" } } })
                .ToList(),
            Properties = pack.Properties.Append(new PropertyDef { Id = "p-ab", Name = "Ab", Scope = PropertyScope.Holders, KeyedBy = "table:t-a, table:t-b" }).ToList(),
        };
        var plan = pack.ById<PropertyDef>("p-plan")!;
        Assert.Equal(K("3", "Barge, large"), KeyedValues.NormaliseStored(pack, null, plan, "3, barge, large"));
        Assert.Equal(K("3", "Raft"), KeyedValues.NormaliseStored(pack, null, plan, "3, Raft"));
        Assert.Equal("second key: no row \"Sloop\" in table \"Hull types\"",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseStored(pack, null, plan, "3, Sloop")).Message);
        // "x, y, z" reads as (x, "y, z") or ("x, y", z): refused, never a guess
        Assert.Equal("the key \"x, y, z\" can be split more than one way",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseStored(pack, null, pack.ById<PropertyDef>("p-ab")!, "x, y, z")).Message);
        Assert.Equal(K("x, y", "z"), KeyedValues.NormaliseStored(pack, null, pack.ById<PropertyDef>("p-ab")!, K("x, y", "z")));
    }

    private static RulesPack Pack(params FormulaDef[] formulas)
    {
        var p = PlacesKit.Pack(formulas);
        var props = p.Properties.ToList();
        props.Add(new PropertyDef { Id = "p-plan", Name = "Planned", Scope = PropertyScope.Holders, KeyedBy = "turn, table:t-hulls", Visibility = Visibility.Public });
        props.Add(new PropertyDef { Id = "p-load", Name = "Load", Scope = PropertyScope.Pieces, KeyedBy = "table:t-hulls, turn", Visibility = Visibility.Private });
        return p with { Properties = props };
    }

    private static PropertyDef Prop(string id) => Pack().ById<PropertyDef>(id)!;

    [Fact]
    public void Separator_is_unit_separator() => Assert.Equal(Sep, KeyedValues.PairSeparator);

    [Fact]
    public void Normalise_each_part()
    {
        Assert.Equal(K("3", "Barge"), KeyedValues.NormaliseKeys(Pack(), PlacesKit.Model, Prop("p-plan"), Value.Of(3), Value.Of(" barge ")));
        Assert.Equal(K("Raft", "2"), KeyedValues.NormaliseKeys(Pack(), PlacesKit.Model, Prop("p-load"), Value.Of("Raft"), Value.Of("2")));
        Assert.Equal("first key: the turn must be a whole number of at least 1",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseKeys(Pack(), null, Prop("p-plan"), Value.Of(0), Value.Of("Barge"))).Message);
        Assert.Equal("second key: no row \"Junk\" in table \"Hull types\"",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseKeys(Pack(), null, Prop("p-plan"), Value.Of(1), Value.Of("Junk"))).Message);
        Assert.Equal("Planned has a key of two parts",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseKey(Pack(), null, Prop("p-plan"), Value.Of(1))).Message);
        Assert.Equal("BargesDue does not have a key of two parts",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseKeys(Pack(), null, Prop("p-due"), Value.Of(1), Value.Of(2))).Message);
    }

    [Fact]
    public void Normalise_stored_and_shown()
    {
        Assert.Equal(K("3", "Barge"), KeyedValues.NormaliseStored(Pack(), null, Prop("p-plan"), K("3", "barge")));
        Assert.Equal(K("3", "Barge"), KeyedValues.NormaliseStored(Pack(), null, Prop("p-plan"), "3, barge"));   // typed in the Ledger
        Assert.Equal("4", KeyedValues.NormaliseStored(Pack(), null, Prop("p-due"), "4"));
        Assert.Equal("the key needs two parts, as \"first, second\"",
            Assert.Throws<EvalError>(() => KeyedValues.NormaliseStored(Pack(), null, Prop("p-plan"), "3")).Message);
        Assert.Equal("3, Barge", KeyedValues.ShowKey(K("3", "Barge")));
        Assert.Equal("0412", KeyedValues.ShowKey("0412"));
    }

    private static FormulaOutput Write(string property, string expr, string? key, string? key2) =>
        new() { Target = OutputTarget.Holder, HolderId = HolderDef.GlobalId, Property = property, Op = OutputOp.Set, Expr = expr, Key = key, Key2 = key2 };

    [Fact]
    public void Write_then_read_with_keyed2()
    {
        var s = PlacesKit.State();
        var pack = Pack(new FormulaDef { Id = "f", Name = "Plan", Text = "1", Outputs = new() { Write("p-plan", "4", "turn() + 1", "\"barge\"") } },
            new FormulaDef { Id = "g", Name = "Read", Text = "keyed2(Planned, 2, \"Barge\") * 10 + keyed2(Planned, 2, \"Raft\")" });
        var runner = new FormulaRunner(pack, PlacesKit.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(s, new RunRequest("f", null, new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.True(t.Error == null, t.Error);
        Assert.Contains("Planned[2, Barge] = 4", t.Working);
        foreach (var c in runner.Commands(t, null)) s.Apply(c);
        Assert.Equal(4, KeyedValues.Get(s, PlacesKit.Global, "p-plan", K("2", "Barge")));
        Assert.Equal(40, PlacesKit.Run(s, pack, null, "g").Result!.Value.Number);
    }

    [Fact]
    public void Wrong_reads_fail()
    {
        var s = PlacesKit.State();
        Assert.Equal("keyed(): Planned has a key of two parts; read it with keyed2()", PlacesKit.Run(s, Pack(PlacesKit.F("keyed(Planned, 1)")), null).Error);
        Assert.Equal("keyed2(): BargesDue does not have a key of two parts", PlacesKit.Run(s, Pack(PlacesKit.F("keyed2(BargesDue, 1, 2)")), null).Error);
        Assert.Equal("keyed2(): second key: no row \"Junk\" in table \"Hull types\"", PlacesKit.Run(s, Pack(PlacesKit.F("keyed2(Planned, 1, \"Junk\")")), null).Error);
    }

    [Fact]
    public void Wrong_writes_fail()
    {
        var s = PlacesKit.State();
        Assert.Contains("writes property \"Planned\", whose key has two parts, but has no second key",
            PlacesKit.Run(s, Pack(PlacesKit.F("1", Write("p-plan", "1", "1", null))), null).Error);
        Assert.Contains("has a second key but writes property \"BargesDue\", whose key has one part",
            PlacesKit.Run(s, Pack(PlacesKit.F("1", Write("p-due", "1", "1", "2"))), null).Error);
    }

    [Fact]
    public void Drop_past_turns_drops_pair_keys_by_their_turn_part()
    {
        var s = new GameState();
        s.Apply(new SetTurn(4, null));
        PlacesKit.Put(s, PlacesKit.Global, "p-plan", K("1", "Barge"), 1);
        PlacesKit.Put(s, PlacesKit.Global, "p-plan", K("4", "Raft"), 2);
        PlacesKit.Put(s, LedgerKey.Piece("r1"), "p-load", K("Barge", "2"), 3);
        PlacesKit.Put(s, PlacesKit.Global, "p-due", "3", 5);
        var drop = KeyedValues.DropCommand(s, Pack(), 4)!;
        Assert.Equal(new[] { "p-due", "p-plan", "p-load" }, drop.PropertyIds);
        Assert.Equal(new[] { 0, 1, 2 }, drop.Parts);
        var json = JsonSerializer.Serialize<GameCommand>(drop, QuartermasterJson.Options);
        Assert.Equal("""{"$t":"dropPastTurns","propertyIds":["p-due","p-plan","p-load"],"turn":4,"parts":[0,1,2]}""", json);
        s.Apply(JsonSerializer.Deserialize<GameCommand>(json, QuartermasterJson.Options)!);
        Assert.Equal(new[] { K("4", "Raft") }, KeyedValues.Keys(s, PlacesKit.Global, "p-plan"));
        Assert.Empty(KeyedValues.Keys(s, LedgerKey.Piece("r1"), "p-load"));
        Assert.Empty(KeyedValues.Keys(s, PlacesKit.Global, "p-due"));
    }

    [Fact]
    public void Drop_with_a_part_no_pair_has_reads_the_whole_key()
    {
        var s = new GameState();
        PlacesKit.Put(s, PlacesKit.Global, "p-plan", K("1", "Barge"), 1);
        PlacesKit.Put(s, PlacesKit.Global, "p-due", "1", 5);
        s.Apply(new DropPastTurns(new[] { "p-plan", "p-due" }, 4) { Parts = new[] { 7, -1 } });   // a hand-made command never throws
        Assert.Equal(new[] { K("1", "Barge") }, KeyedValues.Keys(s, PlacesKit.Global, "p-plan"));
        Assert.Empty(KeyedValues.Keys(s, PlacesKit.Global, "p-due"));
    }

    [Fact]
    public void Drop_without_pairs_has_no_parts() =>
        Assert.Null(KeyedValues.DropCommand(PlacesKit.State(), Pack(), 3)!.Parts);

    [Fact]
    public void Ledger_lists_every_combination()
    {
        var s = new GameState();
        PlacesKit.Put(s, PlacesKit.Global, "p-plan", K("3", "Raft"), 6);
        var rows = KeyedTable.For(s, Pack(), PlacesKit.Global).Where(r => r.Property.Id == "p-plan").ToList();
        Assert.Equal(new[] { K("1", "Barge"), K("1", "Raft"), K("1", "Keelboat"), K("3", "Barge"), K("3", "Raft"), K("3", "Keelboat") },
            rows.Select(r => r.Key));
        Assert.Equal(6, rows.Single(r => r.Stored).Value);
    }
}
