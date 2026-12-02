using System.IO.Compression;
using Quartermaster.Rules;

namespace Quartermaster.Rules.Tests;

/// <summary>B18: a schedule row's check formula (#110) and formula list (#111): old pack bytes, round trip, load normalisation, validator.
/// Invented Riverland data.</summary>
public class B18ScheduleModelTests
{
    /// <summary>A format-4 pack with schedule rows and none of the B18 fields, as written before B18; its SHA-256 was pinned then.</summary>
    private static RulesPack Old() => new()
    {
        Format = 4, Id = "riverland", Name = "Riverland", ModuleSha256 = "abc123",
        Phases = new() { new PhaseDef { Id = "ph1", Name = "Supply" } },
        Formulas = new() { new FormulaDef { Id = "f1", Name = "Muster", Text = "1" } },
        Schedule = new()
        {
            new ScheduleRow { Id = "sched-1", Turn = 3, Stage = 2, PhaseId = "ph1", Piece = "has(Strength)", Action = ScheduleAction.Leave, ZoneMapId = "m1", FormulaId = "f1", Label = "Boats leave" },
            new ScheduleRow { Id = "sched-2", Turn = 4, PhaseId = "ph1", Piece = "true", ZoneMapId = "m1" },
        },
    };

    private const string OldSha256 = "b3a8892dc61930847a74ed805bc6ce76ecea6527768d89caecd90d02eb4ede06";

    private static string PackJson(byte[] zipBytes)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes));
        using var r = new StreamReader(zip.GetEntry("pack.json")!.Open());
        return r.ReadToEnd();
    }

    private static RulesPack RoundTrip(RulesPack p) => RulesPackIo.FromBytes(RulesPackIo.ToBytes(p));

    [Fact]
    public void Old_pack_keeps_bytes_and_sha()
    {
        var bytes = RulesPackIo.ToBytes(Old());
        var json = PackJson(bytes);
        Assert.DoesNotContain("checkFormulaId", json);
        Assert.DoesNotContain("formulaIds", json);
        Assert.Equal(OldSha256, RulesPackIo.ComputeSha256(Old()));
        var back = RulesPackIo.FromBytes(bytes);
        Assert.Equal(OldSha256, RulesPackIo.ComputeSha256(back));
        Assert.Equal(json, PackJson(RulesPackIo.ToBytes(back)));
        Assert.Equal(4, RulesPackIo.CurrentFormat);
    }

    // ---- #110 check formula ----

    [Fact]
    public void Check_formula_round_trips_and_blank_becomes_null()
    {
        var p = Old() with { Schedule = new() { Old().Schedule![0] with { CheckFormulaId = "f1" } } };
        Assert.Contains("\"checkFormulaId\": \"f1\"", PackJson(RulesPackIo.ToBytes(p)));
        Assert.Equal("f1", RoundTrip(p).Schedule![0].CheckFormulaId);
        var blank = Old() with { Schedule = new() { Old().Schedule![0] with { CheckFormulaId = "  " } } };
        Assert.Null(RoundTrip(blank).Schedule![0].CheckFormulaId);
    }

    private static RulesPack Val(ScheduleRow row) => new()
    {
        Id = "pk", Name = "Riverland",
        Properties = new() { new PropertyDef { Id = "p2", Name = "Strength", Scope = PropertyScope.Pieces } },
        Phases = new() { new PhaseDef { Id = "a", Name = "A" } },
        Formulas = new()
        {
            new FormulaDef { Id = "f1", Name = "Muster", Text = "1" },
            new FormulaDef { Id = "f-ready", Name = "Ready", Text = "1", Precondition = "S > 1", RefusalMessage = "Too weak",
                Bindings = new() { new VariableBinding { Variable = "S", Kind = BindingKind.Unit, Property = "p2" } } },
        },
        Schedule = new() { row },
    };

    private static ScheduleRow VRow() => new() { Id = "r", Turn = 2, PhaseId = "a", Piece = "has(Strength)", ZoneMapId = "reserve", Action = ScheduleAction.Leave };

    private static List<RulesIssue> Issues(ScheduleRow row) => RulesValidator.Validate(Val(row), new[] { "reserve" }).ToList();

    private static List<string> Errs(ScheduleRow row) => Issues(row).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    private static List<string> Warns(ScheduleRow row) => Issues(row).Where(i => i.Severity == RulesIssueSeverity.Warning).Select(i => i.Message).ToList();

    [Fact]
    public void Validator_check_formula()
    {
        Assert.Empty(Issues(VRow() with { CheckFormulaId = "f-ready" }));
        Assert.Contains("Schedule row 1: check formula \"zz\" does not exist", Errs(VRow() with { CheckFormulaId = "zz" }));
        Assert.Contains("Schedule row 1: only a Leave row can have a check formula",
            Errs(VRow() with { Action = ScheduleAction.Arrive, CheckFormulaId = "f-ready" }));
        Assert.Contains("Schedule row 1: check formula \"Muster\" has no precondition, so it never refuses a counter",
            Warns(VRow() with { CheckFormulaId = "f1" }));
        Assert.Empty(Errs(VRow() with { ZoneMapId = null, CheckFormulaId = "f-ready" }));   // a deleting row may check
    }
    // ---- #111 formula list ----

    [Fact]
    public void Formula_list_round_trips_cleaned_and_empty_becomes_null()
    {
        var p = Old() with { Schedule = new() { Old().Schedule![1] with { FormulaIds = new() { " f1 ", "", "f2", "f1" } } } };
        var back = RoundTrip(p).Schedule![0];
        Assert.Equal(new[] { "f1", "f2", "f1" }, back.FormulaIds);   // trimmed, blanks dropped, order and repeats kept
        Assert.Contains("\"formulaIds\": [", PackJson(RulesPackIo.ToBytes(RoundTrip(p))));
        var empty = Old() with { Schedule = new() { Old().Schedule![1] with { FormulaIds = new() { " ", "" } } } };
        Assert.Null(RoundTrip(empty).Schedule![0].FormulaIds);
        Assert.DoesNotContain("formulaIds", PackJson(RulesPackIo.ToBytes(RoundTrip(empty))));
    }

    [Fact]
    public void Run_formula_ids_list_wins_then_single()
    {
        var r = new ScheduleRow { Id = "r" };
        Assert.Empty(r.RunFormulaIds());
        Assert.Equal(new[] { "f1" }, (r with { FormulaId = "f1" }).RunFormulaIds());
        Assert.Equal(new[] { "f2", "f3" }, (r with { FormulaId = "f1", FormulaIds = new() { "f2", " ", "f3" } }).RunFormulaIds());
        Assert.Equal(new[] { "f1" }, (r with { FormulaId = "f1", FormulaIds = new() { " " } }).RunFormulaIds());
    }

    [Fact]
    public void Validator_formula_list()
    {
        Assert.Empty(Issues(VRow() with { FormulaIds = new() { "f1", "f-ready" } }));
        Assert.Contains("Schedule row 1: formula \"zz\" does not exist", Errs(VRow() with { FormulaIds = new() { "f1", "zz" } }));
        Assert.Contains("Schedule row 1: has both a formula and a formula list; the list is used",
            Errs(VRow() with { FormulaId = "f1", FormulaIds = new() { "f1", "f-ready" } }));
        Assert.Contains("Schedule row 1: deletes its counters, so it cannot run a formula on them; give it a zone map",
            Errs(VRow() with { ZoneMapId = null, FormulaIds = new() { "f1" } }));
    }

    [Fact]
    public void Validator_warns_when_a_check_reads_a_hidden_value()
    {
        // Review M4: whether a counter leaves is public, so a check reading a value some side cannot see tells every player its result.
        const string Msg = "Schedule row 1: check formula \"Ready\" reads a value some side cannot see; whether a counter leaves shows every player the check's result";
        RulesPack Sided(Visibility v) => Val(VRow() with { CheckFormulaId = "f-ready" }) with
        {
            Sides = new() { new SideDef { Id = "north", Name = "North" }, new SideDef { Id = "south", Name = "South" } },
            Properties = new() { new PropertyDef { Id = "p2", Name = "Strength", Scope = PropertyScope.Pieces, Visibility = v } },
        };
        List<string> W(RulesPack p) => RulesValidator.Validate(p, new[] { "reserve" }).Where(i => i.Severity == RulesIssueSeverity.Warning).Select(i => i.Message).ToList();
        Assert.Contains(Msg, W(Sided(Visibility.Private)));
        Assert.DoesNotContain(Msg, W(Sided(Visibility.Public)));
        Assert.DoesNotContain(Msg, W(Val(VRow() with { CheckFormulaId = "f-ready" })));   // no sides: nothing is hidden
    }
}
