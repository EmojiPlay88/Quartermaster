using Quartermaster.Rules;

namespace Quartermaster.Render;

/// <summary>The tick-box side chooser (a guest picking its side, or the host assigning sides to a seat), shared by every UI.</summary>
public static class SideChoiceModel
{
    public const string TickOneText = "Tick at least one side.";
    public const string ChooseTitle = "Choose your side";
    public const string ChoosePrompt = "Play these sides:";
    public const string NoFreeSideText = "No side is free in this game any more. You can chat; the host can give you a side.";

    /// <summary>The side ids ticked when the chooser opens: the only side when there is exactly one and nothing was given, else what was given.</summary>
    public static IReadOnlyList<string> InitialTicks(IReadOnlyList<SideDef> sides, IReadOnlyCollection<string>? ticked)
    {
        if (ticked == null) return sides.Count == 1 ? new[] { sides[0].Id } : Array.Empty<string>();
        return ticked.ToList();
    }

    public static string Label(SideDef s) => string.IsNullOrEmpty(s.Name) ? s.Id : s.Name;

    /// <summary>B20 #76: the alliances two or more of the offered sides share (indexes into <paramref name="sides"/>), each shown as one more tick.</summary>
    public static IReadOnlyList<AllianceGroup> Alliances(IReadOnlyList<SideDef> sides) => SideFacts.AllianceGroups(sides);

    /// <summary>B20 #76: the text of an alliance tick (also in the Players editor).</summary>
    public static string AllianceLabel(AllianceGroup group) => $"All of {group.Name}";

    /// <summary>B20 #76: the tooltip of an alliance tick.</summary>
    public static string AllianceTip(AllianceGroup group) => $"Gives this player every side of {group.Name}; untick to take them all back.";

    /// <summary>B20 review: the tooltip of an alliance tick in the side choice (a guest's, or the host's Assign sides): it ticks the offered
    /// sides only, so with a side of the alliance held by another player "All of" means all that are offered.</summary>
    public static string OfferedAllianceTip(AllianceGroup group) =>
        $"Ticks every side of {group.Name} offered here; a side of {group.Name} another player holds is not offered.";
}
