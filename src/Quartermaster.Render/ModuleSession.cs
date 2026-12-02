using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Render;

/// <summary>An open module (read-only) plus its caches, the current game and the active rules pack. UI-free.</summary>
public sealed class ModuleSession : IDisposable
{
    private readonly string? _rulesRoot;
    private Func<int, int, IReadOnlyList<int>> _roller = DefaultRoller;

    private static IReadOnlyList<int> DefaultRoller(int n, int sides) =>
        Enumerable.Range(0, n).Select(_ => Random.Shared.Next(1, sides + 1)).ToList();

    private ModuleSession(VmodArchive archive, ModuleModel model, DiagnosticLog log, string cacheDir, string? rulesRoot)
    {
        _rulesRoot = rulesRoot;
        Archive = archive;
        Model = model;
        Log = log;
        CacheDir = cacheDir;
        Images = new ImageSource(archive, cacheDir, log);
        Tiler = new BoardTiler(archive, cacheDir, log);
        Counters = new CounterImages(Images);
    }

    public VmodArchive Archive { get; }
    public ModuleModel Model { get; }
    public DiagnosticLog Log { get; }
    public ImageSource Images { get; }
    public BoardTiler Tiler { get; }

    /// <summary>The one cache of counter images for this module (palette, batch grid, outliner, ledger); cleared when the game is replaced.</summary>
    public CounterImages Counters { get; }
    public GameSession? Game
    {
        get => _game;
        private set
        {
            if (ReferenceEquals(_game, value)) return;
            IsReplaying = false;   // any other game replacing the replayed one ends the replay; the turn path sets it again afterwards
            if (_game != null) { _game.Changed -= OnGameChanged; _game.Rewound -= OnGameRewound; _game.ActionClosing = null; }
            _game = value;
            if (_game != null) _game.ActionClosing = SeedsWhenDue;   // B17 #97
            _lastFormerMap = null;   // a new game has never been translated
            if (_game != null) { _game.Changed += OnGameChanged; _game.Rewound += OnGameRewound; }
            // Decided before anything (e.g. seeding the loaded game) can raise ViewChanged: a multi-player game starts public-only.
            if (_game != null) _playerSides = _viewSides = ViewSidesFor(_game);
            ResetView();
        }
    }
    private GameSession? _game;
    private sealed record ViewCache(GameState? View);
    private volatile ViewCache? _cache;   // null = invalid; published as one immutable reference
    private sealed record AccessCache(GameState State, RulesPack? Rules, IReadOnlySet<string> Sides, PieceAccess Access);
    private volatile AccessCache? _access;   // null = invalid; reset with the view
    private IReadOnlySet<string>? _viewSides;
    private IReadOnlySet<string>? _playerSides;

    private void OnGameChanged(GameCommand _) => InvalidateView();

    /// <summary>
    /// B17 #97: at the end of each action, the starting values whose "default when" condition the action made true
    /// (<see cref="LedgerSeeder.BuildWhenSeeds"/>), recorded in that action. Same guards as <see cref="SeedLedgers"/>: never for a guest (the
    /// host's action carries them), a viewer copy or a replayed turn (its log already holds the sender's). Null at once for a pack without
    /// such a property. Never throws.
    /// </summary>
    private GameCommand? SeedsWhenDue(GameState state)
    {
        if (Rules is not { } rules || IsGuest || IsViewerCopy || IsReplaying) return null;
        try { return LedgerSeeder.BuildWhenSeeds(state, rules, Model, Log); }
        catch (Exception ex)
        {
            Log.Add(DiagnosticSeverity.Warning, "rules", $"Could not seed starting values: {ex.Message}");
            return null;
        }
    }
    private void OnGameRewound() => InvalidateView();

    private void AfterGameReplaced()
    {
        // Session-owned so subscriber order never matters: a multi-player game starts public-only until a player takes over.
        if (_game != null) _playerSides = _viewSides = ViewSidesFor(_game);   // null or empty: nothing for an alliance to widen
        ResetView();
        Counters.Clear();
        GameReplaced?.Invoke();
        ViewChanged?.Invoke();
    }

    /// <summary>A guest's snapshot and a viewer copy are already filtered: they are shown whole (null).</summary>
    private IReadOnlySet<string>? ViewSidesFor(GameSession game) =>
        IsGuest || game.ViewerCopy || Players.IsSolo(game.State) ? null : new HashSet<string>();

    private void ResetView() { _cache = null; _access = null; }

    /// <summary>
    /// Per-piece visibility for the current viewer, from the full state (side filters compiled once per state version: the cache is
    /// dropped on every view invalidation and keyed on the state, rules and sides it was built for). Null in solo.
    /// </summary>
    private PieceAccess? Access()
    {
        var game = _game;
        var sides = _viewSides;
        if (game == null || sides == null) return null;
        var st = game.State;
        var rules = Rules;
        var a = _access;
        if (a == null || !ReferenceEquals(a.State, st) || !ReferenceEquals(a.Rules, rules) || !ReferenceEquals(a.Sides, sides))
        {
            a = new AccessCache(st, rules, sides, new PieceAccess(st, rules, Model, sides));
            _access = a;
        }
        return a.Access;
    }

    private void InvalidateView()
    {
        ResetView();
        ViewChanged?.Invoke();
    }

    /// <summary>Raised once per view invalidation, on the thread that raised the change (game change, rewind, rules change, game replaced, sides changed). UIs debounce.</summary>
    public event Action? ViewChanged;

    /// <summary>
    /// The sides whose information is shown and for which the viewer acts (the held set): <see cref="PlayerSides"/> widened by
    /// <see cref="SideFacts.Held"/>, so it includes allies (and reads former side ids as the pack's sides). Null = everything (solo, or a
    /// guest's or viewer copy's already filtered state). Recomputed when the rules change.
    /// </summary>
    public IReadOnlySet<string>? ViewSides => _viewSides;

    /// <summary>
    /// The sides the player at the screen holds themselves (the hot-seat player's, the host seat's, a turn file's local player's), as given to
    /// <see cref="SetViewSides"/>: raw, without allies. Null when <see cref="ViewSides"/> is null. Ownership and seats read this; every
    /// visibility or acting rule reads <see cref="ViewSides"/>.
    /// </summary>
    public IReadOnlySet<string>? PlayerSides => _playerSides;

    /// <summary>Sets the player's own sides (<see cref="PlayerSides"/>, copied) and their held set (<see cref="ViewSides"/>, with allies).</summary>
    public void SetViewSides(IReadOnlySet<string>? sides)
    {
        if (IsGuest || IsViewerCopy) sides = null;   // already filtered: filtering again would hide the player's own sides
        _playerSides = sides == null ? null : new HashSet<string>(sides);
        _viewSides = SideFacts.Held(Rules, _playerSides);   // B8: the one place a local player's held set is formed
        InvalidateView();
    }

    /// <summary>
    /// A rules change re-forms the held sets from the raw sides (a new or removed alliance applies to the open view at once). A former side id
    /// among the player's own sides is first read as the pack's side (B8), so new commands are stamped with a side that exists.
    /// </summary>
    private void RecomputeHeld()
    {
        if (!IsGuest && !IsViewerCopy)
        {
            if (_playerSides is { Count: > 0 } own && SideFacts.FormerMap(Rules) is { } map && own.Any(map.ContainsKey))
                _playerSides = new HashSet<string>(own.Select(id => SideFacts.Canonical(Rules, id)!));
            _viewSides = SideFacts.Held(Rules, _playerSides);
        }
        if (IsGuest) GuestSides = SideFacts.Held(Rules, _guestSides);
    }

    /// <summary>What the current viewer may see: the game state itself when <see cref="ViewSides"/> is null, else a cached filtered copy
    /// (computed lazily on first access after an invalidation).</summary>
    public GameState? View
    {
        get
        {
            var game = _game;
            var sides = _viewSides;
            if (game == null) return null;
            if (sides == null) return game.State;
            var c = _cache;
            if (c == null)
            {
                c = new ViewCache(PlayerView.For(game.State, Rules, Model, sides));
                _cache = c;
            }
            return c.View;
        }
    }

    /// <summary>True when the piece is in <see cref="View"/> (decided from the full state, without building the view).</summary>
    public bool CanSee(string pieceId)
    {
        if (pieceId == null || _game?.State is not { } st) return false;
        return Access() is { } a ? a.CanSee(pieceId) : st.Pieces.ContainsKey(pieceId);
    }

    /// <summary>
    /// The side a formula applied now is run for (its log lines and rolls are stamped with it): null in solo; else the current phase's
    /// acting side when held, else the first held side among the phase's reacting sides (B5 #7), else the player's own first side in pack
    /// order. "Held" is <see cref="ViewSides"/> (with allies: in an ally's phase a run is stamped with the ally's acting side); the last
    /// fallback reads <see cref="PlayerSides"/>, so outside an ally's phase a player's own actions keep their own side (B8).
    /// </summary>
    public string? ActorSide() => ActorSideFor(_viewSides, _playerSides);

    /// <summary>As <see cref="ActorSide()"/> for a player holding <paramref name="sides"/> (null = solo); the host uses it for a guest's intents.</summary>
    public string? ActorSideFor(IReadOnlySet<string>? sides) => ActorSideFor(sides, sides);

    /// <summary>
    /// As <see cref="ActorSide()"/> for a player whose held set (with allies) is <paramref name="sides"/> and whose own sides are
    /// <paramref name="own"/>: the acting side and the reacting sides are looked up in the held set, the pack-order fallback in the own sides
    /// (the held set when <paramref name="own"/> is null or empty).
    /// </summary>
    public string? ActorSideFor(IReadOnlySet<string>? sides, IReadOnlySet<string>? own)
    {
        if (sides == null || sides.Count == 0) return null;
        var pack = Rules;
        if (pack != null && _game?.State is { } st && Sequencer.Current(pack, st) is { } phase)
        {
            if (Sequencer.ActingSide(pack, phase)?.Id is { Length: > 0 } acting && sides.Contains(acting)) return acting;
            if (phase.Reactors is { } reactors)
                foreach (var r in reactors)
                    if (r != null && sides.Contains(r) && pack.Sides.Any(x => x != null && x.Id == r)) return r;
        }
        var mine = own is { Count: > 0 } ? own : sides;
        foreach (var sd in pack?.Sides ?? new List<SideDef>())
            if (sd != null && sd.Id != null && mine.Contains(sd.Id)) return sd.Id;
        return mine.OrderBy(x => x, StringComparer.Ordinal).First();
    }

    /// <summary>Shown in place of a value the current viewer may not see.</summary>
    public const string HiddenText = "hidden";

    /// <summary>Why a formula on another side's unit was refused.</summary>
    public const string OtherSideText = "belongs to a side you don't hold";

    /// <summary>
    /// True when the current viewer may run and apply formulas on this unit: always in solo; for a unit-less run (null); else only for a
    /// visible unit that belongs to a held side or to no side.
    /// </summary>
    public bool CanAct(string? pieceId)
    {
        var sides = _viewSides;
        if (sides == null || pieceId == null) return true;
        return Access() is { } a && a.CanAct(pieceId);
    }

    /// <summary>As <see cref="CanAct"/> for a player holding <paramref name="sides"/> (null = solo); the current view's sides use the cache.</summary>
    public bool CanActFor(string? pieceId, IReadOnlySet<string>? sides)
    {
        if (ReferenceEquals(sides, _viewSides)) return CanAct(pieceId);
        if (sides == null || pieceId == null) return true;
        return _game?.State is { } st && new PieceAccess(st, Rules, Model, sides).CanAct(pieceId);
    }

    /// <summary>True when the current viewer may change this ledger key by hand: always in solo; else a unit they may act on, the global
    /// holder or a holder of a held side or of no side.</summary>
    public bool CanEditLedger(string key) => CanEditLedgerFor(key, _viewSides);

    /// <summary>As <see cref="CanEditLedger"/> for a player holding <paramref name="sides"/> (null = solo).</summary>
    public bool CanEditLedgerFor(string key, IReadOnlySet<string>? sides)
    {
        if (sides == null) return true;
        if (key == null || !LedgerKey.TryParse(key, out var isPiece, out var id)) return false;
        if (isPiece) return CanActFor(id, sides);
        if (id == HolderDef.GlobalId) return true;
        if ((Rules?.Holders ?? new List<HolderDef>()).FirstOrDefault(h => h != null && h.Id == id) is not { } holder) return false;
        return Ownership.SideOfHolder(holder.Id, Rules!, _game?.State) is not { } side || sides.Contains(side);   // the current owner (B9)
    }

    /// <summary>Tooltip suffix of totals that cover only what the viewer may see.</summary>
    public const string VisibleOnlyText = "visible units only";

    /// <summary>True when the view leaves out or masks something of the game (a piece, a mask or a ledger value).</summary>
    public bool ViewFiltered
    {
        get
        {
            if (_viewSides == null || _game?.State is not { } full || View is not { } v || ReferenceEquals(v, full)) return false;
            if (v.Pieces.Count != full.Pieces.Count) return true;
            foreach (var (id, p) in v.Pieces)
                if (!full.Pieces.TryGetValue(id, out var f) || f?.TypeString != p?.TypeString) return true;
            static int Values(GameState st) => st.Ledgers.Values.Sum(inner => inner?.Count ?? 0);
            return Values(v) != Values(full);
        }
    }

    /// <summary>The text with " — visible units only" added when <see cref="ViewFiltered"/>.</summary>
    public string VisibleOnly(string text) => ViewFiltered ? text + " — " + VisibleOnlyText : text;

    public bool CanSeeMap(string mapId)
    {
        if (_viewSides == null || Rules == null) return true;
        var owner = Ownership.SideOfMap(mapId, Rules);
        return owner == null || _viewSides.Contains(owner);
    }
    public string CacheDir { get; }

    public RulesPack? Rules { get; private set; }
    public string? RulesPath { get; private set; }
    public bool RulesDirty { get; private set; }
    public FormulaRunner? Runner { get; private set; }

    /// <summary>Raised after the rules pack changed (new, opened, edited or saved).</summary>
    public event Action? RulesChanged;

    /// <summary>Raised (before <see cref="RulesChanged"/>) when a new, opened or edited pack was applied to the open game and re-seeded it.
    /// Not raised by a plain save. Undone actions are not safe to redo after this (spec 7).</summary>
    public event Action? RulesApplied;

    /// <summary>Raised after <see cref="Game"/> is replaced (new game, setup or loaded save).</summary>
    public event Action? GameReplaced;

    /// <summary>Replaces the dice roller used by <see cref="Runner"/> (tests).</summary>
    public void SetRoller(Func<int, int, IReadOnlyList<int>> roller)
    {
        _roller = roller;
        if (Rules != null) Runner = new FormulaRunner(Rules, Model, _roller);
    }

    /// <summary>Rolls n dice with the given sides using the session roller (the same one formulas use).</summary>
    public IReadOnlyList<int> Roll(int n, int sides) => _roller(n, sides);

    /// <summary>%LOCALAPPDATA%\Quartermaster\cache, redirected by QUARTERMASTER_LAYOUT_ROOT (<see cref="AppDataRoot"/>).</summary>
    public static string DefaultCacheRoot => AppDataRoot.Sub("cache");

    public static ModuleSession Open(string vmodPath) => Open(vmodPath, DefaultCacheRoot, RulesMemory.DefaultRoot);

    /// <param name="rulesRoot">Where the remembered-rules index lives; null disables remembering.</param>
    public static ModuleSession Open(string vmodPath, string cacheRoot, string? rulesRoot = null)
    {
        var archive = VmodArchive.Open(vmodPath);
        try
        {
            var log = new DiagnosticLog();
            var model = ModuleModelBuilder.Build(archive, log);
            var dir = Path.Combine(cacheRoot, archive.Sha256);
            Directory.CreateDirectory(dir);
            var session = new ModuleSession(archive, model, log, dir, rulesRoot);
            session.AutoOpenRemembered();
            return session;
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <param name="players">The player list the game starts with (part of its start, not an undoable command); null or one player = solo.</param>
    public void StartNewGame(Difficulty? difficulty = null, IReadOnlyList<PlayerDef>? players = null)
    {
        RequireNotGuest();
        var state = NewGameBuilder.FromSetupStacks(Model, Log);
        if (difficulty is { } d) state.Difficulty = d;
        SetStartPlayers(state, players);
        Replace(state, $"New game: {state.Pieces.Count} pieces");
    }

    private static void SetStartPlayers(GameState state, IReadOnlyList<PlayerDef>? players)
    {
        var clean = Players.Clean(players);
        state.Players = clean.Count >= 2 ? clean : new List<PlayerDef>();
    }

    /// <param name="players">The player list the game starts with (part of its start, not an undoable command); null or one player = solo.</param>
    public void LoadSetup(SetupDef s, Difficulty? difficulty = null, IReadOnlyList<PlayerDef>? players = null)
    {
        RequireNotGuest();
        if (s.FileEntry == null) { StartNewGame(difficulty, players); return; }
        if (!Archive.HasEntry(s.FileEntry))
            throw new InvalidDataException($"Setup '{s.Name}' refers to '{s.FileEntry}', which is not in the module.");
        using var entry = Archive.OpenEntry(s.FileEntry);
        var save = SaveFileReader.Read(entry);
        var state = SaveImporter.Import(save, Model, Log).State;
        if (difficulty is { } d) state.Difficulty = d;
        SetStartPlayers(state, players);
        Replace(state, $"Setup \"{s.Name}\" loaded: {state.Pieces.Count} pieces");
    }

    public void LoadNative(string path)
    {
        RequireNotGuest();
        var loaded = NativeSave.Read(path);
        if (!string.Equals(loaded.ModuleSha256, Archive.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This save was made with a different module and cannot be loaded here.");
        Game = loaded;
        if (loaded.LoadNotice is { } notice) Log.Add(DiagnosticSeverity.Warning, "save", notice);
        WarnIfSaveRulesDiffer(loaded);
        MapFormerSides();
        SeedLedgers();
        WarnResetsNotRun();
        AfterGameReplaced();
    }

    /// <summary>B20 #103: a loaded game standing in a phase whose ResetAt properties (under this pack) were not reset when it was entered
    /// gets one warning naming them; nothing is reset (values may have been written since the phase began, and a load changes nothing).</summary>
    private void WarnResetsNotRun()
    {
        if (Rules is not { } pack || Game is not { } g || g.State.Position is not { } pos) return;
        var missing = ResetPlan.NotResetOnEntry(g.Log, g.State, pack);
        if (missing.Count == 0 || pack.Phases.FirstOrDefault(p => p.Id == pos.PhaseId) is not { } phase) return;
        Log.Add(DiagnosticSeverity.Warning, "rules", ResetPlan.NotResetText(string.IsNullOrWhiteSpace(phase.Name) ? phase.Id : phase.Name, missing));
    }

    public void SaveNative(string path)
    {
        if (Game == null) throw new InvalidOperationException("There is no game to save.");
        if (IsGuest) throw new InvalidOperationException(GuestSaveText);
        if (IsViewerCopy) throw new InvalidOperationException(ViewerCopyText);
        RequireNotReplaying();
        if (Rules != null) Game.RulesSha256 = SafeHash(Rules) ?? Game.RulesSha256;
        NativeSave.Write(path, Game);
    }

    // ---- rules ----

    public void NewRules(string name)
    {
        RequireNoGuestRules();
        RequireNotReplaying();
        Commit(RulesPackIo.CreateEmpty(name, Archive.Sha256), null, dirty: true);
    }

    /// <summary>An online guest plays with the host's pack: it is read-only here (nothing edits, replaces or saves it).</summary>
    public const string GuestRulesText = "The rules pack belongs to the host's game and is read-only here.";

    private void RequireNoGuestRules()
    {
        if (IsGuest) throw new InvalidOperationException(GuestRulesText);
    }

    /// <summary>Loads a pack. Throws (e.g. InvalidDataException) without changing the session when it cannot be read.</summary>
    public void OpenRules(string path)
    {
        RequireNoGuestRules();
        RequireNotReplaying();
        var pack = RulesPackIo.Load(path);
        Commit(pack, path, dirty: false);
        if (!string.Equals(pack.ModuleSha256, Archive.Sha256, StringComparison.OrdinalIgnoreCase))
            Log.AddOnce("rules-module-mismatch:" + path, DiagnosticSeverity.Warning, "rules", "Rules pack was made for a different module", path);
        Remember(path);
    }

    public void SaveRules(string? path = null)
    {
        RequireNoGuestRules();
        var pack = Rules ?? throw new InvalidOperationException("There are no rules to save.");
        var target = path ?? RulesPath ?? throw new InvalidOperationException("Choose where to save the rules pack.");
        RulesPackIo.Save(pack, target);
        var hash = RulesPackIo.ComputeSha256(pack);
        RulesPath = target;
        RulesDirty = false;
        if (Game != null) Game.RulesSha256 = hash;
        Remember(target);
        ResetView();
        RulesChanged?.Invoke();
        ViewChanged?.Invoke();
    }

    /// <summary>Applies the edit first; nothing changes (and no event fires) if it throws.</summary>
    public void UpdateRules(Func<RulesPack, RulesPack> edit)
    {
        RequireNoGuestRules();
        RequireNotReplaying();
        var current = Rules ?? throw new InvalidOperationException("There are no rules to edit.");
        var edited = edit(current);
        var next = edited with
        {
            Id = string.IsNullOrEmpty(edited.Id) ? current.Id : edited.Id,
            ModuleSha256 = string.IsNullOrEmpty(edited.ModuleSha256) ? current.ModuleSha256 : edited.ModuleSha256,
        };
        var runner = new FormulaRunner(next, Model, _roller);
        Rules = next;
        Runner = runner;
        RulesDirty = true;
        RecomputeHeld();
        MapFormerSides();
        SeedLedgers();
        ResetView();
        if (Game != null) RulesApplied?.Invoke();
        ResetView();
        RulesChanged?.Invoke();
        ViewChanged?.Invoke();
    }

    private void Commit(RulesPack pack, string? path, bool dirty)
    {
        RequireNotReplaying();
        var runner = new FormulaRunner(pack, Model, _roller);
        Rules = pack;
        RulesPath = path;
        RulesDirty = dirty;
        Runner = runner;
        RecomputeHeld();
        if (Game != null)
        {
            Game.RulesSha256 = SafeHash(pack);
            MapFormerSides();
            SeedLedgers();
            ResetView();
            RulesApplied?.Invoke();
        }
        ResetView();
        RulesChanged?.Invoke();
        ViewChanged?.Invoke();
    }

    private void Remember(string path)
    {
        // A pack received from a host (guest mode) is never remembered for this module.
        if (_rulesRoot != null && !IsGuest) RulesMemory.Remember(_rulesRoot, Archive.Sha256, path);
    }

    private void AutoOpenRemembered()
    {
        if (_rulesRoot == null) return;
        var path = RulesMemory.LastFor(_rulesRoot, Archive.Sha256);
        if (path == null) return;
        try
        {
            if (File.Exists(path) || Directory.Exists(path)) OpenRules(path);
        }
        catch (Exception ex)
        {
            Log.Add(DiagnosticSeverity.Warning, "rules", $"Could not open the remembered rules pack: {ex.Message}", path);
        }
    }

    private void WarnIfSaveRulesDiffer(GameSession loaded)
    {
        if (Rules == null || loaded.RulesSha256 == null) return;
        var hash = SafeHash(Rules);
        if (hash != null && !string.Equals(hash, loaded.RulesSha256, StringComparison.OrdinalIgnoreCase))
            Log.Add(DiagnosticSeverity.Warning, "rules", "Save was made with a different version of the rules pack");
    }

    private static string? SafeHash(RulesPack pack)
    {
        try { return RulesPackIo.ComputeSha256(pack); }
        catch (Exception) { return null; }
    }

    private IReadOnlyDictionary<string, string>? _lastFormerMap;

    /// <summary>
    /// B8: reads former side ids in the open game as the pack's sides (<see cref="GameSession.MapSides"/>), in memory only. Skipped for a guest,
    /// a replayed turn, a pack without former ids, and a map equal by content to the one last applied to this game. Call outside any action scope.
    /// </summary>
    private void MapFormerSides()
    {
        if (Game == null || Rules == null || IsGuest || IsReplaying) return;
        var map = SideFacts.FormerMap(Rules);
        if (map == null) { _lastFormerMap = null; return; }
        var last = _lastFormerMap;
        if (last != null && last.Count == map.Count && map.All(kv => last.TryGetValue(kv.Key, out var v) && v == kv.Value)) return;
        // The former ids this game actually uses (state or history: genesis, log, redo), found before the translation removes them.
        var used = map.Where(kv => Game.UsesSides(new Dictionary<string, string> { [kv.Key] = kv.Value })).ToList();
        bool changed;
        try { changed = Game.MapSides(map); }
        catch (InvalidOperationException ex) { Log.Add(DiagnosticSeverity.Warning, "sides", $"Could not read former side ids: {ex.Message}"); return; }   // not remembered: a later change retries
        _lastFormerMap = map;
        if (!changed) return;
        string NameOf(string id) => Rules.Sides.FirstOrDefault(x => x.Id == id) is { } d && !string.IsNullOrWhiteSpace(d.Name) ? d.Name : id;
        var items = new List<string>();
        foreach (var side in Rules.Sides)
            foreach (var f in side.FormerIds ?? new List<string>())
                if (used.Any(u => u.Key == f && u.Value == side.Id)) items.Add($"\"{f}\" → {NameOf(side.Id)}");
        if (items.Count > 0)
            Log.Add(DiagnosticSeverity.Info, "sides", $"Former side ids in the game now read as the rules pack's sides: {string.Join(", ", items)}");
        var players = Game.State.Players ?? new List<PlayerDef>();
        foreach (var id in used.Select(u => u.Value).Distinct(StringComparer.Ordinal))
            if (players.Count(p => p?.Sides != null && p.Sides.Contains(id)) > 1)
                Log.Add(DiagnosticSeverity.Warning, "sides", $"{NameOf(id)} is now held by more than one player; change it in Game → Players…");
    }

    /// <summary>Executes a SeedLedger for sheet-bound properties not yet in the ledger. Never throws.</summary>
    public void SeedLedgers()
    {
        if (Game == null || Rules == null || IsGuest || IsViewerCopy || IsReplaying) return;   // guests never execute; a viewer copy is read-only; a replayed turn stays the sender's
        try
        {
            var seed = LedgerSeeder.BuildSeeds(Game.State, Rules, _ => true, Model, Log);
            if (seed != null) Game.Execute(seed);
        }
        catch (Exception ex)
        {
            Log.Add(DiagnosticSeverity.Warning, "rules", $"Could not seed starting values: {ex.Message}");
        }
    }

    /// <summary>
    /// Seeds after a piece was added: when <paramref name="added"/> is a clone (<see cref="AddPiece.CloneOf"/>) of a piece that still exists,
    /// first a SeedLedger copying the source's stored values (<see cref="LedgerSeeder.BuildCloneSeeds"/>), then <see cref="SeedLedgers"/>.
    /// Same guards as <see cref="SeedLedgers"/>. Callers run it inside the add's action scope: the clone seed is not folding. Never throws.
    /// </summary>
    public void SeedAfterAdd(AddPiece added)
    {
        if (Game == null || Rules == null || IsGuest || IsViewerCopy || IsReplaying || added == null) return;
        if (added.CloneOf is { } source && added.PieceId != null && Game.State.Pieces.ContainsKey(source))
        {
            try
            {
                var copy = LedgerSeeder.BuildCloneSeeds(Game.State, Rules, Model, added.PieceId, source, Log);
                if (copy != null) Game.Execute(copy);
            }
            catch (Exception ex)
            {
                Log.Add(DiagnosticSeverity.Warning, "rules", $"Could not copy the clone's values: {ex.Message}");
            }
        }
        SeedLedgers();
    }

    /// <summary>Starts a game from a freshly built state. The builders log one "placed" row per piece; replace those with a single summary entry.</summary>
    private void Replace(GameState state, string summary)
    {
        state.Log.Clear();
        state.Log.Add(new LogEntry(1, LogKind.System, summary, "local", null, null, DateTimeOffset.UtcNow));
        if (string.IsNullOrEmpty(state.GameId)) state.GameId = Guid.NewGuid().ToString("N");
        Game = new GameSession(state, Archive.Sha256);
        if (Rules != null) Game.RulesSha256 = SafeHash(Rules);
        SeedLedgers();
        Game.Rebase();   // the start seed is part of genesis, not an undoable action
        AfterGameReplaced();
    }

    // ---- online guest mode and viewer copies (spec 5, 8a.3) ----

    public const string GuestSaveText = "Only the host can save the online game. Use Export Viewer Copy… to keep your view.";
    public const string GuestUndoText = "Only the host can undo";
    public const string ViewerCopyText = "Viewer copy — a player's view of an online game. It is read-only and cannot be continued.";
    public const string GuestBusyText = "Leave the online game first.";

    /// <summary>
    /// True while this session shows an online game as a guest: <see cref="Game"/> is the host's latest filtered snapshot (no history,
    /// so nothing to undo), <see cref="ViewSides"/> is null (already filtered), nothing is seeded or saved, and actions go to the host.
    /// </summary>
    public bool IsGuest { get; private set; }

    /// <summary>The sides the guest holds (from the latest snapshot's player list), widened by <see cref="SideFacts.Held"/> so it includes
    /// allies; null outside guest mode or before a side is held. Recomputed when the host's pack arrives.</summary>
    public IReadOnlySet<string>? GuestSides { get; private set; }

    /// <summary>The guest's own sides as the snapshot gave them (raw, without allies).</summary>
    private IReadOnlySet<string>? _guestSides;

    /// <summary>True when the open game is a viewer copy (read-only; every action is blocked).</summary>
    public bool IsViewerCopy => _game?.ViewerCopy == true;

    /// <summary>False for a guest, a viewer copy and a half-replayed turn (the game opened before the turn is the last save).</summary>
    public bool CanSave => Game != null && !IsGuest && !IsViewerCopy && !IsReplaying;

    /// <summary>The banner shown over a viewer copy; null for any other game.</summary>
    public string? ViewerBanner => IsViewerCopy ? ViewerCopyText : null;

    private void RequireNotGuest()
    {
        if (IsGuest) throw new InvalidOperationException(GuestBusyText);
    }

    /// <summary>Switches this session to guest mode: the open game (if any) is closed until the host's first snapshot arrives.</summary>
    public void EnterGuestMode()
    {
        if (IsGuest) return;
        IsGuest = true;
        GuestSides = null;
        _guestSides = null;
        _viewSides = null;
        _playerSides = null;
        if (Game == null) { ResetView(); ViewChanged?.Invoke(); return; }
        Game = null;
        AfterGameReplaced();
    }

    /// <summary>
    /// Guest mode: shows the host's filtered snapshot. The first one replaces the game (<see cref="GameReplaced"/>); later ones replace
    /// its state in place (a rewind-like refresh: <see cref="GameSession.Rewound"/>, then <see cref="ViewChanged"/>). No command runs.
    /// </summary>
    /// <param name="sides">The sides this guest holds (null = none yet).</param>
    public void ApplySnapshot(GameState filtered, IReadOnlySet<string>? sides = null)
    {
        ArgumentNullException.ThrowIfNull(filtered);
        if (!IsGuest) throw new InvalidOperationException("Not an online guest.");
        // A host's snapshot is a view, even from an older host that does not set the flag; once the game is over it is the full state
        // (B7 #73, HiddenValues.SeesEverything) and keeps the host's flag: a B7 host sends the full clone, an older host's view stays a view.
        if (filtered.GameOver == null) filtered.IsPlayerView = true;
        // ViewSides travels in the snapshot; one from an older host has none, so its own empty holders keep failing closed.
        _guestSides = sides == null ? null : new HashSet<string>(sides);
        GuestSides = SideFacts.Held(Rules, _guestSides);   // B8: the guest's held set, with allies
        if (Game is { } g)
        {
            g.ReplaceWithSnapshot(filtered);   // Rewound → view invalidated
            return;
        }
        var session = new GameSession(filtered, Archive.Sha256);
        if (Rules != null) session.RulesSha256 = SafeHash(Rules);
        Game = session;
        AfterGameReplaced();
    }

    /// <summary>
    /// Guest mode: the rules pack the host sent, held in memory only (no path, so a plain save asks where; never remembered, never
    /// seeded into the snapshot). Raises <see cref="RulesChanged"/> and <see cref="ViewChanged"/>; not <see cref="RulesApplied"/>.
    /// </summary>
    public void LoadGuestRules(RulesPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (!IsGuest) throw new InvalidOperationException("Not an online guest.");
        var runner = new FormulaRunner(pack, Model, _roller);
        Rules = pack;
        RulesPath = null;
        RulesDirty = false;
        Runner = runner;
        RecomputeHeld();
        if (Game != null) Game.RulesSha256 = SafeHash(pack);
        ResetView();
        RulesChanged?.Invoke();
        ViewChanged?.Invoke();
    }

    /// <summary>
    /// Guest mode: writes the current filtered snapshot as a read-only save (a viewer copy). It holds only what this guest was sent,
    /// has no history and opens with a banner, all actions blocked.
    /// </summary>
    public void ExportViewerCopy(string path)
    {
        if (!IsGuest) throw new InvalidOperationException("Only an online guest exports a viewer copy.");
        if (Game is not { } g) throw new InvalidOperationException("There is no game to export yet.");
        var copy = new GameSession(g.State.DeepClone(), Archive.Sha256) { ViewerCopy = true, RulesSha256 = g.RulesSha256 };
        NativeSave.Write(path, copy);
    }

    // ---- turn files (spec 6) ----

    /// <summary>Why an action was refused while a received turn is being replayed.</summary>
    public const string ReplayingText = "Finish the replay first.";

    /// <summary>Exact copy: a turn file made with another module.</summary>
    public const string DifferentModuleTurnText = "This turn file belongs to a different module";

    /// <summary>
    /// True while a received turn is being replayed step by step (<see cref="TurnReplayModel"/>): every action through
    /// <see cref="LocalActions"/> is refused with <see cref="ReplayingText"/>. Saving is off meanwhile (<see cref="CanSave"/> is false), so a half-replayed
    /// game is never saved. Cleared when the replay finishes or fails, and whenever another game replaces the replayed one.
    /// </summary>
    public bool IsReplaying { get; private set; }

    /// <summary>No rules change and no save while a turn is half-replayed.</summary>
    private void RequireNotReplaying()
    {
        if (IsReplaying) throw new InvalidOperationException(ReplayingText);
    }

    /// <summary>Opens a received turn for step replay: the open game is replaced (as when opening a save) by the turn's start.</summary>
    public TurnReplayModel OpenTurn(TurnFile turn, string localPlayerId, TurnIdentity? identity = null) =>
        new(this, turn, localPlayerId, identity);

    /// <summary>
    /// Replaces the game by a turn's start session (the same replace path as <see cref="LoadNative"/>, without seeding: the receiver's
    /// game must stay exactly the sender's) and marks the session as replaying. An open viewer copy is replaced like any other game
    /// (it is read-only, not locked in).
    /// </summary>
    internal void BeginTurnReplay(GameSession start)
    {
        ArgumentNullException.ThrowIfNull(start);
        RequireNotGuest();
        if (IsReplaying) throw new InvalidOperationException(ReplayingText);
        if (!string.Equals(start.ModuleSha256, Archive.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(DifferentModuleTurnText);
        Game = start;
        IsReplaying = true;
        WarnIfSaveRulesDiffer(start);
        AfterGameReplaced();
    }

    /// <summary>The replay finished: actions are allowed again and the view narrows to <paramref name="sides"/> (null = everything).</summary>
    internal void EndTurnReplay(GameSession replayed, IReadOnlySet<string>? sides)
    {
        if (!ReferenceEquals(_game, replayed)) return;
        IsReplaying = false;
        SetViewSides(sides);
    }

    /// <summary>A replay failed: the game the user had before opening the turn comes back, with its view.</summary>
    internal void RestoreAfterFailedReplay(GameSession replayed, GameSession? before, IReadOnlySet<string>? sides)
    {
        if (!ReferenceEquals(_game, replayed)) return;
        Game = before;   // also clears IsReplaying
        AfterGameReplaced();
        if (before != null) SetViewSides(sides);
    }

    public bool Disposed { get; private set; }

    public void Dispose() { Disposed = true; Archive.Dispose(); }
}
