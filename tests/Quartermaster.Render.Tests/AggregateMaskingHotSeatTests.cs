using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B11: a copy of the Core tests' invented Riverland fixture (AggregateMaskingFixture) as a module session. Sides in pack order: north
/// (Northern League, "NL"), north-boats (Northern Boats, "NB") in Northern Pact; south (Southern Compact, "SC"), south-carts (Southern
/// Carts, "SK") in Southern Pact. Maps Riverland (a grid, A1..C3), North Chart (owned by north), South Chart (owned by south). Trucks
/// Public, Reserve Private, Tally Private (the formulas' output). SC 2 is masked (Obscurable) in the full variant. Temp roots only.
/// </summary>
public abstract class AggregateMaskingSessionBase : IDisposable
{
    public enum Variant { Full, Captive, NoHide }

    protected readonly string Tmp = Path.Combine(Path.GetTempPath(), "qm-b11mask-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    protected const string ObsTrait = "obs;M;m.png;Mask it;I;?";
    protected const string P = "side() == \"Northern League\" or side() == \"Northern Boats\"";
    protected static readonly PlayerDef NorthPlayer = new("p1", "North player", new[] { "north", "north-boats" });
    protected static readonly PlayerDef SouthPlayer = new("p2", "South player", new[] { "south", "south-carts" });
    protected static IReadOnlySet<string> North => new HashSet<string>(StringComparer.Ordinal) { "north" };
    protected static IReadOnlySet<string> NorthHeld => new HashSet<string>(StringComparer.Ordinal) { "north", "north-boats" };
    protected static IReadOnlySet<string> South => new HashSet<string>(StringComparer.Ordinal) { "south" };
    protected static IReadOnlySet<string> SouthHeld => new HashSet<string>(StringComparer.Ordinal) { "south", "south-carts" };
    protected static readonly Dictionary<string, string> None = new();

    protected AggregateMaskingSessionBase() => Directory.CreateDirectory(Tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(Tmp, true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private const string GridPrefix = "VASSAL.build.module.map.boardPicker.board.";
    private const string Unit = "piece;;;unit.svg;";
    private static string SendTo(string map) => $"sendto;Go;K;{map};;0;0;;;0;0;1;1;;L;;;;";

    private static FixtureModule Module(bool obscurable)
    {
        var xml = FixtureModule.MinimalBuildFile()
            .Replace("mapName=\"Main Map\"", "mapName=\"Riverland\"")
            .Replace("y0=\"25\"/>",
                $"y0=\"25\"><{GridPrefix}mapgrid.SquareGridNumbering first=\"H\" hType=\"A\" vType=\"N\" sep=\"\" hLeading=\"0\" vLeading=\"0\" hOff=\"0\" vOff=\"1\"/></{GridPrefix}SquareGrid>")
            .Replace("</VASSAL.build.GameModule>",
                "<VASSAL.build.module.WidgetMap mapName=\"North Chart\"/><VASSAL.build.module.WidgetMap mapName=\"South Chart\"/></VASSAL.build.GameModule>");
        if (obscurable)
            xml = xml.Replace("+/null/mark;Side/null", "+/null/" + PieceTypeParser.EncodeState(new[] { ObsTrait, "mark;Side" }) + "/null");
        return new FixtureModule().WithBuildFile(xml).AddImage("board.png", 200, 200).AddSvg("unit.svg");
    }

    protected static PointD At(string location) => new(25 + 50 * (location[0] - 'A'), 25 + 50 * (location[1] - '1'));

    protected static FormulaDef Formula(string id, string name, string text, bool output = true) => new()
    {
        Id = id, Name = name, Text = text,
        Outputs = output ? new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "tally", Op = OutputOp.Set } } : new(),
    };

    protected static string Esc(string filter) => filter.Replace("\\", "\\\\").Replace("\"", "\\\"");

    protected static RulesPack Pack(string sha, Variant v, params FormulaDef[] extra) => new()
    {
        Format = 4,
        ModuleSha256 = sha,
        Sides = new()
        {
            new SideDef { Id = "north", Name = "Northern League", UnitFilter = "startsWith(name(), \"NL\")", AllianceId = "Northern Pact" },
            new SideDef { Id = "north-boats", Name = "Northern Boats", UnitFilter = "startsWith(name(), \"NB\")", AllianceId = "Northern Pact" },
            new SideDef { Id = "south", Name = "Southern Compact", UnitFilter = "startsWith(name(), \"SC\")", AllianceId = "Southern Pact" },
            new SideDef { Id = "south-carts", Name = "Southern Carts", UnitFilter = "startsWith(name(), \"SK\")", AllianceId = "Southern Pact" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "trucks", Name = "Trucks", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Default = 0 },
            new PropertyDef { Id = "reserve", Name = "Reserve", Scope = PropertyScope.Pieces, Visibility = Visibility.Private, Default = 1 },
            new PropertyDef { Id = "tally", Name = "Tally", Scope = PropertyScope.Pieces, Visibility = Visibility.Private },
        },
        MapOwners = v == Variant.NoHide ? new() : new()
        {
            new MapOwner { MapId = "North Chart", SideId = "north" },
            new MapOwner { MapId = "South Chart", SideId = "south" },
        },
        Phases = new() { new PhaseDef { Id = "P", Name = "Supply" } },
        Formulas = new List<FormulaDef>
        {
            Formula("pact", "Pact trucks", "sum(Trucks, \"" + Esc(P) + "\")"),
            Formula("enemy", "Enemy trucks", "sum(Trucks, \"side() == \\\"Southern Compact\\\"\")"),
            Formula("reserve-check", "Reserve check", "countof(\"Reserve > 4\")"),
            Formula("hex-pact", "Hex pact", "hexsum(Trucks, \"" + Esc(P) + "\")"),
            Formula("hex-all", "Hex all", "hexsum(Trucks, \"\")"),
            Formula("pact-tally", "Pact tally", "sum(Trucks, \"" + Esc(P) + "\")", output: false),
            Formula("own-count", "Own count", "countof(\"side() == \\\"Northern League\\\"\")"),
            Formula("all-trucks", "All trucks", "sum(Trucks, \"\")"),
            // B11 final review I1: E reads every Reserve of the run piece's hex or chart, then the piece moves to Riverland's centre.
            new FormulaDef
            {
                Id = "drift", Name = "Drift", Text = "E",
                Bindings = new() { new VariableBinding { Variable = "E", Kind = BindingKind.Input, AutoValue = "hexsum(Reserve, \"\")" } },
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Action = OutputAction.Remove, ToMapId = "Riverland" } },
            },
            new FormulaDef
            {
                Id = "peek", Name = "Peek", Text = "E",
                Bindings = new()
                {
                    new VariableBinding { Variable = "T", Kind = BindingKind.Unit, Property = "trucks" },   // a unit formula that writes nothing
                    new VariableBinding { Variable = "E", Kind = BindingKind.Input, AutoValue = "sum(Trucks, \"" + Esc(P) + "\")" },
                },
            },
            new FormulaDef
            {
                Id = "peek-sum", Name = "Peek sum", Text = "sum(Trucks, \"" + Esc(P) + "\")",
                Bindings = new() { new VariableBinding { Variable = "T", Kind = BindingKind.Unit, Property = "trucks" } },
            },
        }.Concat(extra).ToList(),
    };

    protected static void Add(GameState s, string id, string name, string map, string? hex, double? trucks, double? reserve, string[] traits, string[] states)
    {
        var layers = traits.Concat(new[] { Unit + name }).ToArray();
        s.Pieces[id] = new PieceInstance
        {
            Id = id, MapId = map, Pos = hex == null ? new PointD(60, 60) : At(hex),
            TraitStates = states.Concat(new[] { "" }).ToList(),
            TypeString = PieceTypeParser.EncodeState(layers),
        };
        var values = new OrderedDictionary<string, double>();
        if (trucks != null) values["trucks"] = trucks.Value;
        if (reserve != null) values["reserve"] = reserve.Value;
        if (values.Count > 0) s.Ledgers[LedgerKey.Piece(id)] = values;
    }

    /// <summary>The fixture's pieces (the constraints' table) and two players, north's pact and south's pact.</summary>
    protected static GameState State(Variant v)
    {
        var s = new GameState { Players = new() { NorthPlayer, SouthPlayer } };
        var none = Array.Empty<string>();
        Add(s, "nl1", "NL 1", "Riverland", "A1", 3, 5, new[] { SendTo("North Chart") }, new[] { "" });
        Add(s, "nl2", "NL 2", "Riverland", "B2", 2, null, none, none);
        Add(s, "nb1", "NB 1", "Riverland", "A1", 4, null, none, none);
        Add(s, "nl5", "NL 5", "North Chart", null, 2, 3, none, none);
        Add(s, "sc1", "SC 1", "Riverland", "A1", 6, 9, none, none);
        if (v == Variant.NoHide) Add(s, "sc2", "SC 2", "Riverland", "B2", 7, null, none, none);
        else Add(s, "sc2", "SC 2", "Riverland", "B2", 7, null, new[] { ObsTrait }, new[] { "south" });
        Add(s, "sk1", "SK 1", "South Chart", null, 8, null, none, none);
        Add(s, "crate", "Loose crate", "Riverland", "A1", 1, null, none, none);
        if (v == Variant.Captive) Add(s, "nl9", "NL 9", "South Chart", null, 10, null, none, none);
        return s;
    }

    /// <summary>A hot-seat (or host) session of the variant: the fixture's state, the pack applied, no viewer set yet.</summary>
    protected ModuleSession Session(Variant v = Variant.Full, IReadOnlyList<PlayerDef>? players = null)
    {
        var fx = Module(v != Variant.NoHide);
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(Tmp, "cache" + _sessions.Count), Path.Combine(Tmp, "root" + _sessions.Count));
        _sessions.Add(s);
        s.SetRoller((n, _) => Enumerable.Repeat(4, n).ToList());
        s.StartNewGame(Difficulty.FullyAuto, new[] { NorthPlayer, SouthPlayer });
        s.NewRules("t");
        s.UpdateRules(_ => Pack(s.Archive.Sha256, v));
        var state = State(v);
        if (players != null) state.Players = players.ToList();
        s.Game!.ReplaceWithSnapshot(state);
        return s;
    }

    /// <summary>B11 final review I1: the variant's state plus NL 7 (Reserve 3) alone in C1 and SC 9 (Reserve 9, Private) at the centre of
    /// Riverland's board, where a Remove to Riverland puts a counter.</summary>
    protected static void AddLander(ModuleSession s, Variant v)
    {
        var st = State(v);
        Add(st, "nl7", "NL 7", "Riverland", "C1", 1, 3, Array.Empty<string>(), Array.Empty<string>());
        Add(st, "sc9", "SC 9", "Riverland", null, 1, 9, Array.Empty<string>(), Array.Empty<string>());
        var board = s.Model!.Maps.First(m => m.Id == "Riverland" || m.Name == "Riverland").Boards[0];
        st.Pieces["sc9"].Pos = new PointD(board.Offset.X + board.Width / 2.0, board.Offset.Y + board.Height / 2.0);
        s.Game!.ReplaceWithSnapshot(st);
    }

    /// <summary>A guest session of the variant (guest mode, the host's pack loaded); its snapshot is applied by the test.</summary>
    protected ModuleSession GuestSession(string sha, Variant v = Variant.Full)
    {
        var fx = Module(v != Variant.NoHide);
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(Tmp, "gcache" + _sessions.Count), Path.Combine(Tmp, "groot" + _sessions.Count));
        _sessions.Add(s);
        s.EnterGuestMode();
        s.LoadGuestRules(Pack(sha, v));
        return s;
    }

    protected static PhaseController Controller(ModuleSession s) => new(s, (cmd, st) => CommandLog.Prepare(cmd, st, s));

    protected static FormulaDef F(ModuleSession s, string id) => s.Rules!.ById<FormulaDef>(id)!;

    /// <summary>A dialog of the formula on the piece, masked for the session's current viewer, evaluated on its state.</summary>
    protected static (FormulaDialogModel M, DialogView V) Dialog(ModuleSession s, string formulaId, string? pieceId)
    {
        var m = new FormulaDialogModel(s.Runner!, F(s, formulaId), pieceId) { Checked = false };
        FormulaMasking.Configure(m, s);
        return (m, m.Evaluate(s.Game!.State));
    }
}

/// <summary>B11 hot-seat: an own-alliance piece sum shows its result and working; one that may count what the viewer cannot see stays hidden.</summary>
[Collection(AppDataRootEnv.Name)]
public class AggregateMaskingHotSeatTests : AggregateMaskingSessionBase
{
    [Fact]
    public void Own_pact_sum_dialog_shows_result()
    {
        var s = Session();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "pact", "nl1");
        Assert.Empty(m.Hidden);
        Assert.False(v.Masked);
        Assert.Equal("11", v.ResultText);
        Assert.Equal(v.Trace.Working, v.WorkingText);
        Assert.Contains("11", v.WorkingText);
    }

    [Fact]
    public void Enemy_sum_dialog_hidden()
    {
        var s = Session();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "enemy", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, v.ResultText);
        Assert.Equal(FormulaMasking.WorkingHiddenText, v.WorkingText);
        // the counted pact sees it
        s.SetViewSides(South);
        var (ms, vs) = Dialog(s, "enemy", "nl1");
        Assert.DoesNotContain(FormulaMasking.AggregateCallInput, ms.Hidden);
        Assert.Equal("13", vs.ResultText);
    }

    [Fact]
    public void Filter_reading_enemy_private_hidden()
    {
        var s = Session();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "reserve-check", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, v.ResultText);
        Assert.Equal(FormulaMasking.WorkingHiddenText, v.WorkingText);
    }

    [Fact]
    public void Masked_counter_possible_hidden()
    {
        var s = Session();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "hex-all", "nl2");   // NL 2 shares B2 with the masked SC 2
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, v.ResultText);
        // the same verdict in a hex where no masked counter stands: it never tells whether one is there
        var (m1, _) = Dialog(s, "hex-all", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m1.Hidden);
        // the own-pact hex sum is shown
        var (mp, vp) = Dialog(s, "hex-pact", "nl1");
        Assert.Empty(mp.Hidden);
        Assert.Equal("7", vp.ResultText);
    }

    [Fact]
    public void Verdict_follows_state_while_open()
    {
        var s = Session();
        s.SetViewSides(North);
        var m = new FormulaDialogModel(s.Runner!, F(s, "pact"), "nl1") { Checked = false };
        FormulaMasking.Configure(m, s);
        Assert.Empty(m.Hidden);
        Assert.Equal("11", m.Evaluate(s.Game!.State).ResultText);

        s.Game.Execute(new MovePieces(new[] { "nl2" }, "South Chart", new PointD(60, 60), null));   // a captive on the enemy's chart
        FormulaMasking.Configure(m, s);
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, m.Evaluate(s.Game.State).ResultText);

        s.Game.Execute(new MovePieces(new[] { "nl2" }, "Riverland", At("B2"), null));
        FormulaMasking.Configure(m, s);
        Assert.Empty(m.Hidden);
        Assert.Equal("11", m.Evaluate(s.Game.State).ResultText);
    }

    private static void MoveNl2(ModuleSession s, bool toSouthChart) =>
        s.Game!.Execute(toSouthChart ? new MovePieces(new[] { "nl2" }, "South Chart", new PointD(60, 60), null)   // a captive (W8)
            : new MovePieces(new[] { "nl2" }, "Riverland", At("B2"), null));

    /// <summary>T2 review I2: the waiting-run grid masks its rows again after the state changed (a captive, then its way back).</summary>
    [Fact]
    public void Batch_grid_row_follows_captive_move()
    {
        var s = Session();
        s.SetViewSides(North);
        var c = Controller(s);
        s.Game!.Execute(new QueueRuns(new[] { new PendingRun("r", "pact", "Pact trucks", "start", new List<PendingUnit> { new("nl1", "NL 1", 0, false) }, false) }));
        var b = new BatchModel(s, c, "r");
        Assert.Equal("11", b.Row(0).Result);

        MoveNl2(s, toSouthChart: true);
        b.Invalidate();
        Assert.Contains(FormulaMasking.AggregateCallInput, b.ModelFor(0).Hidden);
        Assert.Equal(FormulaMasking.HiddenText, b.Row(0).Result);

        MoveNl2(s, toSouthChart: false);
        b.Invalidate();
        Assert.Empty(b.ModelFor(0).Hidden);
        Assert.Equal("11", b.Row(0).Result);
    }

    /// <summary>T2 review I2: the menu batch grid too.</summary>
    [Fact]
    public void Menu_batch_grid_row_follows_captive_move()
    {
        var s = Session();
        s.SetViewSides(North);
        var b = new MenuBatchModel(s, Controller(s), "peek-sum", new[] { "nl1", "nb1" });   // writes no piece (B11 final review I1)
        Assert.Equal("11", b.Row(0).Result);
        Assert.Equal("11", b.Row(1).Result);

        MoveNl2(s, toSouthChart: true);
        b.Invalidate();
        Assert.Contains(FormulaMasking.AggregateCallInput, b.ModelFor(0).Hidden);
        Assert.Equal(FormulaMasking.HiddenText, b.Row(0).Result);
        Assert.Equal(FormulaMasking.HiddenText, b.Row(1).Result);

        MoveNl2(s, toSouthChart: false);
        b.Invalidate();
        Assert.Empty(b.ModelFor(1).Hidden);
        Assert.Equal("11", b.Row(0).Result);
        Assert.Equal("11", b.Row(1).Result);
    }

    /// <summary>B11 final review I1: in a batch whose formula moves its counter, the second row runs on the chain (NL 7 now beside SC 9 at
    /// Riverland's centre) and is masked by the pre-B11 static rule, so the enemy's Private Reserve never shows; the first row keeps the B11 verdict.</summary>
    [Fact]
    public void Menu_batch_row_after_piece_change_hidden()
    {
        var s = Session(Variant.NoHide);
        AddLander(s, Variant.NoHide);
        s.SetViewSides(North);
        var b = new MenuBatchModel(s, Controller(s), "drift", new[] { "nl7", "nl7" });
        b.CalculateAll();
        var e = b.Variables.ToList().IndexOf("E");
        Assert.DoesNotContain("E", b.ModelFor(0).Hidden);
        Assert.Equal("3", b.Row(0).Cells[e]);   // NL 7 alone in C1
        Assert.Contains(FormulaMasking.AggregateCallInput, b.ModelFor(1).Hidden);
        Assert.Contains("E", b.ModelFor(1).Hidden);
        Assert.DoesNotContain("12", b.Row(1).Cells[e]);   // NL 7's 3 and SC 9's 9
        Assert.Equal(FormulaMasking.HiddenText, b.Row(1).Result);
    }

    /// <summary>B11 final review I1: a batch of a formula that changes no piece keeps the B11 verdict on every row (Full variant: the pre-B11
    /// rule hid every aggregate once a masked counter may exist); one whose formula writes a piece property hides the later rows.</summary>
    [Fact]
    public void Menu_batch_without_piece_change_keeps_b11_verdict()
    {
        var s = Session();
        s.SetViewSides(North);
        var b = new MenuBatchModel(s, Controller(s), "peek-sum", new[] { "nl1", "nb1" });
        Assert.Empty(b.ModelFor(1).Hidden);
        Assert.Equal("11", b.Row(0).Result);
        Assert.Equal("11", b.Row(1).Result);
        var w = new MenuBatchModel(s, Controller(s), "pact", new[] { "nl1", "nb1" });
        Assert.Equal("11", w.Row(0).Result);
        Assert.Contains(FormulaMasking.AggregateCallInput, w.ModelFor(1).Hidden);
        Assert.Equal(FormulaMasking.HiddenText, w.Row(1).Result);
    }

    [Fact]
    public void Applied_own_sum_log_visible_to_north_hidden_to_south()
    {
        var s = Session();
        var c = Controller(s);
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "pact", "nl1");
        Assert.True(c.ApplyFormula(null, "nl1", m.Run(s.Game!.State), false));
        var (mt, vt) = Dialog(s, "pact-tally", "crate");   // output-less: PhaseController logs its working line
        Assert.True(c.ApplyFormula(null, "crate", mt.Run(s.Game.State), false));
        Assert.Equal(new[] { "north", "north-boats" }, s.Game.State.Log[^1].SeenBy);
        var working = v.Trace.Working;
        var tallyWorking = vt.Trace.Working;

        var north = s.View!;
        Assert.Equal(working, north.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        Assert.Contains(north.Log, l => l.Text.Contains(working, StringComparison.Ordinal));
        Assert.Contains(north.Log, l => l.Text == $"Loose crate: {tallyWorking}");

        s.SetViewSides(South);
        var south = s.View!;
        Assert.DoesNotContain(south.Log, l => l.Text.Contains(working, StringComparison.Ordinal) || l.Text.Contains(tallyWorking, StringComparison.Ordinal));
        Assert.DoesNotContain(south.LedgerHistory, e => e.FormulaId == "pact" && e.Working != null);
    }

    [Fact]
    public void No_hide_pack_own_count_shown()
    {
        var s = Session(Variant.NoHide);
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "own-count", "nl1");
        Assert.Empty(m.Hidden);
        Assert.Equal("3", v.ResultText);
        var (mr, vr) = Dialog(s, "reserve-check", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, mr.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, vr.ResultText);
    }

    [Fact]
    public void Visible_today_dialog_unchanged()
    {
        var s = Session(Variant.NoHide);
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "all-trucks", "nl1");
        Assert.Empty(m.Hidden);
        Assert.Equal("33", v.ResultText);
        Assert.Equal(v.Trace.Working, v.WorkingText);
        Assert.Null(v.Trace.AggregateSeenBy);   // visible today: nothing recorded
    }
}
