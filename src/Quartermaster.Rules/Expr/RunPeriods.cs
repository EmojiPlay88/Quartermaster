using System.Globalization;

namespace Quartermaster.Rules.Expr;

/// <summary>
/// B21 #96: the periods of <c>runs()</c>: "stage", "turn", "game", "phase" and "stages:N" (the current stage and the N − 1 before it,
/// N from 1 to 1000), and the pack's one outer block that numbers stages across turns.
/// </summary>
public static class RunPeriods
{
    /// <summary>The error of a period that is none of these.</summary>
    public const string PeriodError = "runs() period must be \"stage\", \"turn\", \"game\", \"phase\" or \"stages:N\"";

    /// <summary>The error of "stages:N" in a pack without one outer block with a fixed number of repeats.</summary>
    public const string StagesBlockError = "runs(): \"stages:N\" needs one block of phases with a fixed number of repeats";

    /// <summary>The most stages "stages:N" counts.</summary>
    public const int MaxStages = 1000;

    /// <summary>The period in its stored form (lower case, "stages:N" without spaces); null when it is none of the periods.</summary>
    public static string? Normalise(string? text)
    {
        var p = (text ?? "").Trim().ToLowerInvariant();
        if (p is "stage" or "turn" or "game" or "phase") return p;
        if (!p.StartsWith("stages:", StringComparison.Ordinal)) return null;
        var n = p.Substring("stages:".Length).Trim();
        if (n.Length == 0 || !n.All(char.IsAsciiDigit) || !int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count < 1 || count > MaxStages) return null;
        return "stages:" + count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>N of a normalised "stages:N"; null for any other period.</summary>
    public static int? StageWindow(string period) =>
        period != null && period.StartsWith("stages:", StringComparison.Ordinal)
        && int.TryParse(period.AsSpan("stages:".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>
    /// The pack's one outer block (a block no other block's phases contain) as (index of its first phase, index of its last phase, its
    /// repeat count), when there is exactly one and its count is fixed (not 0); null otherwise.
    /// </summary>
    public static (int First, int Last, int Count)? StagesBlock(RulesPack pack)
    {
        if (pack?.Blocks == null || pack.Phases == null) return null;
        int Index(string id) => pack.Phases.FindIndex(p => p != null && p.Id == id);
        var spans = pack.Blocks.Where(b => b != null).Select(b => (First: Index(b.FirstPhaseId), Last: Index(b.LastPhaseId), b.Count))
            .Where(x => x.First >= 0 && x.Last >= x.First).ToList();
        var outer = spans.Where(x => !spans.Any(o => o.First <= x.First && o.Last >= x.Last && (o.First < x.First || o.Last > x.Last)))
            .Distinct().ToList();
        if (outer.Count != 1 || outer[0].Count <= 0) return null;
        return outer[0];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RulesPack, object> PhaseStampsMemo = new();

    // runs("id", "phase") / runs("id", "stages:N") as the pack JSON writes it (quotes escaped); case and spaces as the evaluator allows
    private static readonly System.Text.RegularExpressions.Regex PhasePeriodCall = new(
        @"runs\s*\(\s*\\""[^,()]*?\\""\s*,\s*\\""\s*(phase|stages\s*:)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// B21 fix I1/M1: true when some expression of the pack calls <c>runs()</c> with the "phase" or "stages:N" period, the only readers of a
    /// run line's phase id and segment. Only then do applied runs record them, so a pack that never reads them keeps the line shape of
    /// older builds (their saves replay to the same state, their turn files hash the same). Worked out once per pack instance from its
    /// JSON (a false positive only records more).
    /// </summary>
    public static bool UsesPhaseStamps(RulesPack pack)
    {
        if (pack == null) return false;
        return (bool)PhaseStampsMemo.GetValue(pack, p =>
            PhasePeriodCall.IsMatch(System.Text.Json.JsonSerializer.Serialize(p, ScanOptions)));
    }

    // quotes written as a backslash and a quote (the default encoder writes a unicode escape), so the pattern sees the expression text
    private static readonly System.Text.Json.JsonSerializerOptions ScanOptions = new(RulesPackIo.JsonOptions)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>The text a run key value is compared by: trimmed text, a number as invariant text.</summary>
    public static string KeyText(Value v) => (v.Kind == ValueKind.Text ? v.Text ?? "" : v.Display()).Trim();
}
