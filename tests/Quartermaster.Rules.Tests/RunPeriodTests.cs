using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

/// <summary>B21 #96: runs() periods "phase" and "stages:N", and runs counted per run key (invented Riverland data).</summary>
public class RunPeriodTests
{
    private sealed class Ctx : IEvalContext
    {
        public readonly List<string> Got = new();
        public Value GetVariable(string name) => name == "Ford" ? Value.Of("0412") : Value.Of(3);
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
        public double Runs(string formulaId, string period) { Got.Add($"{formulaId}|{period}"); return 1; }
        public double RunsBy(string formulaId, string period, string key) { Got.Add($"{formulaId}|{period}|{key}"); return 2; }
    }

    private static double Eval(string text, Ctx c) => Evaluator.Evaluate(Parser.Parse(text), c).Number;

    [Fact]
    public void New_periods_reach_the_context()
    {
        var c = new Ctx();
        Eval("runs(\"f\", \" Phase \")", c);
        Eval("runs(\"f\", \"STAGES:3\")", c);
        Eval("runs(\"f\", \"stages: 12 \")", c);
        Assert.Equal(new[] { "f|phase", "f|stages:3", "f|stages:12" }, c.Got);
    }

    [Theory]
    [InlineData("month")]
    [InlineData("stages:0")]
    [InlineData("stages:1001")]
    [InlineData("stages:2.5")]
    [InlineData("stages:")]
    public void Bad_periods_fail(string period) =>
        Assert.Equal("runs() period must be \"stage\", \"turn\", \"game\", \"phase\" or \"stages:N\"",
            Assert.Throws<EvalError>(() => Eval($"runs(\"f\", \"{period}\")", new Ctx())).Message);

    [Fact]
    public void Keyed_runs_reach_the_context_with_text_keys()
    {
        var c = new Ctx();
        Assert.Equal(2, Eval("runs(\"f\", \"turn\", Ford)", c));
        Eval("runs(\"f\", \"game\", 2 + 1)", c);
        Eval("runs(\"f\", \"stages:2\", \" Ferry \")", c);
        Assert.Equal(new[] { "f|turn|0412", "f|game|3", "f|stages:2|Ferry" }, c.Got);
        Assert.Equal(new[] { "Ford" }, Parser.Variables(Parser.Parse("runs(\"f\", \"turn\", Ford)")));
        Assert.Equal("'runs' takes 1 to 3 arguments, not 4", Assert.Throws<ParseError>(() => Parser.Parse("runs(\"f\", \"turn\", 1, 2)")).Detail);
    }

    [Fact]
    public void Period_parsing()
    {
        Assert.Equal("phase", RunPeriods.Normalise(" PHASE "));
        Assert.Equal("stages:4", RunPeriods.Normalise("Stages: 4"));
        Assert.Null(RunPeriods.Normalise("stages:x"));
        Assert.Equal(4, RunPeriods.StageWindow("stages:4"));
        Assert.Null(RunPeriods.StageWindow("turn"));
    }

    private static RulesPack Pack(params PhaseBlock[] blocks) => new()
    {
        Phases = new()
        {
            new PhaseDef { Id = "ph-dawn", Name = "Dawn" },
            new PhaseDef { Id = "ph-a", Name = "Ferry A" },
            new PhaseDef { Id = "ph-b", Name = "Ferry B" },
            new PhaseDef { Id = "ph-dusk", Name = "Dusk" },
        },
        Blocks = blocks.ToList(),
        Properties = new() { new PropertyDef { Id = "p-str", Name = "Strength", Scope = PropertyScope.Pieces } },
        Formulas = new()
        {
            new FormulaDef { Id = "f-ford", Name = "Ford", Text = "1", RunKey = "hex()" },
            new FormulaDef { Id = "f-plain", Name = "Plain", Text = "1" },
        },
    };

    [Fact]
    public void Stages_block()
    {
        Assert.Null(RunPeriods.StagesBlock(Pack()));
        Assert.Null(RunPeriods.StagesBlock(Pack(new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 0 })));
        Assert.Equal((1, 2, 3), RunPeriods.StagesBlock(Pack(new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 3 })));
        Assert.Null(RunPeriods.StagesBlock(Pack(new PhaseBlock { FirstPhaseId = "ph-dawn", LastPhaseId = "ph-dawn", Count = 2 },
            new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 3 })));
        // a block inside the outer one does not count
        Assert.Equal((0, 2, 2), RunPeriods.StagesBlock(Pack(new PhaseBlock { FirstPhaseId = "ph-dawn", LastPhaseId = "ph-b", Count = 2 },
            new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 3 })));
    }

    private static List<string> Errors(RulesPack p, string text) =>
        RulesValidator.Validate(p with { Formulas = p.Formulas.Append(new FormulaDef { Id = "f-q", Name = "Query", Text = text }).ToList() })
            .Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void Validator()
    {
        var block = new PhaseBlock { FirstPhaseId = "ph-a", LastPhaseId = "ph-b", Count = 3 };
        Assert.Empty(Errors(Pack(block), "runs(\"f-ford\", \"stages:2\", \"0412\") + runs(\"f-plain\", \"phase\")"));
        Assert.Contains("Formula \"Query\": runs() period must be \"stage\", \"turn\", \"game\", \"phase\" or \"stages:N\"", Errors(Pack(), "runs(\"f-plain\", \"month\")"));
        Assert.Contains("Formula \"Query\": runs(): \"stages:N\" needs one block of phases with a fixed number of repeats", Errors(Pack(), "runs(\"f-plain\", \"stages:2\")"));
        Assert.Contains("Formula \"Query\": runs() counts formula \"f-plain\" per key, but it has no run key", Errors(Pack(), "runs(\"f-plain\", \"turn\", 1)"));
        var bad = Pack() with { Formulas = new() { new FormulaDef { Id = "f-ford", Name = "Ford", Text = "1", RunKey = "hex(" } } };
        Assert.Contains(RulesValidator.Validate(bad), i => i.Severity == RulesIssueSeverity.Error && i.Message.StartsWith("Formula \"Ford\": run key"));
    }

    [Fact]
    public void Run_key_cannot_roll()
    {
        // B21 fix M3: the run key is worked out after the run's dice are drawn
        var p = Pack() with { Formulas = new() { new FormulaDef { Id = "f-ford", Name = "Ford", Text = "1", RunKey = "concat(\"k\", dice(1, 6))" } } };
        Assert.Contains(RulesValidator.Validate(p), i => i.Severity == RulesIssueSeverity.Error && i.Message == "Formula \"Ford\": run key cannot use dice()");
    }

    [Fact]
    public void Run_key_round_trips_and_is_omitted_when_null()
    {
        var f = new FormulaDef { Id = "f-ford", Name = "Ford", Text = "1", RunKey = "hex()" };
        Assert.Contains("\"runKey\"", System.Text.Json.JsonSerializer.Serialize(f, RulesPackIo.JsonOptions));
        Assert.DoesNotContain("\"runKey\"", System.Text.Json.JsonSerializer.Serialize(f with { RunKey = null }, RulesPackIo.JsonOptions));
        var pack = Pack() with { Formulas = new() { f, f with { Id = "f-b", RunKey = "  " } } };
        var back = RulesPackIo.FromBytes(RulesPackIo.ToBytes(pack));
        Assert.Equal("hex()", back.Formulas.Single(x => x.Id == "f-ford").RunKey);
        Assert.Null(back.Formulas.Single(x => x.Id == "f-b").RunKey);
    }
}
