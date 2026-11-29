using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Render.Tests;

/// <summary>B11 online: a guest holding north decides an aggregate on its own view exactly as the host decides it on the full state; an
/// own-pact sum is worked out on the guest's screen and its working shows in the guest's log after Apply.</summary>
[Collection(AppDataRootEnv.Name)]
public class AggregateMaskingOnlineTests : AggregateMaskingSessionBase
{
    /// <summary>A host session (its own screen south's) and a guest holding north, its snapshot applied.</summary>
    private (ModuleSession Host, IntentExecutor X, ModuleSession Guest) Online(Variant v = Variant.Full)
    {
        var host = Session(v);
        host.SetViewSides(South);
        var x = new IntentExecutor(host, Controller(host));
        var guest = GuestSession(host.Archive.Sha256, v);
        Resync(host, guest);
        return (host, x, guest);
    }

    private static void Resync(ModuleSession host, ModuleSession guest) =>
        guest.ApplySnapshot(PlayerView.For(host.Game!.State, host.Rules, host.Model, NorthHeld), North);

    private static HashSet<string> HostHidden(ModuleSession host, string formulaId, string? pieceId) =>
        FormulaMasking.HiddenVariables(host.Rules!, host.Model, host.Game!.State, F(host, formulaId), pieceId, NorthHeld);

    /// <summary>The hidden set the host's Prepare itself builds for the guest's intent (T2 review M1), checked against its model's.</summary>
    private static HashSet<string> PrepareHidden(ModuleSession host, string formulaId, string? pieceId)
    {
        var full = host.Game!.State;
        var (prepared, why) = FormulaIntentRunner.Prepare(host, Controller(host), NorthHeld,
            new FormulaIntent(formulaId, pieceId, null, None, true, Preview: true), true, full, full);
        Assert.True(prepared != null, why);
        Assert.Equal(prepared!.Hidden.OrderBy(h => h), prepared.Model.Hidden.OrderBy(h => h));
        return prepared.Hidden;
    }

    [Fact]
    public void Guest_dialog_shows_own_pact_sum()
    {
        var (_, _, guest) = Online();
        Assert.Equal(NorthHeld, guest.GuestSides!.ToHashSet());
        var (m, v) = Dialog(guest, "pact", "nl1");
        Assert.Empty(m.Hidden);
        Assert.True(m.HostCalculates);
        Assert.Equal("11", v.ResultText);
        Assert.Equal(v.Trace.Working, v.WorkingText);
    }

    [Theory]
    [InlineData("pact", "nl1")]
    [InlineData("enemy", "nl1")]
    [InlineData("reserve-check", "nl1")]
    [InlineData("hex-pact", "nl1")]
    [InlineData("hex-all", "nl2")]
    public void Host_prepare_hidden_equals_guest_hidden(string formulaId, string pieceId)
    {
        var (host, x, guest) = Online();
        var (m, _) = Dialog(guest, formulaId, pieceId);
        Assert.Equal(PrepareHidden(host, formulaId, pieceId).OrderBy(h => h), m.Hidden.OrderBy(h => h));
        // the host answers the guest's preview (masked with that set)
        var r = x.Execute("p1", NorthHeld, new FormulaIntent(formulaId, pieceId, null, None, true, Preview: true));
        Assert.NotNull(r.Verdict);
    }

    [Fact]
    public void Host_prepare_hidden_equals_guest_hidden_captive()
    {
        var (host, _, guest) = Online(Variant.Captive);
        var (m, _) = Dialog(guest, "pact", "nl1");
        Assert.Equal(PrepareHidden(host, "pact", "nl1").OrderBy(h => h), m.Hidden.OrderBy(h => h));
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
    }

    /// <summary>T2 review I2: the host's batch apply masks a row with the verdict of the state at apply, not the one its prepare loop saw
    /// (an earlier row, or anything applied since, may have moved a captive); the guest, resynced to that state, agrees.</summary>
    [Fact]
    public void Host_batch_apply_uses_verdict_of_state_at_apply()
    {
        var (host, _, guest) = Online();
        var full = host.Game!.State;
        var (prepared, why) = FormulaIntentRunner.Prepare(host, Controller(host), NorthHeld, new FormulaIntent("pact", "nl1", null, None, true), true, full, full);
        Assert.True(prepared != null, why);
        Assert.Empty(prepared!.Model.Hidden);
        Assert.Empty(FormulaBatchRunner.LiveHidden(host, NorthHeld, prepared.Model, host.Game.State));

        host.Game.Execute(new MovePieces(new[] { "nl2" }, "South Chart", new PointD(60, 60), null));   // a captive (W8)
        var live = FormulaBatchRunner.LiveHidden(host, NorthHeld, prepared.Model, host.Game.State);
        Assert.Contains(FormulaMasking.AggregateCallInput, live);
        Assert.Empty(prepared.Model.Hidden);   // the prepare-time set did not follow
        Resync(host, guest);
        var (m, _) = Dialog(guest, "pact", "nl1");
        Assert.Equal(live.OrderBy(h => h), m.Hidden.OrderBy(h => h));
        // and the chain's masking (B9 #55) is rebuilt on the live set
        prepared.Model.ChainMasked = true;
        Assert.Equal(FormulaMasking.ChainHidden(prepared.Model.Formula, live).OrderBy(h => h),
            FormulaBatchRunner.LiveHidden(host, NorthHeld, prepared.Model, host.Game.State).OrderBy(h => h));
    }

    /// <summary>B11 final review I1: a guest's batch preview whose first row moves NL 7 beside SC 9 never returns the second row's E (it
    /// would carry SC 9's Private Reserve): rows after the first of a formula that changes pieces are masked by the pre-B11 static rule, the
    /// same on the host's Prepare and on the guest's grid.</summary>
    [Fact]
    public void Guest_batch_preview_row_after_piece_change_hidden()
    {
        var (host, x, guest) = Online(Variant.NoHide);
        AddLander(host, Variant.NoHide);
        Resync(host, guest);
        var rows = new[] { "nl7", "nl7" }.Select(p => new FormulaBatchRow(p, None, null)).ToList();
        var r = x.Execute("p1", NorthHeld, new FormulaBatchIntent("drift", rows, true, true));
        var v = r.BatchVerdict!;
        Assert.True(v.Rows.Count == 2, r.Message ?? v.Message);
        Assert.Equal("3", v.Rows[0].Values!["E"]);
        Assert.False(v.Rows[1].Values?.ContainsKey("E") ?? false, "row 2 E = " + v.Rows[1].Values?.GetValueOrDefault("E"));
        Assert.DoesNotContain(v.Rows[1].Values?.Values ?? Enumerable.Empty<string>(), t => t.Contains('9') || t.Contains("12"));
        Assert.True(v.Rows[1].Message == null || !v.Rows[1].Message!.Contains('9'), v.Rows[1].Message);
        // host and guest hide the same boxes
        var grid = new MenuBatchModel(guest, (_, _, _, _) => false, "drift", new[] { "nl7", "nl7" });
        Assert.Equal(v.Rows[1].Boxes.Where(b => grid.ModelFor(1).Hidden.Contains(b.Var)).Select(b => b.Var).OrderBy(h => h),
            v.Rows[1].Boxes.Where(b => b.State == FormulaBox.Hidden).Select(b => b.Var).OrderBy(h => h));
        Assert.Contains("E", grid.ModelFor(1).Hidden);
        Assert.Contains(v.Rows[1].Boxes, b => b.Var == "E" && b.State == FormulaBox.Hidden);
        Assert.DoesNotContain("E", grid.ModelFor(0).Hidden);
        // the host's Prepare of row 2 builds the guest's set
        var full = host.Game!.State;
        var (prepared, why) = FormulaIntentRunner.Prepare(host, Controller(host), NorthHeld,
            new FormulaIntent("drift", "nl7", null, None, false, Preview: true), true, full, full, staticAggregates: true);
        Assert.True(prepared != null, why);
        Assert.Equal(grid.ModelFor(1).Hidden.OrderBy(h => h), prepared!.Hidden.OrderBy(h => h));
    }

    /// <summary>B11 final review I1: a guest batch of a formula that changes no piece keeps the B11 verdict on its later rows.</summary>
    [Fact]
    public void Guest_batch_preview_without_piece_change_keeps_b11_verdict()
    {
        var (_, x, _) = Online();
        var rows = new[] { "nl1", "nb1" }.Select(p => new FormulaBatchRow(p, None, null)).ToList();
        var v = x.Execute("p1", NorthHeld, new FormulaBatchIntent("peek", rows, true, true)).BatchVerdict!;
        Assert.Equal(2, v.Rows.Count);
        Assert.All(v.Rows, row => Assert.DoesNotContain(row.Boxes, b => b.State == FormulaBox.Hidden));
        Assert.All(v.Rows, row => Assert.Equal("11", row.Values!["E"]));   // the pre-B11 rule hid it (a masked counter may exist)
    }

    [Fact]
    public void Guest_preview_values_equal_host_apply()
    {
        var (host, x, guest) = Online();
        var (_, v) = Dialog(guest, "pact", "nl1");
        var preview = x.Execute("p1", NorthHeld, new FormulaIntent("pact", "nl1", null, None, true, Preview: true));
        Assert.NotNull(preview.Verdict);
        Assert.Null(preview.Verdict!.Message);
        var applied = x.Execute("p1", NorthHeld, new FormulaIntent("pact", "nl1", null, None, true));
        Assert.True(applied.Ok, applied.Message ?? applied.Verdict?.Message);
        Assert.Equal(v.ResultText, Ledger.Get(host.Game!.State, LedgerKey.Piece("nl1"), "tally")?.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Guest_log_shows_working_after_apply()
    {
        var (host, x, guest) = Online();
        var (_, v) = Dialog(guest, "pact", "nl1");
        var applied = x.Execute("p1", NorthHeld, new FormulaIntent("pact", "nl1", null, None, true));
        Assert.True(applied.Ok, applied.Message ?? applied.Verdict?.Message);
        Assert.Equal(new[] { "north", "north-boats" }, host.Game!.State.LedgerHistory.Single(e => e.FormulaId == "pact").SeenBy);
        Resync(host, guest);
        var line = guest.Game!.State.Log.Last(l => l.AppliedRun == "pact");
        Assert.DoesNotContain(FormulaMasking.WorkingHiddenText, line.Text);
        Assert.Contains(v.Trace.Working, line.Text);
        Assert.Null(line.SeenBy);   // the snapshot never carries who saw what
        Assert.Equal(v.Trace.Working, guest.Game.State.LedgerHistory.Single(e => e.FormulaId == "pact").Working);
        // the host's own screen (south) does not show it
        Assert.DoesNotContain(host.View!.Log, l => l.Text.Contains(v.Trace.Working, StringComparison.Ordinal));
    }

    [Fact]
    public void Guest_enemy_sum_host_calculates()
    {
        var (_, _, guest) = Online();
        var (m, v) = Dialog(guest, "enemy", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HostCalculatesText, v.ResultText);
        Assert.Equal("", v.WorkingText);   // as today: the guest's own run cannot read the hidden counters, the host calculates
        Assert.Null(v.Trace.Result);
    }

    [Fact]
    public void Captive_variant_guest_and_host_both_hidden()
    {
        var (host, _, guest) = Online(Variant.Captive);
        Assert.Contains("north", guest.Game!.State.ViewHeldOnHiddenMaps!);
        Assert.Contains(FormulaMasking.AggregateCallInput, HostHidden(host, "pact", "nl1"));
        var (m, v) = Dialog(guest, "pact", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HostCalculatesText, v.ResultText);
        // hot-seat on the host's screen for north: hidden too
        host.SetViewSides(North);
        var (hm, hv) = Dialog(host, "pact", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, hm.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, hv.ResultText);
    }
}
