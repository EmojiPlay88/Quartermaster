using System.Globalization;

namespace Quartermaster.Vassal;

/// <summary>
/// B17 #81: how rules text names a layer (a SetLayer output's layer, <c>layer("...")</c>). The first step that finds a layer wins: a layer
/// whose name equals the text (trimmed, case-insensitive); else one whose description equals it; else, for <c>#N</c>, the Nth layer in
/// the order VASSAL's piece editor lists the traits (innermost first, so the reverse of the type string's outermost-first order), counting
/// Layer traits only. A name always wins, so a reference that found a layer by its name before still finds the same layer.
/// </summary>
public static class LayerRefs
{
    /// <summary>The layer the reference names and its trait-state index (outermost first, as <see cref="PieceType.Traits"/>); null when none.</summary>
    public static (int Index, LayerDef Def)? Find(PieceType type, string? reference)
    {
        var want = (reference ?? "").Trim();
        if (want.Length == 0) return null;
        var traits = type.Traits;
        for (var i = 0; i < traits.Count; i++)
            if (traits[i] is LayerDef l && string.Equals(l.Name.Trim(), want, StringComparison.OrdinalIgnoreCase)) return (i, l);
        for (var i = 0; i < traits.Count; i++)
            if (traits[i] is LayerDef l && l.Description.Trim().Length > 0 && string.Equals(l.Description.Trim(), want, StringComparison.OrdinalIgnoreCase))
                return (i, l);
        if (IsNumber(want, out var n) && n >= 1)
        {
            var seen = 0;
            for (var i = traits.Count - 1; i >= 0; i--)
                if (traits[i] is LayerDef l && ++seen == n) return (i, l);
        }
        return null;
    }

    /// <summary>True for <c>#</c> followed by digits (trimmed); <paramref name="n"/> is the number (0 allowed here; the callers want 1 or more).</summary>
    public static bool IsNumber(string? reference, out int n)
    {
        n = 0;
        var t = (reference ?? "").Trim();
        return t.Length >= 2 && t[0] == '#' && t.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0
            && int.TryParse(t.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }

    /// <summary>The layer at trait index <paramref name="index"/> as messages name it: its name, else its description, else <c>#N</c>.</summary>
    public static string Label(PieceType type, int index)
    {
        if (index < 0 || index >= type.Traits.Count || type.Traits[index] is not LayerDef def) return "";
        if (def.Name.Trim() is { Length: > 0 } name) return name;
        if (def.Description.Trim() is { Length: > 0 } desc) return desc;
        var n = 0;
        for (var i = type.Traits.Count - 1; i >= index; i--) if (type.Traits[i] is LayerDef) n++;
        return "#" + n.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// B17 #81: every layer the module's counters can carry (palette entries with their prototypes expanded, and the pieces of its predefined
/// setups), so the validator can tell whether a layer reference finds a layer on some counter. Built once per module.
/// </summary>
public sealed class ModuleLayers
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleModel, ModuleLayers> Cache = new();

    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private int _most;

    /// <summary>The layers of <paramref name="model"/>'s counters (cached per module instance).</summary>
    public static ModuleLayers Of(ModuleModel model) => Cache.GetValue(model, m => new ModuleLayers(m));

    private ModuleLayers(ModuleModel model)
    {
        var log = new DiagnosticLog();
        foreach (var slot in model.Slots)
        {
            try { Add(PieceTypeParser.Parse(model.Expander.ExpandTypeAndState(slot.TypeString, slot.StateString, out _), log, null)); }
            catch (Exception) { }   // an unreadable entry carries no layer here (the module reader reported it)
        }
        foreach (var type in model.SetupPieceTypes)
        {
            try { Add(PieceTypeParser.Parse(type, log, null)); }
            catch (Exception) { }
        }
    }

    private void Add(PieceType t)
    {
        var n = 0;
        foreach (var trait in t.Traits)
        {
            if (trait is not LayerDef l) continue;
            n++;
            if (l.Name.Trim() is { Length: > 0 } name) _names.Add(name);
            if (l.Description.Trim() is { Length: > 0 } desc) _descriptions.Add(desc);
        }
        _most = Math.Max(_most, n);
    }

    /// <summary>True when some counter of the module has a layer the reference finds (<see cref="LayerRefs.Find"/>).</summary>
    public bool Has(string? reference)
    {
        var want = (reference ?? "").Trim();
        if (want.Length == 0) return false;
        return _names.Contains(want) || _descriptions.Contains(want) || (LayerRefs.IsNumber(want, out var n) && n >= 1 && n <= _most);
    }
}
