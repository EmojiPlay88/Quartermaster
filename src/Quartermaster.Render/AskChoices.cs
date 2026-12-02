using Quartermaster.Rules;

namespace Quartermaster.Render;

/// <summary>
/// The choices of a start or end entry's "Asks side" cell in the Workbench: no one, a side by name, (B20 #79) each unit's own side, or
/// (B20 #78) the side a global numbers.
/// Picking one clears the other ways of asking, so an entry never asks a side in two ways.
/// </summary>
public static class AskChoices
{
    public const string NoneText = "(none)";
    public const string MissingText = "(missing)";

    /// <summary>B20 #79: the choice that asks each unit's own side (a row run for each unit, in a phase without a side).</summary>
    public const string EachUnitText = "Each unit's own side";

    /// <summary>B20 #78: the choice that asks the side the global numbers.</summary>
    public static string NumberedText(string globalName) => $"Side numbered by {globalName}";

    /// <summary>The globals an entry may number its side by: holder (or Both) properties the global holder keeps, not keyed, in pack order.</summary>
    public static IReadOnlyList<PropertyDef> Globals(RulesPack? pack) =>
        (pack?.Properties ?? new()).Where(p => p != null && !string.IsNullOrEmpty(p.Id) && p.Scope != PropertyScope.Pieces
            && !(p.KeyedBy != null && KeyedFacts.IsKeyed(p)) && (p.Holders == null || p.Holders.Contains(HolderDef.GlobalId))).ToList();

    private static string Name(PropertyDef p) => string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;
    private static string Name(SideDef s) => string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name;

    /// <summary>One choice: its text, and what it sets (a side id, a global id, or each unit's side).</summary>
    private sealed record Choice(string Text, string? SideId = null, string? GlobalId = null, bool Owner = false);

    /// <summary>
    /// Every choice but <see cref="MissingText"/>, each text unique: a side or global whose text another choice also has gets its id in
    /// brackets, so picking it sets that very side or global (choices are matched by what they set, never by a name alone).
    /// </summary>
    private static List<Choice> Choices(RulesPack? pack)
    {
        var list = new List<Choice> { new(NoneText) };
        list.AddRange((pack?.Sides ?? new()).Where(x => x != null && !string.IsNullOrEmpty(x.Id)).Select(x => new Choice(Name(x), SideId: x.Id)));
        list.Add(new Choice(EachUnitText, Owner: true));
        list.AddRange(Globals(pack).Select(g => new Choice(NumberedText(Name(g)), GlobalId: g.Id)));
        var count = list.GroupBy(c => c.Text, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        return list.Select(c => (c.SideId ?? c.GlobalId) is { } id && (count[c.Text] > 1 || c.Text == MissingText) ? c with { Text = $"{c.Text} ({id})" } : c).ToList();
    }

    /// <summary>The cell text for the entry's current choice (<see cref="MissingText"/> for a side or global the pack lacks).</summary>
    public static string Text(RulesPack? pack, StartEntry e)
    {
        var choices = Choices(pack);
        if (e.AskOwner) return EachUnitText;
        if (!string.IsNullOrEmpty(e.AskSideFrom)) return choices.FirstOrDefault(c => c.GlobalId == e.AskSideFrom)?.Text ?? MissingText;
        if (string.IsNullOrEmpty(e.AskSideId)) return NoneText;
        return choices.FirstOrDefault(c => c.SideId == e.AskSideId)?.Text ?? MissingText;
    }

    /// <summary>Every choice for the entry: none, each side, each global; plus <see cref="MissingText"/> when the current one is missing.</summary>
    public static IReadOnlyList<string> Items(RulesPack? pack, StartEntry e)
    {
        var items = Choices(pack).Select(c => c.Text).ToList();
        if (Text(pack, e) == MissingText) items.Add(MissingText);
        return items;
    }

    /// <summary>The entry with the picked choice (the other ways of asking cleared); false for a text that is no choice.</summary>
    public static bool TryApply(RulesPack? pack, StartEntry e, string text, out StartEntry result)
    {
        result = e;
        if (Choices(pack).FirstOrDefault(c => c.Text == text) is not { } c) return false;
        result = e with { AskSideId = c.SideId, AskSideFrom = c.GlobalId, AskOwner = c.Owner };
        return true;
    }
}
