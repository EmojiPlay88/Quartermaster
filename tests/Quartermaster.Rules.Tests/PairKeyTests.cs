using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B21 #89: keyed properties with a key of two parts (invented Riverland data: barges planned per turn and hull type).</summary>
public class PairKeyTests
{
    [Theory]
    [InlineData("turn, table:t-hulls", KeyKind.Turn, null, KeyKind.Table, "t-hulls")]
    [InlineData(" table:t-yards ,TURN ", KeyKind.Table, "t-yards", KeyKind.Turn, null)]
    [InlineData("table:t-yards, table:t-hulls", KeyKind.Table, "t-yards", KeyKind.Table, "t-hulls")]
    public void Pair_parses(string text, KeyKind k1, string? t1, KeyKind k2, string? t2)
    {
        Assert.Equal((KeyKind.Pair, (string?)null), KeyedFacts.Parse(text));
        Assert.Equal(new[] { (k1, t1), (k2, t2) }, KeyedFacts.Parts(text));
        var p = new PropertyDef { KeyedBy = text };
        Assert.True(KeyedFacts.IsKeyed(p));
        Assert.True(KeyedFacts.IsPair(p));
        Assert.False(KeyedFacts.IsPlace(p));
        Assert.False(KeyedFacts.IsMalformed(text));
    }

    [Theory]
    [InlineData("turn, turn")]
    [InlineData("hex, turn")]
    [InlineData("turn, hex")]
    [InlineData("turn, ")]
    [InlineData("turn, table:a, table:b")]
    [InlineData("turn, nonsense")]
    public void Bad_pairs_are_malformed(string text)
    {
        Assert.Equal(KeyKind.None, KeyedFacts.Parse(text).Kind);
        Assert.True(KeyedFacts.IsMalformed(text));
        Assert.Empty(KeyedFacts.Parts(text));
        Assert.False(KeyedFacts.IsKeyed(new PropertyDef { KeyedBy = text }));
    }

    [Fact]
    public void One_part_forms_unchanged()
    {
        Assert.Equal((KeyKind.Turn, (string?)null), KeyedFacts.Parse("turn"));
        Assert.Equal((KeyKind.Table, "a,b"), KeyedFacts.Parse("table:a,b"));   // not a pair: "b" is not a form
        Assert.Equal(new[] { (KeyKind.Hex, (string?)null) }, KeyedFacts.Parts("hex"));
        Assert.Empty(KeyedFacts.Parts(null));
        Assert.False(KeyedFacts.IsPair(new PropertyDef { KeyedBy = "turn" }));
    }

    private static RulesPack Pack() => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p-plan", Name = "Planned", Scope = PropertyScope.Holders, KeyedBy = "turn, table:t-hulls" },
            new PropertyDef { Id = "p-due", Name = "Due", Scope = PropertyScope.Holders, KeyedBy = "turn" },
            new PropertyDef { Id = "p-load", Name = "Load", Scope = PropertyScope.Pieces, KeyedBy = "table:t-hulls, table:t-yards" },
            new PropertyDef { Id = "p-fuel", Name = "Fuel", Scope = PropertyScope.Pieces },
        },
        Tables = new()
        {
            new TableDef { Id = "t-hulls", Name = "Hull types", Kind = TableKind.OneD, RowKeys = new() { "Barge", "Tug" }, Cells = new() { new() { "1" }, new() { "2" } } },
            new TableDef { Id = "t-yards", Name = "Yards", Kind = TableKind.OneD, RowKeys = new() { "North", "South" }, Cells = new() { new() { "1" }, new() { "2" } } },
            new TableDef { Id = "t-range", Name = "Ranges", Kind = TableKind.OneD, RowKeys = new() { "1-3", "4-6" }, Cells = new() { new() { "1" }, new() { "2" } } },
        },
    };

    [Fact]
    public void Display_and_back()
    {
        var pack = Pack();
        Assert.Equal("Turn, Table: Hull types", KeyedFacts.Display(pack, "turn, table:t-hulls"));
        Assert.Equal("Table: Hull types, Table: Yards", KeyedFacts.Display(pack, "table:t-hulls,table:t-yards"));
        Assert.Equal("turn, table:t-hulls", KeyedFacts.FromDisplay(pack, "Turn, Table: Hull types"));
        Assert.Equal("table:t-yards, turn", KeyedFacts.FromDisplay(pack, "Table: Yards, Turn"));
        Assert.Equal("turn", KeyedFacts.FromDisplay(pack, "Turn"));
    }

    // ---- language ----

    [Fact]
    public void Keyed2_parses_and_its_names_are_not_variables()
    {
        Parser.Parse("keyed2(Planned, turn(), \"Barge\")");
        Parser.Parse("keyed2(Planned, turn(), Kind, Yard)");
        Assert.Equal("'keyed2' takes 3 to 4 arguments, not 2", Assert.Throws<ParseError>(() => Parser.Parse("keyed2(Planned, 1)")).Detail);
        Assert.Equal(new[] { "Kind" }, Parser.Variables(Parser.Parse("keyed2(Planned, turn(), Kind, Yard)")));
        var reads = ExprFacts.KeyedReads(Parser.Parse("keyed2(Planned, turn(), Kind, Yard) + keyed(Due, 3)"));
        Assert.Equal(new[] { ("Planned", (string?)"Yard"), ("Due", (string?)null) }, reads.Select(r => (r.Property, r.Holder)));
        Assert.Contains("keyed2", Evaluator.FunctionNames);
    }

    private sealed class Ctx : IEvalContext
    {
        public (string, Value, Value, string?)? Got;
        public Value GetVariable(string name) => Value.Of(name == "Kind" ? "Tug" : "?");
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
        public double Keyed2(string property, Value key1, Value key2, string? holder) { Got = (property, key1, key2, holder); return 5; }
    }

    [Fact]
    public void Keyed2_dispatches()
    {
        var c = new Ctx();
        Assert.Equal(5, Evaluator.Evaluate(Parser.Parse("keyed2(Planned, 3, Kind, \"North Yard\")"), c).Number);
        Assert.Equal(("Planned", Value.Of(3), Value.Of("Tug"), (string?)"North Yard"), c.Got);
        Assert.Equal("keyed2() is not available here",
            Assert.Throws<EvalError>(() => Evaluator.Evaluate(Parser.Parse("keyed2(Planned, 3, 4)"), new PlainCtx())).Message);
    }

    private sealed class PlainCtx : IEvalContext
    {
        public Value GetVariable(string name) => Value.Of(1);
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
    }

    // ---- pack JSON ----

    [Fact]
    public void Key2_round_trips_and_is_omitted_when_null()
    {
        var o = new FormulaOutput { Target = OutputTarget.Global, Property = "p-plan", Op = OutputOp.Set, Expr = "1", Key = "turn() + 2", Key2 = "\"Barge\"" };
        var pack = Pack() with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Plan", Text = "1", Outputs = new() { o } } } };
        var json = System.Text.Json.JsonSerializer.Serialize(o, RulesPackIo.JsonOptions);
        Assert.Contains("\"key2\"", json);
        Assert.Equal("\"Barge\"", RulesPackIo.FromBytes(RulesPackIo.ToBytes(pack)).Formulas[0].Outputs[0].Key2);
        var plain = pack with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Plan", Text = "1", Outputs = new() { o with { Key2 = "  " } } } } };
        var normalised = RulesPackIo.FromBytes(RulesPackIo.ToBytes(plain)).Formulas[0].Outputs[0];
        Assert.Null(normalised.Key2);
        Assert.DoesNotContain("\"key2\"", System.Text.Json.JsonSerializer.Serialize(normalised, RulesPackIo.JsonOptions));
    }

    // ---- validator ----

    private static List<string> Errors(RulesPack p) =>
        RulesValidator.Validate(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    private static RulesPack WithFormula(string text, params FormulaOutput[] outputs) =>
        Pack() with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Plan", Text = text, Outputs = outputs.ToList() } } };

    private static FormulaOutput W(string property, string? key, string? key2) =>
        new() { Target = OutputTarget.Global, Property = property, Op = OutputOp.Set, Expr = "1", Key = key, Key2 = key2 };

    [Fact]
    public void Good_pack_has_no_errors() =>
        Assert.Empty(Errors(WithFormula("keyed2(Planned, turn(), \"Tug\") + keyed(Due, 1)", W("p-plan", "turn() + 2", "\"Barge\""))));

    [Theory]
    [InlineData("turn, turn", "Property \"Planned\" is keyed by turn twice")]
    [InlineData("hex, turn", "Property \"Planned\" is keyed by hex and another key; a place has a key of one part")]
    [InlineData("turn, nonsense", "Property \"Planned\" is keyed by \"turn, nonsense\"; use table:<id>, turn or hex, or two of table:<id> and turn joined by a comma")]
    [InlineData("turn, table:t-none", "Property \"Planned\" is keyed by table \"t-none\", which does not exist")]
    [InlineData("table:t-range, turn", "Property \"Planned\" is keyed by table \"Ranges\", whose row keys are ranges")]
    public void Keyed_by_problems(string keyedBy, string message)
    {
        var p = Pack();
        p = p with { Properties = p.Properties.Select(x => x.Id == "p-plan" ? x with { KeyedBy = keyedBy } : x).ToList() };
        Assert.Contains(message, Errors(p));
    }

    [Fact]
    public void Old_malformed_text_unchanged() =>
        Assert.Contains("Property \"Planned\" is keyed by \"weekly\"; use table:<id>, turn or hex",
            Errors(Pack() with { Properties = Pack().Properties.Select(x => x.Id == "p-plan" ? x with { KeyedBy = "weekly" } : x).ToList() }));

    [Theory]
    [InlineData("p-plan", "turn()", null, "output 1 writes property \"Planned\", whose key has two parts, but has no second key")]
    [InlineData("p-due", "turn()", "\"Barge\"", "output 1 has a second key but writes property \"Due\", whose key has one part")]
    [InlineData("p-plan", "turn()", "\"Raft\"", "output 1 second key \"Raft\" is not a row of table \"Hull types\"")]
    [InlineData("p-plan", "0", "\"Barge\"", "output 1 key must be a whole turn number of at least 1")]
    public void Output_problems(string property, string? key, string? key2, string tail) =>
        Assert.Contains($"Formula \"Plan\": {tail}", Errors(WithFormula("1", W(property, key, key2))));

    [Fact]
    public void Second_key_needs_a_write()
    {
        var o = new FormulaOutput { Target = OutputTarget.Global, Action = OutputAction.Remove, Key2 = "1" };
        Assert.Contains("Formula \"Plan\": output 1 has a second key but does not write a value", Errors(WithFormula("1", o)));
    }

    [Theory]
    [InlineData("keyed(Planned, 1)", "keyed() reads \"Planned\", whose key has two parts; use keyed2()")]
    [InlineData("keyed2(Due, 1, 2)", "keyed2() reads \"Due\", whose key does not have two parts")]
    [InlineData("keyed2(Planned, 1, \"Raft\")", "keyed2() second key \"Raft\" is not a row of table \"Hull types\"")]
    [InlineData("keyed2(Planned, 0, \"Tug\")", "keyed2() key must be a whole turn number of at least 1")]
    [InlineData("keyed2(Fuel, 1, 2)", "keyed2() reads \"Fuel\", which is not keyed")]
    [InlineData("keyed2(Planned, 1, \"Tug\", Nowhere)", "refers to unknown holder \"Nowhere\"")]
    public void Read_problems(string text, string tail) => Assert.Contains($"Formula \"Plan\": {tail}", Errors(WithFormula(text)));
}
