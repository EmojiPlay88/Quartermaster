using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>B20 #103: start entries resume by formula id; a load warns when the current phase's resets did not run on entry. Invented data.</summary>
public class B20ResumeTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b20resume-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public B20ResumeTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static FormulaDef Adds(string id, string name, double n) => new()
    {
        Id = id, Name = name, Text = n.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Outputs = new() { new FormulaOutput { Target = OutputTarget.Global, Property = "marks", Op = OutputOp.Add } },
    };

    /// <summary>Weather's start entries: optionally "Extra" (adds 1), "Weather roll" asked of Red (waits), "Mark" (adds 10).
    /// <paramref name="resetOrders"/>: the global Orders resets when Supply begins.</summary>
    private static RulesPack Pack(string sha, bool withExtra, bool resetOrders = false, bool markFirst = false)
    {
        var p = PhaseFixture.Pack(sha);
        var start = new List<StartEntry>();
        if (withExtra) start.Add(new StartEntry { FormulaId = "f-extra" });
        if (markFirst) start.Add(new StartEntry { FormulaId = "f-mark" });
        start.Add(new StartEntry { FormulaId = "f-weather", AskSideId = "red" });
        start.Add(new StartEntry { FormulaId = "f-mark" });
        return p with
        {
            Format = 4,
            Properties = p.Properties.Concat(new[]
            {
                new PropertyDef { Id = "marks", Name = "Marks", Scope = PropertyScope.Holders, Visibility = Visibility.Public },
                new PropertyDef { Id = "orders", Name = "Orders", Scope = PropertyScope.Holders, Visibility = Visibility.Public, ResetAt = resetOrders ? new() { "ph-supply" } : null },
            }).ToList(),
            Formulas = p.Formulas.Concat(new[] { Adds("f-extra", "Extra", 1), Adds("f-mark", "Mark", 10) }).ToList(),
            Phases = p.Phases.Select(x => x.Id == "ph-weather" ? x with { OnStart = start } : x).ToList(),
        };
    }

    private (ModuleSession S, PhaseController C) Make(Func<string, RulesPack> pack)
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache" + _sessions.Count), Path.Combine(_tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(3, n).ToList());
        s.LoadSetup(s.Model.Setups[0], Difficulty.FullyAuto);
        s.NewRules("t");
        s.UpdateRules(_ => pack(s.Archive.Sha256));
        return (s, new PhaseController(s, (c, _) => c));
    }

    private static double Marks(ModuleSession s) =>
        s.Game!.State.Ledgers.TryGetValue(LedgerKey.Holder(HolderDef.GlobalId), out var g) && g.TryGetValue("marks", out var v) ? v : 0;

    private static void AnswerWeather(ModuleSession s, PhaseController c)
    {
        var run = s.Game!.State.Pending.Single(r => r.FormulaId == "f-weather");
        var trace = s.Runner!.Run(s.Game.State, new RunRequest("f-weather", null, new Dictionary<string, string>(),
            new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>(), null, true) { AskSideId = "red" });
        Assert.True(c.ApplyFormula(run.Id, null, trace, false));
    }

    [Fact]
    public void The_cursor_records_the_waiting_entry_and_a_save_keeps_it()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: true));
        c.Start();
        Assert.Equal(1, Marks(s));
        var cursor = s.Game!.State.StartCursor!;
        Assert.Equal(2, cursor.Next);
        Assert.Equal("f-mark", cursor.NextFormulaId);
        var path = Path.Combine(_tmp, "cursor.qmsave");
        s.SaveNative(path);
        var (s2, _) = Make(sha => Pack(sha, withExtra: true));
        s2.LoadNative(path);
        Assert.Equal("f-mark", s2.Game!.State.StartCursor!.NextFormulaId);
    }

    [Fact]
    public void A_pack_that_removed_an_earlier_entry_still_runs_the_waiting_one()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: true));
        c.Start();
        s.UpdateRules(p => Pack(p.ModuleSha256, withExtra: false));   // "Extra" removed: "Mark" is now entry 2 of 2
        AnswerWeather(s, c);
        Assert.Equal(11, Marks(s));
        Assert.Null(s.Game!.State.StartCursor);
    }

    [Fact]
    public void An_old_cursor_without_an_id_resumes_by_index()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: true));
        c.Start();
        s.Game!.Execute(new SetStartCursor(new StartCursor(s.Game.State.Position!, 2)));   // as an old save stored it
        s.UpdateRules(p => Pack(p.ModuleSha256, withExtra: false));
        AnswerWeather(s, c);
        Assert.Equal(1, Marks(s));   // index 2 is past the entries: counted as done, as before
    }

    [Fact]
    public void A_repeated_formula_resumes_at_its_own_occurrence_after_entries_were_inserted_above()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: false, markFirst: true));   // Mark, Weather (waits), Mark
        c.Start();
        Assert.Equal(10, Marks(s));
        Assert.Equal(1, s.Game!.State.StartCursor!.NextOccurrence);
        s.UpdateRules(p => Pack(p.ModuleSha256, withExtra: true, markFirst: true));   // Extra, Mark, Weather, Mark
        AnswerWeather(s, c);
        Assert.Equal(20, Marks(s));   // only the second Mark ran; the first did not run again
        Assert.Null(s.Game.State.StartCursor);
        Assert.Empty(s.Game.State.Pending);
    }

    private const string ResetWarning =
        "Supply: this game entered the phase before the rules pack reset Orders there, so they were not reset; change them by hand if they should start again.";

    [Fact]
    public void Loading_into_a_phase_entered_before_its_resets_existed_warns()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: false));
        c.Start();
        AnswerWeather(s, c);
        c.Advance();
        Assert.Equal("ph-supply", s.Game!.State.Position!.PhaseId);
        var path = Path.Combine(_tmp, "old.qmsave");
        s.SaveNative(path);
        var (s2, _) = Make(sha => Pack(sha, withExtra: false, resetOrders: true));
        s2.LoadNative(path);
        Assert.Contains(s2.Log.Items, d => d.Severity == DiagnosticSeverity.Warning && d.Message == ResetWarning);
        Assert.Equal("ph-supply", s2.Game!.State.Position!.PhaseId);   // nothing fired, nothing moved
    }

    [Fact]
    public void Loading_into_a_phase_whose_resets_ran_says_nothing()
    {
        var (s, c) = Make(sha => Pack(sha, withExtra: false, resetOrders: true));
        c.Start();
        AnswerWeather(s, c);
        c.Advance();
        var path = Path.Combine(_tmp, "new.qmsave");
        s.SaveNative(path);
        var (s2, _) = Make(sha => Pack(sha, withExtra: false, resetOrders: true));
        s2.LoadNative(path);
        Assert.DoesNotContain(s2.Log.Items, d => d.Message.Contains("were not reset"));
    }
}
