using System.Text.Json;
using System.Text.RegularExpressions;
using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B21 fix I1/M1: saves with applied runs keep their undo history across the B21 run stamps (invented Riverland data).</summary>
public class RunStampSaveTests
{
    private static GameSession Played(RulesPack pack)
    {
        var sess = new GameSession(RunPeriodCoreTests.S(), "sha");
        sess.Execute(new AdvancePhase(sess.State.Position, new PhasePosition(1, 2, "ph-a", 1) { Inner = 2 }, "Ferry A", "Ferry A"));
        var runner = new FormulaRunner(pack, RunnerFx.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(sess.State, new RunRequest("f-raid", "u1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.True(t.Error == null, t.Error);
        using (sess.BeginAction("Raid")) foreach (var c in runner.Commands(t, null)) sess.Execute(c);
        return sess;
    }

    private static GameSession SaveAndRead(GameSession sess, Func<string, string>? edit = null)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".qsave");
        try
        {
            NativeSave.Write(path, sess);
            if (edit != null) File.WriteAllText(path, edit(File.ReadAllText(path)));
            return NativeSave.Read(path);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The save as a build before B21 wrote it: no phase stamp on run lines, no stamp flag on commands.</summary>
    private static string OldShape(string json) =>
        Regex.Replace(Regex.Replace(json, @",\s*""runPhase"":\s*""[^""]*""", ""), @",\s*(""segment"":\s*\d+|""stampPhase"":\s*true)", "");

    [Fact]
    public void Pack_without_the_periods_keeps_the_old_shape_and_history()
    {
        var sess = Played(RunPeriodCoreTests.Pack(phaseStamps: false));
        var json = JsonSerializer.Serialize(sess.State, QuartermasterJson.Options);
        Assert.DoesNotContain("runPhase", json);
        var back = SaveAndRead(sess, OldShape);   // the old build's bytes: nothing to strip
        Assert.False(back.RebasedOnLoad);
        Assert.Equal(StateHash.Of(sess.State), StateHash.Of(back.State));
        Assert.True(back.CanUndo);
    }

    [Fact]
    public void Pack_with_the_periods_stamps_and_round_trips()
    {
        var sess = Played(RunPeriodCoreTests.Pack());
        var line = sess.State.Log.Single(e => e.AppliedRun != null);
        Assert.Equal("ph-a", line.RunPhase);
        Assert.Equal(2, line.Segment);
        var back = SaveAndRead(sess);
        Assert.False(back.RebasedOnLoad);
        Assert.Equal(StateHash.Of(sess.State), StateHash.Of(back.State));
    }

    [Fact]
    public void Old_save_under_a_pack_with_the_periods_keeps_its_history()
    {
        var sess = Played(RunPeriodCoreTests.Pack());
        var back = SaveAndRead(sess, OldShape);
        Assert.False(back.RebasedOnLoad);
        Assert.True(back.CanUndo);
        Assert.Null(back.State.Log.Single(e => e.AppliedRun != null).RunPhase);   // an old stamp stays old: "phase" reads its name
    }

    [Fact]
    public void Snapshot_without_stamps_and_commands_with_them_is_tolerated()
    {
        // only the snapshot lacks the stamp (as a state written by another build): the comparison ignores the stamp members
        var sess = Played(RunPeriodCoreTests.Pack());
        var back = SaveAndRead(sess, json =>
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            foreach (var line in root["snapshot"]!["log"]!.AsArray())
            {
                line!.AsObject().Remove("runPhase");
                line.AsObject().Remove("segment");
            }
            return root.ToJsonString();
        });
        Assert.False(back.RebasedOnLoad);
    }
}
