using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B16 (wishlist 90): concat() joins text and whole numbers into text (a hex name built from parts); + keeps its meaning.</summary>
public class B16ConcatTests
{
    private sealed class Ctx : IEvalContext
    {
        public readonly Dictionary<string, Value> Vars = new(StringComparer.Ordinal)
        {
            ["Letter"] = Value.Of("Map B"), ["Col"] = Value.Of(4), ["Row"] = Value.Of(12), ["Half"] = Value.Of(2.5), ["Yes"] = Value.Of(true),
        };
        public Value GetVariable(string name) => Vars.TryGetValue(name, out var v) ? v : throw new EvalError($"'{name}' has no value");
        public Value Lookup(string tableName, Value row, Value? col) => throw new EvalError("no tables");
        public IReadOnlyList<int> RollDice(int n, int sides) => throw new EvalError("no dice");
        public bool Has(string property) => false;
        public Value PieceName() => Value.Of("");
        public Value Marker(string key) => Value.Of("");
        public double Distance(string a, string b) => a.Length * 100 + b.Length;
    }

    private static Value Eval(string text) => Evaluator.Evaluate(Parser.Parse(text), new Ctx());
    private static string Error(string text) => Assert.Throws<EvalError>(() => Eval(text)).Message;

    [Fact]
    public void Joins_text_and_whole_numbers()
    {
        var v = Eval("concat(Letter, \" \", \"0\", Col, Row)");
        Assert.Equal(ValueKind.Text, v.Kind);
        Assert.Equal("Map B 0412", v.Text);
        Assert.Equal("-3", Eval("concat(0 - 3)").Text);
        Assert.Equal("7", Eval("concat(3 + 4)").Text);
        Assert.Equal("12", Eval("concat(Row)").Text);
    }

    [Fact]
    public void A_fraction_or_true_false_is_an_error()
    {
        Assert.Equal("concat() joins text and whole numbers, got 2.5", Error("concat(\"A\", Half)"));
        Assert.Equal("concat() joins text and whole numbers, got true/false", Error("concat(\"A\", Yes)"));
    }

    [Fact]
    public void Plus_keeps_its_meaning()
    {
        Assert.Equal("'+' needs numbers, got text", Error("Letter + Col"));
        Assert.Equal(16, Eval("Col + Row").Number);
    }

    [Fact]
    public void Concat_needs_an_argument_and_is_registered()
    {
        Assert.Equal("'concat' takes at least 1 arguments, not 0", Assert.Throws<ParseError>(() => Parser.Parse("concat()")).Detail);
        Assert.Contains("concat", Evaluator.FunctionNames);
    }

    [Fact]
    public void Result_feeds_distance_and_comparison()
    {
        Assert.Equal(904, Eval("distance(concat(Letter, \" \", Col, Row), \"0412\")").Number);   // "Map B 412" (9 letters) and "0412" (4)
        Assert.True(Eval("concat(\"map b \", Col) == \"Map B 4\"").Bool);   // text comparison stays case-insensitive
    }

    [Fact]
    public void Working_shows_the_arguments()
    {
        var e = Parser.Parse("concat(Letter, Col)");
        var w = WorkingLine.Render(e, "concat(Letter, Col)", n => n == "Letter" ? Value.Of("Map B") : Value.Of(4));
        Assert.Equal("concat(Map B, 4)", w);
        Assert.Equal(new[] { "Letter", "Col" }, Parser.Variables(e));
    }

    // ---- validator ----

    private static RulesPack Pack(string text) => new()
    {
        Formulas = new() { new FormulaDef { Id = "f1", Name = "Range", Text = text } },
    };

    private static List<string> Errors(RulesPack p) =>
        RulesValidator.Validate(p, null, null).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void Validator_flags_constant_fraction_or_true_false()
    {
        Assert.Contains("Formula \"Range\": concat() joins text and whole numbers, got 1.5", Errors(Pack("distance(concat(\"A\", 1.5), \"B\")")));
        Assert.Contains("Formula \"Range\": concat() joins text and whole numbers, got true/false", Errors(Pack("concat(\"A\", true) == \"x\"")));
        Assert.Empty(Errors(Pack("distance(concat(\"A\", 1 + 1), \"B\")")));
    }

    [Fact]
    public void Validator_types_a_constant_concat_as_text_for_distance()
    {
        // A constant concat() is text, so distance() accepts it; a number is still refused.
        Assert.DoesNotContain(Errors(Pack("distance(concat(4, 12), \"0412\")")), e => e.Contains("needs hex names as text"));
        Assert.Contains("Formula \"Range\": distance() needs hex names as text", Errors(Pack("distance(412, \"0412\")")));
    }
}
