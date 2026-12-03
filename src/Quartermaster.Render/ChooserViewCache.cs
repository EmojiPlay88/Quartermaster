using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Render;

/// <summary>
/// B22 #106: one chooser's view (<see cref="PlayerView.For"/>) per state and sides, shared by every row and column of a batch grid (its
/// dropdowns and its rows' runs, <see cref="FormulaDialogModel.ChooserViewSource"/>). It is rebuilt when the state object, its change count
/// or fingerprint, the pack, the module or the sides change.
/// </summary>
public sealed class ChooserViewCache
{
    private object? _key;
    private GameState? _view;

    /// <summary>The view of <paramref name="st"/> for <paramref name="sides"/> (built once while nothing above changes).</summary>
    public GameState For(GameState st, RulesPack pack, ModuleModel model, IReadOnlySet<string> sides)
    {
        if (st.IsPlayerView) return st;
        var key = (st, st.ChangeCount, FormulaDialogModel.StateFingerprint(st), pack, model, string.Join("\n", sides.Order(StringComparer.Ordinal)));
        if (_view != null && Equals(_key, key)) return _view;
        _key = key;
        return _view = PlayerView.For(st, pack, model, sides);
    }

    /// <summary>A <see cref="FormulaDialogModel.ChooserViewSource"/> reading this cache with the session's current pack and module.</summary>
    public Func<GameState, IReadOnlySet<string>, GameState> SourceFor(ModuleSession s) =>
        (st, sides) => s.Rules is { } pack ? For(st, pack, s.Model, sides) : st;

    /// <summary>Forgets the view (the next read builds it again).</summary>
    public void Clear()
    {
        _key = null;
        _view = null;
    }
}
