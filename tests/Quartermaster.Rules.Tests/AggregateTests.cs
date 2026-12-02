using Quartermaster.Rules.Expr;

namespace Quartermaster.Rules.Tests;

public class AggregateTests
{
    private sealed class Ctx : IEvalContext
    {
        public readonly List<(string Fn, string? Property, string? Filter)> Calls = new();
        public Value GetVariable(string name) => Value.Of(7);
        public Value Lookup(string tableName, Value row, Value? col) => Value.Of(1);
        public IReadOnlyList<int> RollDice(int n, int sides) => new[] { 1 };
        public bool Has(string property) => true;
        public Value PieceName() => Value.Of("x");
        public Value Marker(string key) => Value.Of("x");
        public Value Aggregate(string fn, string? property, string? filter) { Calls.Add((fn, property, filter)); return Value.Of(42); }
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

    private static string ParseError_(string text) => Assert.Throws<ParseError>(() => Parser.Parse(text)).Detail;

    [Theory]
    [InlineData("sum(Trucks, \"side() == 1\")")]
    [InlineData("sum(Trucks, \"\")")]
    [InlineData("countof(\"\")")]
    [InlineData("maxof(Trucks, \"a\")")]
    [InlineData("minof(Trucks, \"a\")")]
    [InlineData("hexsum(Trucks)")]
    [InlineData("hexsum(Trucks, \"a\")")]
    [InlineData("hexcount()")]
    [InlineData("hexcount(\"a\")")]
    [InlineData("hexmax(Trucks)")]
    [InlineData("hexmax(Trucks, \"a\")")]
    [InlineData("hexmin(Trucks)")]
    [InlineData("hexmin(Trucks, \"a\")")]
    [InlineData("attachedsum(Trucks)")]
    [InlineData("attachedsum(Trucks, \"a\")")]
    [InlineData("attachedcount()")]
    [InlineData("attachedcount(\"a\")")]
    [InlineData("attachedmax(Trucks)")]
    [InlineData("attachedmin(Trucks, \"a\")")]
    [InlineData("SUM(Trucks, \"a\")")]
    public void Parses(string text) => Parser.Parse(text);

    [Theory]
    [InlineData("sum(Trucks)", "'sum' takes 2 arguments, not 1")]
    [InlineData("countof()", "'countof' takes 1 argument, not 0")]
    [InlineData("countof(\"a\", \"b\")", "'countof' takes 1 argument, not 2")]
    [InlineData("maxof(Trucks)", "'maxof' takes 2 arguments, not 1")]
    [InlineData("minof(Trucks, \"a\", \"b\")", "'minof' takes 2 arguments, not 3")]
    [InlineData("hexsum()", "'hexsum' takes 1 to 2 arguments, not 0")]
    [InlineData("hexcount(\"a\", \"b\")", "'hexcount' takes 0 to 1 arguments, not 2")]
    [InlineData("hexmax()", "'hexmax' takes 1 to 2 arguments, not 0")]
    [InlineData("hexmin(Trucks, \"a\", \"b\")", "'hexmin' takes 1 to 2 arguments, not 3")]
    [InlineData("attachedsum()", "'attachedsum' takes 1 to 3 arguments, not 0")]
    [InlineData("attachedcount(\"a\", \"b\", \"c\")", "'attachedcount' takes 0 to 2 arguments, not 3")]
    [InlineData("attachedmax()", "'attachedmax' takes 1 to 3 arguments, not 0")]
    [InlineData("attachedmin(Trucks, \"a\", \"b\", \"c\")", "'attachedmin' takes 1 to 3 arguments, not 4")]
    public void Arity_errors(string text, string message) => Assert.Equal(message, ParseError_(text));

    [Theory]
    [InlineData("sum(\"Trucks\", \"a\")", "sum needs a property name")]
    [InlineData("sum(1, \"a\")", "sum needs a property name")]
    [InlineData("maxof(Trucks + 1, \"a\")", "maxof needs a property name")]
    [InlineData("minof(1, \"a\")", "minof needs a property name")]
    [InlineData("hexsum(\"a\")", "hexsum needs a property name")]
    [InlineData("hexmax(1)", "hexmax needs a property name")]
    [InlineData("hexmin(\"a\", \"b\")", "hexmin needs a property name")]
    [InlineData("sum(Trucks, Fuel)", "sum needs a text filter")]
    [InlineData("sum(Trucks, 1 + 1)", "sum needs a text filter")]
    [InlineData("countof(Fuel)", "countof needs a text filter")]
    [InlineData("maxof(Trucks, Fuel)", "maxof needs a text filter")]
    [InlineData("minof(Trucks, 3)", "minof needs a text filter")]
    [InlineData("hexsum(Trucks, Fuel)", "hexsum needs a text filter")]
    [InlineData("hexcount(Fuel)", "hexcount needs a text filter")]
    [InlineData("hexmax(Trucks, 2)", "hexmax needs a text filter")]
    [InlineData("hexmin(Trucks, Fuel)", "hexmin needs a text filter")]
    [InlineData("attachedsum(\"a\")", "attachedsum needs a property name")]
    [InlineData("attachedmax(1)", "attachedmax needs a property name")]
    [InlineData("attachedsum(Trucks, Fuel)", "attachedsum needs a text filter")]
    [InlineData("attachedcount(Fuel)", "attachedcount needs a text filter")]
    [InlineData("attachedmin(Trucks, 2)", "attachedmin needs a text filter")]
    public void Argument_kind_errors(string text, string message) => Assert.Equal(message, ParseError_(text));

    [Fact]
    public void Variables_exclude_property_names_and_filters()
    {
        Assert.Equal(new[] { "Fuel" }, Parser.Variables(Parser.Parse("sum(Trucks, \"Steps > 1\") + Fuel")));
        Assert.Equal(new[] { "A" }, Parser.Variables(Parser.Parse("hexsum(Trucks) + countof(\"x\") + hexcount() + maxof(Steps, \"\") + hexmin(Steps, \"y\") + A")));
        Assert.Empty(Parser.Variables(Parser.Parse("minof(Trucks, \"\") + hexmax(Trucks, \"\")")));
    }

    [Fact]
    public void Evaluator_dispatches_to_the_context()
    {
        var c = new Ctx();
        Assert.Equal(42, Evaluator.Evaluate(Parser.Parse("sum(Trucks, \"side() == 1\")"), c).Number);
        Evaluator.Evaluate(Parser.Parse("countof(\"\")"), c);
        Evaluator.Evaluate(Parser.Parse("maxof(Trucks, \"a\")"), c);
        Evaluator.Evaluate(Parser.Parse("minof(Trucks, \"b\")"), c);
        Evaluator.Evaluate(Parser.Parse("hexsum(Trucks)"), c);
        Evaluator.Evaluate(Parser.Parse("hexsum(Trucks, \"c\")"), c);
        Evaluator.Evaluate(Parser.Parse("hexcount()"), c);
        Evaluator.Evaluate(Parser.Parse("hexcount(\"d\")"), c);
        Evaluator.Evaluate(Parser.Parse("hexmax(Trucks)"), c);
        Evaluator.Evaluate(Parser.Parse("hexmin(Trucks, \"e\")"), c);
        Evaluator.Evaluate(Parser.Parse("attachedsum(Trucks)"), c);
        Evaluator.Evaluate(Parser.Parse("attachedcount(\"f\")"), c);
        Evaluator.Evaluate(Parser.Parse("attachedmax(Trucks, \"g\")"), c);
        Evaluator.Evaluate(Parser.Parse("attachedmin(Trucks)"), c);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("sum", "Trucks", "side() == 1"), ("countof", null, ""), ("maxof", "Trucks", "a"), ("minof", "Trucks", "b"),
            ("hexsum", "Trucks", null), ("hexsum", "Trucks", "c"), ("hexcount", null, null), ("hexcount", null, "d"),
            ("hexmax", "Trucks", null), ("hexmin", "Trucks", "e"),
            ("attachedsum", "Trucks", null), ("attachedcount", null, "f"), ("attachedmax", "Trucks", "g"), ("attachedmin", "Trucks", null),
        }, c.Calls);
    }

    [Theory]
    [InlineData("sum(Trucks, \"a\")", "sum")]
    [InlineData("countof(\"a\")", "countof")]
    [InlineData("maxof(Trucks, \"a\")", "maxof")]
    [InlineData("minof(Trucks, \"a\")", "minof")]
    [InlineData("hexsum(Trucks)", "hexsum")]
    [InlineData("hexcount()", "hexcount")]
    [InlineData("hexmax(Trucks)", "hexmax")]
    [InlineData("hexmin(Trucks)", "hexmin")]
    [InlineData("attachedsum(Trucks)", "attachedsum")]
    [InlineData("attachedcount()", "attachedcount")]
    [InlineData("attachedmax(Trucks)", "attachedmax")]
    [InlineData("attachedmin(Trucks)", "attachedmin")]
    public void Default_context_is_not_available(string text, string fn)
    {
        var e = Assert.Throws<EvalError>(() => Evaluator.Evaluate(Parser.Parse(text), new PlainCtx()));
        Assert.Equal($"{fn}() is not available here", e.Message);
    }

    [Fact]
    public void Result_is_the_contexts_value_in_arithmetic()
        => Assert.Equal(44, Evaluator.Evaluate(Parser.Parse("sum(Trucks, \"\") + 2"), new Ctx()).Number);

    [Fact]
    public void Functions_are_listed()
    {
        foreach (var n in new[] { "sum", "countof", "maxof", "minof", "hexsum", "hexcount", "hexmax", "hexmin", "attachedsum", "attachedcount", "attachedmax", "attachedmin" })
            Assert.Contains(n, Evaluator.FunctionNames);
    }

    // ---- working line and layout ----

    private static string Work(string f) => WorkingLine.Render(Parser.Parse(f), f, n => n == "Fuel" ? Value.Of(3) : null);

    [Fact]
    public void WorkingLine_prints_property_name_and_filter()
    {
        Assert.Equal("sum(Trucks, \"side() == 1\") + 3", Work("sum(Trucks, \"side() == 1\") + Fuel"));
        Assert.Equal("countof(\"\")", Work("countof(\"\")"));
        Assert.Equal("hexmax(Trucks)", Work("hexmax(Trucks)"));
        Assert.Equal("hexcount()", Work("hexcount()"));
        Assert.Equal("hexmin(Trucks, \"x\")", Work("hexmin(Trucks, \"x\")"));
        Assert.Equal("attachedsum(Trucks) + 3", Work("attachedsum(Trucks) + Fuel"));
        Assert.Equal("attachedcount()", Work("attachedcount()"));
    }

    /// <summary>The text with each backtick turned into a backslash (keeps the escapes readable).</summary>
    private static string B(string text) => text.Replace('`', (char)92);

    [Fact]
    public void WorkingLine_reescapes_filter_text()
    {
        // The filter holds a quote and a backslash; printed, it must read back as the same text literal.
        var f = B("""sum(Trucks, "name() == `"A``B`"") + Fuel""");
        var work = Work(f);
        Assert.Equal(B("""sum(Trucks, "name() == `"A``B`"") + 3"""), work);
        var call = Assert.IsType<Call>(Assert.IsType<Binary>(Parser.Parse(work)).Left);
        Assert.Equal(B("""name() == "A`B" """).TrimEnd(), ExprFacts.AggregateArgs(call).Filter);
        Assert.Equal(B("""has("A`"B")"""), Work(B("""has("A`"B")""")));   // any text literal
    }

    [Fact]
    public void Layout_reescapes_filter_text()
    {
        var f = new FormulaDef { Id = "f1", Name = "F", Text = B("""countof("name() == `"A``B`"")""") };
        var m = FormulaLayout.Build(f, Pack());
        Assert.Equal(new TextItem(B("""countof("name() == `"A``B`"")""")), Assert.Single(m.Main));
    }

    private static RulesPack Pack() => new()
    {
        Properties = new() { new PropertyDef { Id = "p1", Name = "Trucks", Scope = PropertyScope.Pieces } },
    };

    [Fact]
    public void Layout_property_name_is_not_a_box()
    {
        var f = new FormulaDef
        {
            Id = "f1", Name = "F", Text = "sum(Trucks, \"a\") + hexcount() + Fuel",
            Bindings = new() { new VariableBinding { Variable = "Fuel", Kind = BindingKind.Input } },
        };
        var m = FormulaLayout.Build(f, Pack());
        Assert.Equal(new TextItem("sum(Trucks, \"a\") + hexcount() + "), m.Main[0]);
        Assert.Equal("Fuel", Assert.IsType<BoxItem>(m.Main[1]).Variable);
        Assert.Equal(2, m.Main.Count);
        Assert.Empty(m.SubRows);
    }

    // ---- validator ----

    private static RulesPack ValPack() => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p1", Name = "Trucks", Scope = PropertyScope.Pieces },
            new PropertyDef { Id = "p2", Name = "Supply", Scope = PropertyScope.Holders },
        },
    };

    private static List<RulesIssue> Check(FormulaDef f) => RulesValidator.Validate(ValPack() with { Formulas = new() { f } }).ToList();
    private static FormulaDef F(string text, string? applies = null) => new() { Id = "f1", Name = "Reserve", Text = text, AppliesTo = applies };

    [Fact]
    public void Validator_accepts_good_aggregates()
    {
        Assert.Empty(Check(F("sum(Trucks, \"\") + countof(\"Trucks > 1\") + maxof(Trucks, \"\") + minof(Trucks, \"\") + hexsum(Trucks) + hexcount() + hexmax(Trucks, \"\") + hexmin(Trucks)")));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("maxof")]
    [InlineData("minof")]
    public void Validator_unknown_property_whole_game(string fn)
    {
        var i = Assert.Single(Check(F($"{fn}(Nope, \"\")")));
        Assert.Equal(RulesIssueSeverity.Error, i.Severity);
        Assert.Equal($"Formula \"Reserve\": {fn}() names unknown property \"Nope\"", i.Message);
    }

    [Theory]
    [InlineData("hexsum(Nope)", "hexsum")]
    [InlineData("hexmax(Nope, \"\")", "hexmax")]
    [InlineData("hexmin(Nope)", "hexmin")]
    public void Validator_unknown_property_hex(string text, string fn)
        => Assert.Equal($"Formula \"Reserve\": {fn}() names unknown property \"Nope\"", Assert.Single(Check(F(text))).Message);

    [Theory]
    [InlineData("sum(Trucks, \"1 +\")", "sum")]
    [InlineData("countof(\"(\")", "countof")]
    [InlineData("hexcount(\"1 +\")", "hexcount")]
    public void Validator_filter_does_not_parse(string text, string fn)
    {
        var i = Assert.Single(Check(F(text)));
        Assert.StartsWith($"Formula \"Reserve\": the filter of {fn}() does not parse: ", i.Message);
        Assert.Equal(RulesIssueSeverity.Error, i.Severity);
    }

    [Fact]
    public void Validator_filter_with_unknown_property_is_reported()
        => Assert.Equal("Formula \"Reserve\": the filter of countof() refers to unknown property \"Nope\"",
            Assert.Single(Check(F("countof(\"Nope > 1\")"))).Message);

    [Fact]
    public void Validator_property_and_filter_are_not_unbound_variables()
        => Assert.Empty(Check(F("sum(Trucks, \"Trucks > 1\")")));

    [Fact]
    public void Validator_each_problem_reported_once()
        => Assert.Single(Check(F("sum(Nope, \"\") + sum(Nope, \"\")")));

    [Fact]
    public void Validator_applies_to_filter_checks_aggregates()
    {
        var i = Assert.Single(Check(F("1", "sum(Nope, \"\") > 1")));
        Assert.Equal("Formula \"Reserve\": applies-to sum() names unknown property \"Nope\"", i.Message);
    }

    [Fact]
    public void Validator_alert_condition_checks_aggregates()
    {
        var a = new AlertDef { Id = "a1", Name = "Low", Condition = "countof(\"1 +\") < 3", Message = "m" };
        var i = Assert.Single(RulesValidator.Validate(ValPack() with { Alerts = new() { a } }));
        Assert.StartsWith("Alert \"Low\": condition the filter of countof() does not parse: ", i.Message);
    }

    [Fact]
    public void Validator_phase_condition_allows_whole_game_forbids_hex()
    {
        RulesPack P(string cond) => ValPack() with { Phases = new() { new PhaseDef { Id = "ph1", Name = "Supply", Condition = cond } } };
        Assert.Empty(RulesValidator.Validate(P("sum(Trucks, \"\") > 3 and countof(\"Trucks > 1\") > 0")));
        Assert.Empty(RulesValidator.Validate(P("countof(\"hexcount() > 1\") > 0")));   // a hex one inside a filter tests each piece
        Assert.Equal("Phase \"Supply\": condition may not use hexsum()", Assert.Single(RulesValidator.Validate(P("hexsum(Trucks) > 3"))).Message);
        Assert.Equal("Phase \"Supply\": condition sum() names unknown property \"Nope\"", Assert.Single(RulesValidator.Validate(P("sum(Nope, \"\") > 3"))).Message);
        Assert.Contains(RulesValidator.Validate(P("maxof(Trucks, \"1 +\") > 3")), i => i.Message.StartsWith("Phase \"Supply\": condition the filter of maxof() does not parse: "));
    }

    [Theory]
    [InlineData("sum(Supply, \"\")", "sum")]
    [InlineData("hexmin(Supply)", "hexmin")]
    public void Validator_holder_property_is_not_a_piece_property(string text, string fn)
        => Assert.Equal($"Formula \"Reserve\": {fn}() needs a piece property, not \"Supply\"", Assert.Single(Check(F(text))).Message);

    [Fact]
    public void Validator_side_unit_filter_refuses_hex_aggregates()
    {
        var side = new SideDef { Id = "red", Name = "Red", UnitFilter = "hexcount() > 1 and countof(\"hexsum(Trucks) > 0\") >= 0" };
        var msgs = RulesValidator.Validate(ValPack() with { Sides = new() { side } }).Select(i => i.Message).ToList();
        Assert.Equal(new[] { "Side \"Red\": hexcount() is not available in a side's unit filter", "Side \"Red\": hexsum() is not available in a side's unit filter" }, msgs);
        Assert.Empty(RulesValidator.Validate(ValPack() with { Sides = new() { side with { UnitFilter = "countof(\"Trucks > 1\") > 0" } } }));
    }

    [Fact]
    public void Validator_property_applies_to_refuses_hex_aggregates()
    {
        var pack = ValPack();
        pack.Properties.Add(new PropertyDef { Id = "p3", Name = "Ammo", Scope = PropertyScope.Pieces, AppliesTo = "hexsum(Trucks) > 1" });
        Assert.Equal("Property \"Ammo\": hexsum() is not available in a property's applies-to", Assert.Single(RulesValidator.Validate(pack)).Message);
    }

    // ---- hidden data ----

    private static RulesPack MaskPack() => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "p1", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "p2", Name = "Fuel", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
        },
    };

    [Theory]
    [InlineData("sum", "Trucks", "")]
    [InlineData("sum", "Trucks", "map() == \"Reserve\"")]
    [InlineData("maxof", "Trucks", "Trucks > 1")]
    [InlineData("hexsum", "Trucks", null)]
    public void Public_aggregate_hidden_only_when_pieces_may_hide(string fn, string property, string? filter)
    {
        Assert.False(FormulaVariables.AggregateCallHidden(MaskPack(), fn, property, filter, piecesMayHide: false));
        Assert.True(FormulaVariables.AggregateCallHidden(MaskPack(), fn, property, filter, piecesMayHide: true));
        var f = new FormulaDef { Id = "f", Name = "F", Text = $"{fn}({property}{(filter == null ? "" : ", \"" + filter.Replace("\"", "\\\"") + "\"")})" };
        Assert.False(FormulaVariables.AggregateReadsHidden(MaskPack(), f, piecesMayHide: false));
        Assert.True(FormulaVariables.AggregateReadsHidden(MaskPack(), f, piecesMayHide: true));
    }

    [Theory]
    [InlineData("sum", "Fuel", "")]
    [InlineData("countof", null, "")]
    [InlineData("sum", "Trucks", "Fuel > 1")]
    [InlineData("sum", "Trucks", "1 +")]
    public void Hidden_aggregate_hidden_either_way(string fn, string? property, string filter)
    {
        Assert.True(FormulaVariables.AggregateCallHidden(MaskPack(), fn, property, filter, piecesMayHide: false));
        Assert.True(FormulaVariables.AggregateCallHidden(MaskPack(), fn, property, filter, piecesMayHide: true));
    }

    /// <summary>B11: the Riverland-style pack of the static reasons (invented): Trucks Public, Reserve Private, Stores a holder property,
    /// Lifted Public but computed from Reserve, Keyed keyed by hex, table Costs overridden by the Private Secret.</summary>
    private static RulesPack StaticPack(string? unitFilter = null) => new()
    {
        Sides = new()
        {
            new SideDef { Id = "north", Name = "Northern League", UnitFilter = unitFilter ?? "startsWith(name(), \"NL\")" },
            new SideDef { Id = "south", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"SC\")" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "trucks", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "reserve", Name = "Reserve", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            new PropertyDef { Id = "stores", Name = "Stores", Scope = PropertyScope.Holders, Visibility = Visibility.Private },
            new PropertyDef { Id = "lifted", Name = "Lifted", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "Reserve * 2" },
            new PropertyDef { Id = "secret", Name = "Secret", Scope = PropertyScope.Pieces, Visibility = Visibility.Private, OverridesTable = "costs" },
        },
        Holders = new() { new HolderDef { Id = "depot", Name = "Depot", SideId = "north" } },
        Tables = new() { new TableDef { Id = "costs", Name = "Costs", Kind = TableKind.OneD, RowKeys = { "Raft A" }, ColumnKeys = { "Cost" }, Cells = { new() { "5" } } } },
    };

    [Theory]
    [InlineData("sum", "Trucks", "holder(Depot, Stores) > 0")]
    [InlineData("countof", null, "sum(Trucks, \"\") > 0")]
    [InlineData("countof", null, "keyed(Trucks, hex()) > 0")]
    [InlineData("sum", "Trucks", "lookup(Costs, name()) > 3")]
    [InlineData("sum", "Trucks", "side() == ")]
    [InlineData("sum", "Lifted", "side() == \"Northern League\"")]
    [InlineData("countof", null, "Lifted > 0")]
    [InlineData("sum", "Stores", "")]
    [InlineData("sum", "Nope", "")]
    [InlineData("sum", null, "")]
    public void Static_hidden_reasons(string fn, string? property, string filter) =>
        Assert.True(FormulaVariables.AggregateCallStaticHidden(StaticPack(), fn, property, filter));

    [Fact]
    public void Static_hidden_not_for_side_first_private_read()
    {
        Assert.False(FormulaVariables.AggregateCallStaticHidden(StaticPack(), "countof", null, "side() == \"Northern League\" and Reserve > 4"));
        Assert.False(FormulaVariables.AggregateCallStaticHidden(StaticPack(), "sum", "Reserve", "side() == \"Northern League\""));
        Assert.False(FormulaVariables.AggregateCallStaticHidden(StaticPack(), "hexsum", "Trucks", null));
        Assert.False(FormulaVariables.AggregateCallStaticHidden(StaticPack(), "countof", null, ""));
        // a side's unit filter reading hidden data: side() on a view may differ from the host's
        Assert.True(FormulaVariables.AggregateCallStaticHidden(StaticPack("Reserve > 2"), "countof", null, "side() == \"Northern League\""));
    }

    [Fact]
    public void Applies_to_reading_hidden_makes_a_public_filter_read_hidden()
    {
        var pack = StaticPack();
        pack.Properties[0] = pack.Properties[0] with { AppliesTo = "Reserve > 4" };   // Trucks Public, applies where the Private Reserve > 4
        Assert.True(PropertyFacts.AppliesToReadsHidden(pack, pack.PropertyByName("Trucks")));
        Assert.True(FormulaVariables.FilterMayHide(pack, "Trucks == 0"));
        Assert.True(FormulaVariables.AggregateCallHidden(pack, "sum", "Trucks", "Trucks == 0", piecesMayHide: false));
        Assert.False(FormulaVariables.AggregateCallHidden(pack, "sum", "Trucks", "", piecesMayHide: false));   // a stored value ignores applies-to
        // nested: Cargo is Public and applies where Reserve > 4; Trucks applies through Cargo
        var nested = StaticPack();
        nested.Properties[0] = nested.Properties[0] with { AppliesTo = "Cargo >= 0" };
        nested.Properties.Add(new PropertyDef { Id = "cargo", Name = "Cargo", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, AppliesTo = "Reserve > 4" });
        Assert.True(PropertyFacts.AppliesToReadsHidden(nested, nested.PropertyByName("Trucks")));
        // a cycle and an unknown name fail closed; a global or a public applies-to is fine
        var cyc = StaticPack();
        cyc.Properties[0] = cyc.Properties[0] with { AppliesTo = "Trucks > 0" };
        Assert.True(PropertyFacts.AppliesToReadsHidden(cyc, cyc.PropertyByName("Trucks")));
        var unknown = StaticPack();
        unknown.Properties[0] = unknown.Properties[0] with { AppliesTo = "Nope > 0" };
        Assert.True(PropertyFacts.AppliesToReadsHidden(unknown, unknown.PropertyByName("Trucks")));
        var fine = StaticPack();
        fine.Properties[0] = fine.Properties[0] with { AppliesTo = "startsWith(name(), \"NL\") and Stores >= 0" };
        Assert.False(PropertyFacts.AppliesToReadsHidden(fine, fine.PropertyByName("Trucks")));
        Assert.False(PropertyFacts.AppliesToReadsHidden(StaticPack(), StaticPack().PropertyByName("Trucks")));
    }
    // ---- B11: warning for a Private read before side() ----

    private static RulesPack WarnPack(bool twoSides = true) => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "trucks", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "reserve", Name = "Reserve", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
            new PropertyDef { Id = "tally", Name = "Tally", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
        },
        Sides = twoSides
            ? new() { new SideDef { Id = "north", Name = "Northern League" }, new SideDef { Id = "south", Name = "Southern Compact" } }
            : new() { new SideDef { Id = "north", Name = "Northern League" } },
    };

    private static List<RulesIssue> WarnsFor(string filter, bool twoSides = true) =>
        RulesValidator.Validate(WarnPack(twoSides) with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Pact", Text = $"countof(\"{filter.Replace("\"", "\\\"")}\")" } } })
            .Where(i => i.Message.Contains("before its side() test")).ToList();

    [Fact]
    public void Private_read_before_side_warns()
    {
        var w = Assert.Single(WarnsFor("Reserve > 4 and side() == \"Northern League\""));
        Assert.Equal(RulesIssueSeverity.Warning, w.Severity);
        Assert.Equal("Formula \"Pact\": countof() filter reads Private property \"Reserve\" before its side() test, so players who do not hold every side see the result as hidden", w.Message);
    }

    [Fact] public void Side_first_no_warning() => Assert.Empty(WarnsFor("side() == \"Northern League\" and Reserve > 4"));
    [Fact] public void No_side_call_no_warning() => Assert.Empty(WarnsFor("Reserve > 4"));
    [Fact] public void One_side_pack_no_warning() => Assert.Empty(WarnsFor("Reserve > 4 and side() == \"Northern League\"", twoSides: false));

    [Fact]
    public void Or_left_private_read_warns()
    {
        var w = Assert.Single(WarnsFor("Tally > 0 or side() == \"Northern League\""));
        Assert.Contains("\"Tally\"", w.Message);
    }

    [Fact]
    public void Warning_not_an_error()
    {
        var issues = RulesValidator.Validate(WarnPack() with { Formulas = new() { new FormulaDef { Id = "f1", Name = "Pact", Text = "countof(\"Reserve > 4 and side() == 1\")" } } });
        Assert.DoesNotContain(issues, i => i.Severity == RulesIssueSeverity.Error);
        Assert.Contains(issues, i => i.Severity == RulesIssueSeverity.Warning && i.Message.Contains("before its side() test"));
        Assert.Null(ExprFacts.PrivateReadBeforeSide(WarnPack(), Parser.Parse("Trucks > 1 and side() == 1")));
    }
}
