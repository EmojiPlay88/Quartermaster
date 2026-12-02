using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B20 #103: a start-entry cursor resumes at its formula id when the pack's entry list changed. Invented formula ids.</summary>
public class StartCursorsTests
{
    private static readonly PhasePosition At = new(1, 1, "ph", 0);

    private static PhaseDef Phase(params string[] ids) =>
        new() { Id = "ph", Name = "Dusk", OnStart = ids.Select(i => new StartEntry { FormulaId = i }).ToList() };

    [Fact]
    public void Without_an_id_the_index_is_used()
    {
        Assert.Equal(2, StartCursors.NextIndex(Phase("a", "b"), new StartCursor(At, 2)));
        Assert.Equal(1, StartCursors.NextIndex(Phase("a", "b", "c"), new StartCursor(At, 1)));
    }

    [Fact]
    public void The_id_finds_its_entry_after_entries_were_removed_or_inserted_before_it()
    {
        Assert.Equal(1, StartCursors.NextIndex(Phase("wait", "keep"), new StartCursor(At, 2) { NextFormulaId = "keep" }));
        Assert.Equal(3, StartCursors.NextIndex(Phase("wait", "new", "other", "keep"), new StartCursor(At, 1) { NextFormulaId = "keep" }));
        Assert.Equal(1, StartCursors.NextIndex(Phase("wait", "keep"), new StartCursor(At, 1) { NextFormulaId = "keep" }));
    }

    [Fact]
    public void A_repeated_formula_resumes_at_the_same_occurrence()
    {
        // old [X, A, B, X] waiting at the second X; three entries inserted at the top
        var old = Phase("X", "A", "B", "X");
        var cursor = StartCursors.At(At, old.OnStart, 3);
        Assert.Equal(1, cursor.NextOccurrence);
        Assert.Equal(6, StartCursors.NextIndex(Phase("P", "Q", "R", "X", "A", "B", "X"), cursor));
        // old [X, A, X] waiting at the second X; one entry inserted at the top (was a tie that re-ran X and A)
        Assert.Equal(3, StartCursors.NextIndex(Phase("C", "X", "A", "X"), StartCursors.At(At, Phase("X", "A", "X").OnStart, 2)));
        // the first occurrence is recorded as 0 (omitted)
        Assert.Equal(0, StartCursors.At(At, old.OnStart, 0).NextOccurrence);
    }

    [Fact]
    public void Without_that_occurrence_the_nearest_later_entry_wins_and_a_missing_id_uses_the_index()
    {
        // the second X was removed: only one X left, nearest to the index
        Assert.Equal(0, StartCursors.NextIndex(Phase("X", "A"), new StartCursor(At, 3) { NextFormulaId = "X", NextOccurrence = 1 }));
        // a tie goes to the later entry (never re-runs one)
        Assert.Equal(3, StartCursors.NextIndex(Phase("k", "x", "y", "k"), new StartCursor(At, 2) { NextFormulaId = "k", NextOccurrence = 5 }));
        Assert.Equal(2, StartCursors.NextIndex(Phase("x", "y"), new StartCursor(At, 2) { NextFormulaId = "gone" }));
    }

    [Fact]
    public void The_id_is_left_out_of_json_when_null()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SetStartCursor(new StartCursor(At, 1)), QuartermasterJson.Options);
        Assert.DoesNotContain("nextFormulaId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nextOccurrence", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nextOccurrence", System.Text.Json.JsonSerializer.Serialize(new StartCursor(At, 1) { NextFormulaId = "k", NextOccurrence = 1 }, QuartermasterJson.Options), StringComparison.OrdinalIgnoreCase);
        var with = System.Text.Json.JsonSerializer.Serialize(new SetStartCursor(new StartCursor(At, 1) { NextFormulaId = "keep" }), QuartermasterJson.Options);
        Assert.Contains("keep", with);
        var back = System.Text.Json.JsonSerializer.Deserialize<SetStartCursor>(with, QuartermasterJson.Options)!;
        Assert.Equal("keep", back.Cursor!.NextFormulaId);
    }
}
