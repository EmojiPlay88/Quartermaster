using Quartermaster.Rules.Expr;


namespace Quartermaster.Rules.Tests;

/// <summary>B21 #85: attached* with an attachment relation ("Relation = Key"): parsing, facts, dispatch, validator. Invented data.</summary>
public class AttachRelationTests
{
    private sealed class Ctx : IEvalContext
    {
        public readonly List<(string Fn, string? Property, string? Filter, string? Relation)> Calls = new();
        public Value GetVariable(string name) => Value.Of(7);
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
        public Value Aggregate(string fn, string? property, string? filter) { Calls.Add((fn, property, filter, null)); return Value.Of(1); }
        public Value AggregateBy(string fn, string? property, string? filter, string relation) { Calls.Add((fn, property, filter, relation)); return Value.Of(2); }
    }

    private sealed class PlainCtx : IEvalContext
    {
        public Value GetVariable(string name) => Value.Of(7);
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
    }

    [Theory]
    [InlineData("attachedsum(Trucks, \"\", \"Link = HqNo\")")]
    [InlineData("attachedmax(Trucks, \"a\", \"Link = HqNo\")")]
    [InlineData("attachedmin(Trucks, \"a\", \"Link == HqNo\")")]
    [InlineData("attachedcount(\"\", \"Link = HqNo\")")]
    [InlineData("attachedcount(\"a\", \"b\")")]
    public void Parses(string text) => Parser.Parse(text);

    [Theory]
    [InlineData("attachedsum(Trucks, \"a\", \"b\", \"c\")", "'attachedsum' takes 1 to 3 arguments, not 4")]
    [InlineData("attachedcount(\"a\", \"b\", \"c\")", "'attachedcount' takes 0 to 2 arguments, not 3")]
    [InlineData("attachedsum(Trucks, \"a\", Link)", "attachedsum needs a text filter")]
    public void Arity_and_kind_errors(string text, string message) =>
        Assert.Equal(message, Assert.Throws<ParseError>(() => Parser.Parse(text)).Detail);

    [Theory]
    [InlineData("Link = HqNo", "Link", "HqNo")]
    [InlineData("  Link==HqNo ", "Link", "HqNo")]
    [InlineData("Attached_to = HQ_number", "Attached_to", "HQ_number")]
    public void Relation_parses(string text, string relation, string key) => Assert.Equal((relation, key), ExprFacts.Relation(text));

    [Theory]
    [InlineData("")]
    [InlineData("Link")]
    [InlineData("Link = ")]
    [InlineData("= HqNo")]
    [InlineData("Link = HqNo = X")]
    [InlineData("Link != HqNo")]
    public void Relation_malformed(string text) => Assert.Null(ExprFacts.Relation(text));

    [Fact]
    public void Evaluator_dispatches_relation_calls()
    {
        var c = new Ctx();
        Assert.Equal(2, Evaluator.Evaluate(Parser.Parse("attachedsum(Trucks, \"a\", \"Link = HqNo\")"), c).Number);
        Assert.Equal(2, Evaluator.Evaluate(Parser.Parse("attachedcount(\"\", \"Link = HqNo\")"), c).Number);
        Assert.Equal(1, Evaluator.Evaluate(Parser.Parse("attachedsum(Trucks, \"a\")"), c).Number);
        Assert.Equal(new (string, string?, string?, string?)[]
        {
            ("attachedsum", "Trucks", "a", "Link = HqNo"), ("attachedcount", null, "", "Link = HqNo"), ("attachedsum", "Trucks", "a", null),
        }, c.Calls);
        var e = Assert.Throws<EvalError>(() => Evaluator.Evaluate(Parser.Parse("attachedmax(Trucks, \"\", \"Link = HqNo\")"), new PlainCtx()));
        Assert.Equal("attachedmax() is not available here", e.Message);
    }

    [Fact]
    public void Aggregate_reads_carry_the_relation()
    {
        var reads = ExprFacts.AggregateReads(Parser.Parse("attachedsum(Trucks, \"a\", \"Link = HqNo\") + attachedcount(\"\") + sum(Trucks, \"\")"));
        Assert.Equal(new (string, string?, string?, string?)[]
        {
            ("attachedsum", "Trucks", "a", "Link = HqNo"), ("attachedcount", null, "", null), ("sum", "Trucks", "", null),
        }, reads);
    }

    [Fact]
    public void Rewritten_whole_game_call()
    {
        Assert.Equal(("sum", "(side() == \"Red\") and has(Link) and Link == 3"), ExprFacts.RelationCall("attachedsum", "side() == \"Red\"", "Link", "HqNo", 3));
        Assert.Equal(("countof", "has(Link) and Link == -2"), ExprFacts.RelationCall("attachedcount", "", "Link", "HqNo", -2));
        Assert.Equal(("maxof", "has(Link) and Link == 0"), ExprFacts.RelationCall("attachedmax", null, "Link", "HqNo", 0));
        Assert.Equal("minof", ExprFacts.RelationCall("attachedmin", null, "Link", "HqNo", 1).Function);
    }

    // ---- static hiding ----

    private static RulesPack Pack(Visibility link = Visibility.Public, Visibility key = Visibility.Public) => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p-trucks", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "p-link", Name = "Link", Scope = PropertyScope.Pieces, Visibility = link },
            new PropertyDef { Id = "p-hq", Name = "HqNo", Scope = PropertyScope.Pieces, Visibility = key },
            new PropertyDef { Id = "p-due", Name = "Due", Scope = PropertyScope.Pieces, KeyedBy = "turn" },
            new PropertyDef { Id = "p-cash", Name = "Cash", Scope = PropertyScope.Holders },
            new PropertyDef { Id = "p-calc", Name = "Calc", Scope = PropertyScope.Pieces, Expr = "Trucks + 1", Visibility = Visibility.Public },
        },
    };

    [Fact]
    public void Static_rule_follows_the_rewritten_call_and_the_key()
    {
        Assert.False(FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", false, "Link = HqNo"));
        Assert.True(FormulaVariables.AggregateCallHidden(Pack(link: Visibility.Private), "attachedsum", "Trucks", "", false, "Link = HqNo"));
        Assert.True(FormulaVariables.AggregateCallHidden(Pack(key: Visibility.Private), "attachedsum", "Trucks", "", false, "Link = HqNo"));
        Assert.True(FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", false, "Link"));
        Assert.True(FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", false, "Nope = HqNo"));
        Assert.True(FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", true, "Link = HqNo"));
        Assert.True(FormulaVariables.AggregateCallStaticHidden(Pack(), "attachedsum", "Trucks", "", "Cash = HqNo"));
        Assert.True(FormulaVariables.AggregateCallStaticHidden(Pack(), "attachedsum", "Trucks", "", "Link = Due"));
        Assert.False(FormulaVariables.AggregateCallStaticHidden(Pack(), "attachedsum", "Trucks", "", "Link = HqNo"));
        // without a relation: unchanged
        Assert.Equal(FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", false),
            FormulaVariables.AggregateCallHidden(Pack(), "attachedsum", "Trucks", "", false, null));
    }

    // ---- validator ----

    private static List<string> Errors(string text)
    {
        var p = Pack() with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Muster", Text = text } } };
        return RulesValidator.Validate(p).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();
    }

    [Fact]
    public void Validator_accepts_a_good_relation() => Assert.Empty(Errors("attachedsum(Trucks, \"\", \"Link = HqNo\") + attachedcount(\"\", \"Link == HqNo\")"));

    [Theory]
    [InlineData("attachedsum(Trucks, \"\", \"Link\")", "attachedsum() relation must read \"Relation = Key\"")]
    [InlineData("attachedsum(Trucks, \"\", \"Nope = HqNo\")", "attachedsum() relation names unknown property \"Nope\"")]
    [InlineData("attachedcount(\"\", \"Link = Nope\")", "attachedcount() relation names unknown property \"Nope\"")]
    [InlineData("attachedsum(Trucks, \"\", \"Cash = HqNo\")", "attachedsum() relation needs piece properties, not \"Cash\"")]
    [InlineData("attachedsum(Trucks, \"\", \"Link = Due\")", "attachedsum() relation cannot use keyed property \"Due\"")]
    [InlineData("attachedsum(Trucks, \"\", \"Calc = HqNo\")", "attachedsum() relation \"Calc\" is computed; a counter is attached by a stored value")]
    public void Validator_relation_errors(string text, string tail) => Assert.Contains($"Formula \"Muster\": {tail}", Errors(text));
}
