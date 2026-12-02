using Quartermaster.Rules;

namespace Quartermaster.Render;

/// <summary>
/// The choices of a start or end entry's "Asks side" cell in the Workbench: no one, a side by name, or (B20 #78) the side a global numbers.
/// Picking one clears the other ways of asking, so an entry never asks a side in two ways.
/// </summary>
public static class AskChoices
{
    public const string NoneText = "(none)";
    public const string MissingText = "(missing)";

    /// <summary>B20 #78: the choice that asks the side the global numbers.</summary>
    public static string NumberedText(string globalName) => $"Side numbered by {globalName}";

    /// <summary>The globals an entry may number its side by: holder (or Both) properties the global holder keeps, not keyed, in pack order.</summary>
    public static IReadOnlyList<PropertyDef> Globals(RulesPack? pack) =>
        (pack?.Properties ?? new()).Where(p => p != null && !string.IsNullOrEmpty(p.Id) && p.Scope != PropertyScope.Pieces
            && !(p.KeyedBy != null && KeyedFacts.IsKeyed(p)) && (p.Holders == null || p.Holders.Contains(HolderDef.GlobalId))).ToList();

    private static string Name(PropertyDef p) => string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;

    /// <summary>The cell text for the entry's current choice (<see cref="MissingText"/> for a side or global the pack lacks).</summary>
    public static string Text(RulesPack? pack, StartEntry e)
    {
        if (!string.IsNullOrEmpty(e.AskSideFrom))
            return Globals(pack).FirstOrDefault(p => p.Id == e.AskSideFrom) is { } g ? NumberedText(Name(g)) : MissingText;
        if (string.IsNullOrEmpty(e.AskSideId)) return NoneText;
        return pack?.Sides.FirstOrDefault(x => x.Id == e.AskSideId)?.Name ?? MissingText;
    }

    /// <summary>Every choice for the entry: none, each side, each global; plus <see cref="MissingText"/> when the current one is missing.</summary>
    public static IReadOnlyList<string> Items(RulesPack? pack, StartEntry e)
    {
        var items = new List<string> { NoneText };
        items.AddRange(pack?.Sides.Select(x => x.Name) ?? []);
        items.AddRange(Globals(pack).Select(g => NumberedText(Name(g))));
        if (Text(pack, e) == MissingText) items.Add(MissingText);
        return items;
    }

    /// <summary>The entry with the picked choice (the other ways of asking cleared); false for a text that is no choice.</summary>
    public static bool TryApply(RulesPack? pack, StartEntry e, string text, out StartEntry result)
    {
        result = e;
        var cleared = e with { AskSideId = null, AskSideFrom = null };
        if (text == NoneText) { result = cleared; return true; }
        if (pack?.Sides.FirstOrDefault(x => x.Name == text) is { } side) { result = cleared with { AskSideId = side.Id }; return true; }
        if (Globals(pack).FirstOrDefault(g => NumberedText(Name(g)) == text) is { } global) { result = cleared with { AskSideFrom = global.Id }; return true; }
        return false;
    }
}
