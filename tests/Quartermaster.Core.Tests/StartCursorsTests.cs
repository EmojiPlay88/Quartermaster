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
    public void A_repeated_formula_resolves_to_the_nearest_entry_and_a_missing_one_to_the_index()
    {
        Assert.Equal(3, StartCursors.NextIndex(Phase("x", "keep", "y", "keep"), new StartCursor(At, 3) { NextFormulaId = "keep" }));
        Assert.Equal(1, StartCursors.NextIndex(Phase("x", "keep", "y", "z", "keep"), new StartCursor(At, 2) { NextFormulaId = "keep" }));
        Assert.Equal(2, StartCursors.NextIndex(Phase("x", "y"), new StartCursor(At, 2) { NextFormulaId = "gone" }));
    }

    [Fact]
    public void The_id_is_left_out_of_json_when_null()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new SetStartCursor(new StartCursor(At, 1)), QuartermasterJson.Options);
        Assert.DoesNotContain("nextFormulaId", json, StringComparison.OrdinalIgnoreCase);
        var with = System.Text.Json.JsonSerializer.Serialize(new SetStartCursor(new StartCursor(At, 1) { NextFormulaId = "keep" }), QuartermasterJson.Options);
        Assert.Contains("keep", with);
        var back = System.Text.Json.JsonSerializer.Deserialize<SetStartCursor>(with, QuartermasterJson.Options)!;
        Assert.Equal("keep", back.Cursor!.NextFormulaId);
    }
}
