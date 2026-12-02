using System.Xml;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Quartermaster.Core;
using Quartermaster.Desktop.Formulas;
using Quartermaster.Desktop.Input;
using Quartermaster.Desktop.Map;
using Quartermaster.Desktop.Shell;
using Quartermaster.Render;
using Quartermaster.Vassal;

namespace Quartermaster.Desktop;

/// <summary>
/// The main window shell, ported from WinForms MainForm (stage 1): File / Edit / View / Tools menus, the main toolbar, one tab per visible
/// map, the counter palette, open/save of native games, the unsaved-changes prompt and the command line. Every dialog goes through <see cref="IDialogs"/>.
/// The public methods (<see cref="OpenModule"/>, <see cref="StartSetup"/>, <see cref="SaveGame"/>, <see cref="OpenGame"/>) act at once,
/// without questions; the menu commands ask first, as WinForms.
/// </summary>
public partial class MainWindow : Window
{
    const string Caption = "Quartermaster";
    const string UnsavedText = "The current game has unsaved changes. Discard them?";
    const string AbandonReplayText = "Abandon this replay?";
    /// <summary>WinForms MainForm.History.FloorTip.</summary>
    internal const string FloorTip = "Undo stops here: this game was loaded from a save without undo history.";
    static readonly FileFilter ModuleFilter = new("VASSAL modules (*.vmod)", "*.vmod");
    static readonly FileFilter SaveFilter = new("Quartermaster saves (*.qsave)", "*.qsave");
    static readonly FileFilter AllFiles = new("All files (*.*)", "*");

    readonly IDialogs _dialogs;
    readonly string _cacheRoot;
    readonly string? _rulesRoot;
    readonly CommandRouter _router = new();
    readonly List<MenuItem> _needsModule = new();
    readonly List<MenuItem> _needsGame = new();
    readonly List<(string Id, Control Item)> _gated = new();   // menu items and toolbar buttons whose state comes from CommandAvailability
    static readonly FileFilter RulesFilter = new("Rules packs (*.qrules)", "*.qrules");
    readonly MenuItem _showGrid;
    readonly MenuItem _viewLog;
    LogPanel? _log;
    const double DefaultLogHeight = 170;
    double _logHeight = DefaultLogHeight;   // WinForms default; follows the splitter
    MenuItem? _editUndo, _editRedo, _editStepBack, _editStepBackTo;
    Button? _tbUndo, _tbRedo, _tbStepBack;
    readonly DiceTools _dice;

    ModuleSession? _session;
    PhaseController? _phases;
    HistoryController? _history;
    ActionPortSwitch? _actions;
    GameSession? _hookedGame;
    string? _savePath;
    bool _recoveredAutosave;   // the open game came from an autosave file; Save goes to Save As
    bool _dirty;
    bool _historyRefreshQueued;
    bool _closeConfirmed, _closeAsking, _closed;
    Task? _closeQuestion;   // the close questions being asked (Back to launcher waits for them)
    readonly string _layoutRoot;

    /// <summary>The app's window: real dialogs, the default cache and remembered-rules folders.</summary>
    public MainWindow() : this(new Dialogs(), ModuleSession.DefaultCacheRoot, RulesMemory.DefaultRoot, null) { }

    /// <param name="dialogs">Every dialog the window shows (tests pass a fake).</param>
    /// <param name="cacheRoot">Where module caches (tiles) go (<see cref="ModuleSession.Open(string, string, string?)"/>).</param>
    /// <param name="rulesRoot">The remembered-rules index; null disables remembering.</param>
    /// <param name="layoutRoot">Where layout memory (left split, floating windows per module) is kept; null = the app data folder.</param>
    public MainWindow(IDialogs dialogs, string cacheRoot, string? rulesRoot, string? layoutRoot = null)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _cacheRoot = cacheRoot;
        _rulesRoot = rulesRoot;
        _layoutRoot = layoutRoot ?? AppDataRoot.Path;
        SettingsStore = new SettingsStore(_layoutRoot);
        LoadSettings();
        InitializeComponent();
        InitViewParts();
        InitPhaseUi(layoutRoot);
        InitAlertUi();
        InitTools();
        InitLedger();
        _showGrid = new MenuItem { Header = MenuText.FromWinForms("Show &Grid"), ToggleType = MenuItemToggleType.CheckBox };
        _viewLog = new MenuItem { Header = MenuText.FromWinForms("&Log"), ToggleType = MenuItemToggleType.CheckBox };
        InitTrees(layoutRoot);
        InitOutliner();
        InitHotSeat();
        InitTurns();
        _router.Guard = Guard;
        _dice = new DiceTools(this, () => _session, () => _actions, _dialogs, _router, Guard, RunAsync, SetStatus, () => StatusText);
        RegisterCommands();
        BuildMenu();
        BuildToolbar();

        Maps.StatusChanged += (view, loc, zoom) =>
        {
            if (!ReferenceEquals(view, Maps.ActiveView)) return;
            if (loc != null) SbLocation.Text = loc;
            SbZoom.Text = zoom;
        };
        Maps.DropMessage += SetStatus;
        // Game master mode adds "Delete counter"; Settings "ask before deleting" (WinForms MapWindow.PieceMenuHooks).
        Maps.MenuServices = new MapMenuServices
        {
            Dialogs = _dialogs, Gesture = _router.Gesture, SaveAsPicture = SaveMapAsPictureAsync,
            GameMaster = () => GameMaster, ConfirmDelete = () => SettingsStore.Current.ConfirmDelete,
            ShowFormula = (formulaId, pieceId) => { if (_session is { } s) FormulaWindows.Show(this, s, formulaId, pieceId, null); },
            AskSealed = (formulaId, pieceId) => { if (_actions?.AskSealed(formulaId, pieceId) is { } why) SetStatus(why); },
            ShowFormulaBatch = (formulaId, pieceIds) =>
            {
                if (_session is { } s && _actions is { } port) FormulaWindows.ShowMenuBatch(this, s, port, formulaId, pieceIds, null);
            },
            ShowInLedger = ShowInLedger,
        };
        Maps.TilingProgress += (view, f) => { if (ReferenceEquals(view, Maps.ActiveView)) SetTilingProgress(f); };
        Maps.ActiveViewChanged += () =>
        {
            SetTilingProgress(Maps.ActiveView?.Preparing);
            if (Maps.ActiveView == null) SbLocation.Text = SbZoom.Text = "-";   // no tab open
        };
        Maps.OpenMapsChanged += SaveOpenMaps;
        StartSettings();
        UpdateUi();
        UpdateTitle();
    }

    // ---------- public surface ----------

    /// <summary>The open module (null before one is opened).</summary>
    public ModuleSession? Session => _session;

    /// <summary>The action port every game change goes through (WinForms MainForm.Actions): <see cref="LocalActions"/> behind a switch.</summary>
    public IActionPort? Actions => _actions;

    /// <summary>Undo / redo history of the open module's game.</summary>
    public HistoryController? History => _history;

    /// <summary>The phase controller of the open module (WinForms MainForm.Phases); null without one.</summary>
    public PhaseController? PhaseControl => _phases;

    /// <summary>Command ids (CommandDefaults) with their shortcuts and handlers; the window's KeyDown goes through it.</summary>
    public CommandRouter Commands => _router;

    /// <summary>The map tabs.</summary>
    public MapTabs MapTabs => Maps;

    /// <summary>The counter palette.</summary>
    public PaletteDock Palette => PaletteHost;

    /// <summary>The main toolbar under the menu bar.</summary>
    public MainToolbar Toolbar => ToolbarHost;

    /// <summary>The status bar's turn label ("Turn 3 · Movement") and whether it shows (only with a game).</summary>
    public string TurnText => SbTurn.Text ?? "";
    public bool TurnLabelVisible => SbTurnBox.IsVisible;

    /// <summary>True when closing would ask (WinForms ConfirmDiscard): a savable game changed since it was started, opened or saved.</summary>
    public bool HasUnsavedChanges => _dirty && _session is { Game: not null, CanSave: true };

    /// <summary>The current file of the game (null until saved or opened, or for a recovered autosave).</summary>
    public string? SavePath => _savePath;

    /// <summary>Status bar texts.</summary>
    public string StatusText => SbMessage.Text ?? "";
    public string LocationText => SbLocation.Text ?? "";
    public string ZoomText => SbZoom.Text ?? "";
    public string ModuleText => SbModule.Text ?? "";
    internal bool StatusTilingVisible => SbTiling.IsVisible;

    /// <summary>Opens a module (no game yet) and shows its maps and palette. On failure shows the WinForms message and keeps everything as
    /// it was. No question is asked: the caller decides about unsaved changes.</summary>
    public bool OpenModule(string path)
    {
        ModuleSession next;
        try
        {
            next = ModuleSession.Open(path, _cacheRoot, _rulesRoot);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not open '{path}':\n{ex.Message}");
            return false;
        }

        CloseSession();
        _session = next;
        OpenedModulePath = path;
        ReportSettingsProblems(next);
        _savePath = null;
        _recoveredAutosave = false;
        _dirty = false;
        next.GameReplaced += OnGameReplacedAnyThread;
        next.ViewChanged += OnViewChangedAnyThread;
        next.RulesChanged += OnRulesChangedAnyThread;
        CreatePhases(next);
        Maps.Bind(next, () => _actions, _layout.LoadOpenMaps(next.Archive.Sha256), _layout.LoadSelectedMap(next.Archive.Sha256));
        PaletteHost.Bind(next);
        LoadTrees(next);
        CreateLog(next);
        SbModule.Text = $"{next.Model.Name} {next.Model.Version}".Trim();
        SbLocation.Text = "-";
        SbZoom.Text = "-";
        SetStatus("");
        CreateTools(next);
        HookGame();
        UpdateUi();
        UpdateTitle();
        return true;
    }

    /// <summary>
    /// Starts a game: the module's setup at <paramref name="index"/>, or a new game from the module for null (command line --new).
    /// An index out of range starts a new game and logs a warning, as WinForms --setup.
    /// </summary>
    public void StartSetup(int? index, Difficulty? difficulty = null)
    {
        var s = _session ?? throw new InvalidOperationException("Open a module first.");
        FlushNotes();   // pending note text goes into the game that is about to be replaced
        if (index is not { } idx) s.StartNewGame(difficulty);
        else if (idx >= 0 && idx < s.Model.Setups.Count) s.LoadSetup(s.Model.Setups[idx], difficulty);
        else
        {
            s.Log.Add(DiagnosticSeverity.Warning, "startup", $"--setup {idx} is out of range (module has {s.Model.Setups.Count}); starting a new game.");
            s.StartNewGame(difficulty);
        }
    }

    /// <summary>Saves the game to <paramref name="path"/> (native .qsave, the WinForms format) and makes it the current file.</summary>
    public void SaveGame(string path)
    {
        var s = _session ?? throw new InvalidOperationException("There is no game to save.");
        s.SaveNative(path);
        _savePath = path;
        _recoveredAutosave = false;
        _dirty = false;
        UpdateTitle();
    }

    /// <summary>Loads a native save (WinForms or Desktop) into the open module and tracks it as the current file (autosaves never are).</summary>
    public void OpenGame(string path)
    {
        var s = _session ?? throw new InvalidOperationException("Open a module first.");
        FlushNotes();
        s.LoadNative(path);
        _recoveredAutosave = Autosaver.IsAutosavePath(path, _layoutRoot);
        _savePath = _recoveredAutosave ? null : path;
        _dirty = false;
        UpdateTitle();
    }

    /// <summary>
    /// The command line, as WinForms StartGameFor: opens the module, then the setup (--setup), a new game (--new), or the setup chooser.
    /// </summary>
    public void ApplyStartup(StartupArgs args)
    {
        if (args.ModulePath is not { } path || !OpenModule(path)) return;
        NoteModuleOpened(path);   // a window the launcher loop runs (WinForms marks a command-line module played too)
        Guard(() => LoadRulesFromArgs(args));   // as WinForms: the pack is in place before the first game starts
        if (args.SetupIndex is { } idx) Guard(() => StartSetup(idx));
        else if (args.NewGame) Guard(() => StartSetup(null));
        else
        {
            RunAsync(async () => { await ChooseAndStartAsync(preselectNew: false); MaybeAutoTour(); });
            return;
        }
        MaybeAutoTour();
    }

    /// <summary>The menu bar in WinForms notation: top menu label → its item labels (separators skipped), in order.</summary>
    public OrderedDictionary<string, IReadOnlyList<string>> MenuLabels()
    {
        var result = new OrderedDictionary<string, IReadOnlyList<string>>();
        foreach (var top in MainMenu.Items.OfType<MenuItem>().Where(t => t.IsVisible))   // as the bar shows it (Game only while online)
            result[MenuText.ToWinForms((string)top.Header!)] = top.Items.OfType<MenuItem>().Select(i => MenuText.ToWinForms((string)i.Header!)).ToList();
        return result;
    }

    /// <summary>The menu item with this WinForms label (exact, or the first that starts with it when <paramref name="prefix"/>), any depth.</summary>
    public MenuItem? FindMenuItem(string label, bool prefix = false)
    {
        static IEnumerable<MenuItem> All(ItemsControl c) => c.Items.OfType<MenuItem>().SelectMany(i => new[] { i }.Concat(All(i)));
        return All(MainMenu).FirstOrDefault(i => i.Header is string h && (prefix ? MenuText.ToWinForms(h).StartsWith(label, StringComparison.Ordinal) : MenuText.ToWinForms(h) == label));
    }

    /// <summary>Clicks a menu item as the user would (tests).</summary>
    internal void ClickMenu(string label)
    {
        var mi = FindMenuItem(label) ?? throw new ArgumentException("no menu item " + label);
        if (!mi.IsEffectivelyEnabled) return;
        // As Avalonia's DefaultMenuInteractionHandler.Click: a check item flips first, then Click is raised.
        if (mi.ToggleType == MenuItemToggleType.CheckBox && mi.ItemCount == 0) mi.IsChecked = !mi.IsChecked;
        mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    /// <summary>Closes without asking (tests' cleanup).</summary>
    internal void ForceClose()
    {
        _closeConfirmed = true;
        Close();
    }

    void LoadRulesFromArgs(StartupArgs args)
    {
        if (_session is not { } s) return;
        if (args.RulesPath != null) s.OpenRules(args.RulesPath);
        else if (args.NewRulesName != null) s.NewRules(args.NewRulesName);
    }

    // ---------- menus and commands ----------

    void RegisterCommands()
    {
        // The map tools act on the selected tab (WinForms: the active map window). Letter shortcuts only fire with the map focused.
        _router.SetHandler("tool.los", () => Available(Maps.ActiveView != null && Avail("tool.los"), () => Maps.ActiveView!.ToggleLos()));
        _router.SetHandler("view.hideCounters", () => Available(Maps.ActiveView != null, () => Maps.ActiveView!.ToggleHideCounters()));
        _router.SetHandler("view.log", () => Available(Avail("view.log"), ToggleLog));
        _router.SetHandler("file.openModule", () => RunAsync(OpenModuleDialogAsync));
        _router.SetHandler("file.newGame", () => Available(Avail("file.newGame"), () => RunAsync(NewGameAsync)));
        _router.SetHandler("file.openGame", () => Available(Avail("file.openGame"), () => RunAsync(OpenGameDialogAsync)));
        _router.SetHandler("file.saveGame", () => Available(Avail("file.saveGame"), () => RunAsync(() => SaveGameAsync(false))));
        _router.SetHandler("file.saveGameAs", () => Available(Avail("file.saveGameAs"), () => RunAsync(() => SaveGameAsync(true))));
        // WinForms MainForm.BuildToolbar: F5 / F6 roll (false without a game lets the key through); Ctrl+Right is Next turn.
        _router.SetHandler("dice.1d6", () => _dice.Roll(DiceTurnActions.OneD6));
        _router.SetHandler("dice.2d6", () => _dice.Roll(DiceTurnActions.TwoD6));
        _router.SetHandler("turn.next", NextTurnCommand);
        _router.SetHandler("tools.workbench", WorkbenchCommand);   // runs while replaying too: ShowWorkbench says why it refuses
        _router.SetHandler("tools.settings", () => RunAsync(ShowSettingsAsync));
    }

    /// <summary>WinForms NextTurnCommand (Ctrl+Right): Next Phase when the rules pack has phases, otherwise the plain turn counter.</summary>
    bool NextTurnCommand()
    {
        if (_session?.Game == null || _dispatch == null) return false;
        var t = _dispatch.NextTurnCommand(() => { _dice.Core.StepTurn(1); return true; });
        RunAsync(() => t);
        return !t.IsCompletedSuccessfully || t.Result;
    }

    /// <summary>Whether a gated command is available now (<see cref="CommandAvailability"/>, the WinForms rules).</summary>
    bool Avail(string id) => CommandAvailability.For(_session, IsOnline || _onlineStarting).TryGetValue(id, out var a) && a.Enabled;

    /// <summary>Runs <paramref name="act"/> when the command is available (its menu item enabled); otherwise lets the key press through.</summary>
    static bool Available(bool enabled, Action act)
    {
        if (!enabled) return false;
        act();
        return true;
    }

    /// <summary>Registers a gated control (menu item or toolbar button) with <see cref="ApplyGates"/>.</summary>
    void Gate(string id, Control c) => _gated.Add((id, c));

    MenuItem Item(MenuItem into, string label, Action act, string? cmd = null, bool needsModule = false, bool needsGame = false, string? gate = null)
    {
        var mi = new MenuItem { Header = MenuText.FromWinForms(label) };
        if (cmd != null)
        {
            mi.InputGesture = _router.Gesture(cmd);   // display only: the CommandRouter dispatches the key (no HotKey, so no double fire)
            ShowsShortcut(mi, cmd);
            mi.Click += (_, _) => _router.Execute(cmd);
        }
        else mi.Click += (_, _) => Guard(act);
        into.Items.Add(mi);
        if (needsModule) _needsModule.Add(mi);
        if (needsGame) _needsGame.Add(mi);
        gate ??= cmd;
        if (gate != null && CommandAvailability.Ids.Contains(gate)) _gated.Add((gate, mi));
        return mi;
    }

    static MenuItem Top(string label) => new() { Header = MenuText.FromWinForms(label) };

    void BuildMenu()
    {
        var file = Top("&File");
        Item(file, "&Open Module...", () => { }, "file.openModule");
        file.Items.Add(new Separator());
        Item(file, "&New Game", () => { }, "file.newGame");
        Item(file, "Load &Setup...", () => RunAsync(LoadSetupAsync), gate: "file.loadSetup");
        Item(file, "Open &Game...", () => { }, "file.openGame");
        Item(file, "Open Auto&save...", () => RunAsync(OpenAutosaveDialogAsync), gate: "file.openAutosave");
        Item(file, "Open &Turn File…", () => RunAsync(OpenTurnFileDialogAsync), gate: "file.openTurn");
        file.Items.Add(new Separator());
        Item(file, "&Save Game", () => { }, "file.saveGame");
        Item(file, "Save Game &As...", () => { }, "file.saveGameAs");
        _exportViewer = Item(file, "&Export Viewer Copy…", () => RunAsync(ExportViewerCopyAsync));   // guests only (ApplyGuestLimits)
        _exportViewer.IsVisible = false;
        file.Items.Add(new Separator());
        Item(file, "New &Rules Pack...", NewRulesPack, gate: "file.newRules");
        Item(file, "Open Rules &Pack...", OpenRulesPack, gate: "file.openRules");
        Item(file, "Save Rules Pac&k", () => SaveRulesPack(false), gate: "file.saveRules");
        Item(file, "Save Rules Pack A&s...", () => SaveRulesPack(true), gate: "file.saveRulesAs");
        file.Items.Add(new Separator());
        // WinForms: shown only while a launcher is there to go back to (the id is CommandAvailability.BackToLauncher, not gated).
        _backToLauncherItem = Item(file, "&Back to launcher", () => RunAsync(BackToLauncherAsync), gate: CommandAvailability.BackToLauncher);
        _backToLauncherItem.IsVisible = LauncherAvailable;
        Item(file, "E&xit", Close);

        // Edit (MainForm.History): Undo / Redo, captions follow the history ("&Undo Move …"); then Step Back.
        var edit = Top("&Edit");
        _editUndo = Item(edit, "&Undo", () => { }, "edit.undo");
        _editRedo = Item(edit, "&Redo", () => { }, "edit.redo");
        edit.Items.Add(new Separator());
        _editStepBack = Item(edit, "Step &Back to Start of Phase", () => { }, "phase.stepBack");
        _editStepBackTo = Item(edit, "Step Back &To...", () => { }, "phase.stepBackTo");
        edit.SubmenuOpened += (_, _) => RefreshHistoryUi();

        // View: MainForm "Show &Grid", the map context menu's "Zoom to Fit" / "Zoom 100%" and the map toolbar's "Zoom" presets.
        var view = Top("&View");
        // Avalonia's menu flips a CheckBox item's IsChecked itself on click (WinForms CheckOnClick); follow the flag.
        _showGrid.PropertyChanged += (_, e) => { if (e.Property == MenuItem.IsCheckedProperty) Maps.ShowGrid = _showGrid.IsChecked; };
        view.Items.Add(_viewTree);
        view.Items.Add(_viewTables);
        Item(view, "&Diagnostics", ShowDiagnostics, "view.diagnostics");
        view.Items.Add(_showGrid);
        // WinForms View > Log: checked while the panel is shown; Ctrl+Shift+L (Cmd on macOS) from the shared command table.
        _viewLog.InputGesture = _router.Gesture("view.log");
        ShowsShortcut(_viewLog, "view.log");
        _viewLog.Click += (_, _) => _router.Execute("view.log");
        Gate("view.log", _viewLog);
        view.Items.Add(_viewLog);
        view.Items.Add(_viewPhases);
        view.Items.Add(_viewOutliner);
        view.Items.Add(_viewPalette);
        BuildShowMenu(view);
        Item(view, "&Ledger", ShowLedger, "view.ledger");
        Item(view, "&Overview", ShowOverview, gate: "view.overview");
        view.Items.Add(new Separator());
        Item(view, "Zoom to Fit", () => Maps.ActiveView?.ZoomToFit(), needsModule: true);
        Item(view, "Zoom 100%", () => Maps.ActiveView?.ZoomCentered(1f), needsModule: true);
        var zoom = Item(view, "Zoom", () => { }, needsModule: true);
        foreach (var pct in new[] { 25, 50, 100, 200 })
        {
            var f = pct / 100f;
            Item(zoom, pct + "%", () => Maps.ActiveView?.ZoomCentered(f));
        }
        Item(zoom, "Fit", () => Maps.ActiveView?.ZoomToFit());

        // Tools (WinForms: Rules Workbench, Inventory, Notes, -, Dice, Turn, -, Settings...).
        var tools = Top("&Tools");
        Item(tools, "&Rules Workbench", () => { }, "tools.workbench");
        Item(tools, "&Inventory", ShowInventory, gate: "tools.inventory");
        Item(tools, "&Notes", ShowNotes, gate: "tools.notes");
        tools.Items.Add(new Separator());
        tools.Items.Add(_dice.DiceMenu);
        Gate("tools.dice", _dice.DiceMenu);
        tools.Items.Add(_dice.TurnMenu);
        Gate("tools.turn", _dice.TurnMenu);
        tools.Items.Add(new Separator());
        Item(tools, "&Settings...", () => { }, "tools.settings");

        // Help (WinForms MainForm.BuildMenu): the Interface Tour needs a game (help.tour); Check for updates…; About.
        var help = Top("&Help");
        Item(help, "Interface &Tour", ShowTour, gate: "help.tour");
        // Port stage 5a: only with the test update feed and a launcher to go back to (help.updates; see RefreshUpdatesItem).
        _updatesItem = Item(help, "Check for &updates…", () => RunAsync(CheckForUpdatesAsync), gate: "help.updates");
        RefreshUpdatesItem();
        Item(help, "&About", () => RunAsync(() => _dialogs.ShowInfoAsync(this, $"Quartermaster {AppVersion.Text}\nA VASSAL module reader and engine.", "About Quartermaster")));

        MainMenu.Items.Add(file);
        MainMenu.Items.Add(edit);
        MainMenu.Items.Add(BuildGameMenu());
        MainMenu.Items.Add(view);
        MainMenu.Items.Add(tools);
        MainMenu.Items.Add(help);
        RefreshHistoryUi();
    }

    /// <summary>
    /// The main toolbar in WinForms MainForm.BuildToolbar order. Buttons whose features are not in the Avalonia app yet (Diagnostics, Notes,
    /// Overview, Inventory, Palette) are left out until their stage.
    /// </summary>
    void BuildToolbar()
    {
        var bar = ToolbarHost;
        void Tool(string id, string text, Action act) => Gate(id, bar.Add(id, text, () => Guard(act)));
        Tool("tool.openModule", "Open Module", () => RunAsync(OpenModuleDialogAsync));
        Tool("tool.newGame", "New Game", () => RunAsync(NewGameAsync));
        Tool("tool.loadSetup", "Load Setup", () => RunAsync(LoadSetupAsync));
        Tool("tool.openGame", "Open Game", () => RunAsync(OpenGameDialogAsync));
        Tool("tool.saveGame", "Save Game", () => RunAsync(() => SaveGameAsync(false)));
        bar.AddSeparator();
        Tool("tool.diagnostics", "Diagnostics", ShowDiagnostics);
        Tool("tool.notes", "Notes", ShowNotes);
        Tool("tool.overview", "Overview", ShowOverview);
        Tool("tool.inventory", "Inventory", ShowInventory);
        Tool("tool.los", "LOS", () => _router.Execute("tool.los"));
        ShowsShortcut(bar.Find("tool.los")!, "tool.los");
        // Undo / Redo / Step Back are not gated: RefreshHistoryUi sets them (WinForms BuildHistoryToolbar).
        _tbUndo = bar.Add("edit.undo", "Undo", () => _router.Execute("edit.undo"));
        _tbRedo = bar.Add("edit.redo", "Redo", () => _router.Execute("edit.redo"));
        _tbStepBack = bar.Add("phase.stepBack", "◀ Step Back", () => _router.Execute("phase.stepBack"));
        // DiceTools' buttons (WinForms adds a separator first).
        bar.AddSeparator();
        void Dice(string id, Button b) { Gate(id, b); _dice.Track(b); if (id != "dice.menu") ShowsShortcut(b, id); }
        Dice("dice.1d6", bar.Add("dice.1d6", "1d6", () => Guard(() => _dice.Roll(DiceTurnActions.OneD6))));
        Dice("dice.2d6", bar.Add("dice.2d6", "2d6", () => Guard(() => _dice.Roll(DiceTurnActions.TwoD6))));
        Dice("dice.menu", bar.AddDropDown("dice.menu", "Dice ▾", _dice.BuildDiceItems));
        Dice("turn.next", bar.Add("turn.next", "Next turn", () => Guard(() => _dice.Core.StepTurn(1))));
        UpdateUi();
    }

    void UpdateUi()
    {
        foreach (var i in _needsModule) i.IsEnabled = _session != null;
        foreach (var i in _needsGame) i.IsEnabled = _session?.Game != null;
        ApplyGates();
        RefreshDice();
        UpdatePaletteUi();
        UpdatePhaseUi();
        UpdateOutlinerUi();
        RefreshHistoryUi();
        UpdatePlayerButton();
        UpdateTurnUi();
    }

    /// <summary>The counter palette shows only with a game in game master mode and View > Counter Palette on (WinForms MainForm.SetGameMaster).</summary>
    void UpdatePaletteUi()
    {
        _viewPalette.IsEnabled = GameMaster;
        ToolTip.SetTip(_viewPalette, GameMaster ? null : PaletteNeedsGameMaster);
        ToolTip.SetShowOnDisabled(_viewPalette, true);
        SetRows();   // the palette's row, its splitters and whether the left column shows at all
    }

    /// <summary>Enabled state and the reason tooltip of every gated menu item (WinForms ApplyGates); other tooltips are left alone.</summary>
    void ApplyGates()
    {
        var av = CommandAvailability.For(_session, IsOnline || _onlineStarting);
        foreach (var (id, mi) in _gated)
        {
            var (enabled, reason) = av[id];
            mi.IsEnabled = enabled;
            if (!CommandAvailability.OwnsTooltip(id)) continue;
            if (reason != null) ToolTip.SetTip(mi, reason);
            else if (CommandAvailability.IsOwnText(ToolTip.GetTip(mi) as string)) ToolTip.SetTip(mi, BaseTip(mi));
            ToolTip.SetShowOnDisabled(mi, true);
        }
    }

    /// <summary>WinForms DiceTools.Refresh (after the gates): dice and turn items off while the game may not change; the turn label.</summary>
    void RefreshDice()
    {
        _dice.Refresh(BaseTip);
        var game = _session?.Game;
        SbTurnBox.IsVisible = game != null;
        if (game != null) SbTurn.Text = DiceTurnActions.TurnText(game.State.Turn);
    }

    void UpdateTitle()
    {
        var t = "Quartermaster";
        if (_session != null)
        {
            t += $": {_session.Model.Name} {_session.Model.Version}".TrimEnd();
            if (_session.Game != null)
            {
                if (_savePath != null) t += " — " + Path.GetFileNameWithoutExtension(_savePath);
                else if (_recoveredAutosave) t += " — (recovered autosave)";
                if (_dirty && _session.CanSave) t += "*";   // a guest or a viewer copy has nothing to save
                if (_session.IsGuest) t += " — online guest";
            }
            if (_session.Rules is { } r) t += $" — rules: {r.Name}{(_session.RulesDirty ? "*" : "")}";
        }
        Title = t;
    }

    /// <summary>Caption and enabled state of Undo / Redo / Step Back (WinForms RefreshHistoryUi).</summary>
    void RefreshHistoryUi()
    {
        try
        {
            var s = _session;
            var guest = s?.IsGuest == true;
            var replaying = s?.IsReplaying == true;   // the sender's turn cannot be undone; nothing may change it mid-replay
            var h = s == null || guest || replaying ? null : _history;
            var undo = s != null && h != null && HistoryCommands.CanUndo(s, h);
            var redo = s != null && h != null && HistoryCommands.CanRedo(s, h);
            var start = s != null && h != null && HistoryCommands.CanStepBack(s, h);
            var any = s != null && h != null && HistoryCommands.CanStepBackTo(s, h);
            // Why an item is off (WinForms MainForm.History.RefreshHistoryUi).
            var why = guest ? ModuleSession.GuestUndoText : replaying ? ModuleSession.ReplayingText
                : h?.UndoBlockedBySentTurn == true ? HistoryController.AlreadySentText : h?.AtFloorFromOldSave == true ? FloorTip : null;
            Set(_editUndo, h?.UndoText ?? "Undo", undo, !undo ? why : null);
            Set(_editRedo, h?.RedoText ?? "Redo", redo, guest || replaying ? why : null);
            SetButton(_tbUndo, undo, Tip(h?.UndoText ?? "Undo", "edit.undo"), !undo ? why : null);
            SetButton(_tbRedo, redo, Tip(h?.RedoText ?? "Redo", "edit.redo"), guest || replaying ? why : null);
            SetItem(_editStepBack, start, !start ? why : null);
            SetItem(_editStepBackTo, any, !any ? why : null);
            SetButton(_tbStepBack, start, Tip("Step back to start of phase", "phase.stepBack"), !start ? why : null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine("refresh history ui: " + ex.Message);
        }

        static void Set(MenuItem? mi, string text, bool enabled, string? tip)
        {
            if (mi == null) return;
            ToolTip.SetTip(mi, tip);
            ToolTip.SetShowOnDisabled(mi, true);
            // "&" + the action label with its own ampersands escaped, so it cannot become a mnemonic (WinForms Mnemonic).
            mi.Header = MenuText.FromWinForms("&" + text.Replace("&", "&&", StringComparison.Ordinal));
            mi.IsEnabled = enabled;
        }

        static void SetItem(MenuItem? mi, bool enabled, string? tip)
        {
            if (mi == null) return;
            ToolTip.SetTip(mi, tip);
            ToolTip.SetShowOnDisabled(mi, true);
            mi.IsEnabled = enabled;
        }

        static void SetButton(Button? b, bool enabled, string tip, string? why)
        {
            if (b == null) return;
            b.IsEnabled = enabled;
            ToolTip.SetTip(b, why ?? tip);
        }
    }

    /// <summary>A toolbar tooltip with the command's shortcut: "Undo move (Ctrl+Z)" (WinForms MainForm.History Tip).</summary>
    string Tip(string text, string cmd) => _router.ShortcutText(cmd) is { Length: > 0 } k ? $"{text} ({k})" : text;

    /// <summary>Coalesces refreshes asked for by game changes (many commands can arrive in one burst).</summary>
    void RequestHistoryRefresh()
    {
        if (_historyRefreshQueued) return;
        _historyRefreshQueued = true;
        Dispatcher.UIThread.Post(() => { _historyRefreshQueued = false; RefreshHistoryUi(); });
    }

    // ---------- menu flows (ask first, as WinForms) ----------

    async Task OpenModuleDialogAsync()
    {
        var path = await _dialogs.OpenFileAsync(this, "Open Module", new[] { ModuleFilter, AllFiles });
        if (path == null || !await ConfirmDiscardAsync() || !await ConfirmRulesSavedAsync()) return;
        if (!OpenModule(path)) return;
        NoteModuleOpened(path);
        await ChooseAndStartAsync(preselectNew: false);
        MaybeAutoTour();   // WinForms OpenModule: any module open in a loop window may start the first-run tour
    }

    async Task NewGameAsync()
    {
        if (_session == null || !await ConfirmDiscardAsync()) return;
        await ChooseAndStartAsync(preselectNew: true);
    }

    async Task LoadSetupAsync()
    {
        if (_session == null || !await ConfirmDiscardAsync()) return;
        await ChooseAndStartAsync(preselectNew: false);
    }

    /// <summary>Shows the setup chooser, remembers the difficulty and starts the chosen game.</summary>
    async Task ChooseAndStartAsync(bool preselectNew)
    {
        if (_session is not { } s) return;
        var choice = await _dialogs.ChooseSetupAsync(this, s.Model, preselectNew, SettingsStore.Current.LastDifficulty, s.Rules);
        if (choice == null || !ReferenceEquals(s, _session)) return;
        if (SettingsStore.Current.LastDifficulty != choice.Difficulty) SettingsStore.Update(x => x with { LastDifficulty = choice.Difficulty });
        var players = choice.Players is { Count: >= 2 } p ? p : null;
        if (choice.Setup is { } setup) s.LoadSetup(setup, choice.Difficulty, players); else s.StartNewGame(choice.Difficulty, players);
    }

    Task OpenGameDialogAsync() => OpenGameCoreAsync(autosaves: false);

    Task OpenAutosaveDialogAsync() => OpenGameCoreAsync(autosaves: true);

    /// <summary>WinForms OpenGameCore: Open Game, or Open Autosave starting in this module's autosave folder (else the autosave root).</summary>
    async Task OpenGameCoreAsync(bool autosaves)
    {
        if (_session is not { } s || !await ConfirmDiscardAsync()) return;
        string? start = null;
        if (autosaves)
        {
            var root = Autosaver.AutosaveRoot(_layoutRoot);
            var mine = s.Archive.Sha256 is { Length: > 0 } sha ? Path.Combine(root, sha) : null;
            start = mine != null && Directory.Exists(mine) ? mine : Directory.Exists(root) ? root : null;
        }
        var path = await _dialogs.OpenFileAsync(this, autosaves ? "Open Autosave" : "Open Game", new[] { SaveFilter, AllFiles }, start);
        if (path == null || !ReferenceEquals(s, _session)) return;   // the module changed while the picker was open
        OpenGame(path);
        NoteRecentSave(path);
    }

    async Task SaveGameAsync(bool saveAs)
    {
        if (_session?.Game == null) return;
        FlushWorkbench();   // the save records the pack's hash: pending workbench text first
        if (!_session.CanSave)
        {
            if (_session.IsReplaying) SetStatus(ModuleSession.ReplayingText);
            return;
        }
        var path = _savePath;
        if (saveAs || path == null)
        {
            path = await _dialogs.SaveFileAsync(this, "Save Game", SaveFilter, "qsave");
            if (path == null) return;
            if (Autosaver.IsAutosavePath(path, _layoutRoot))
            {
                ShowError("Saves inside the autosave folder are deleted automatically. Choose another folder.");
                return;
            }
        }
        SaveGame(path);
        NoteRecentSave(path);
    }

    // ---------- rules packs ----------

    RulesPackFlow? RulesFlow() => _session == null ? null : new RulesPackFlow(_session, new RulesUi(this));

    bool _rulesFlowBusy;

    /// <summary>
    /// Runs one rules-pack flow (New / Open / Save) at a time: while a dialog of one is open, a second request is ignored.
    /// Errors become a warning box, as the other menu flows.
    /// </summary>
    async Task RulesFlowAsync(Func<RulesPackFlow, Task> run)
    {
        FlushWorkbench();   // what is being typed in the workbench belongs to the pack the flow saves or replaces
        if (_rulesFlowBusy || RulesFlow() is not { } flow) return;
        _rulesFlowBusy = true;
        try { await run(flow); }
        catch (Exception ex) when (IsUserError(ex)) { ShowError(ex.Message); }
        finally { _rulesFlowBusy = false; }
    }

    void NewRulesPack() => RunAsync(() => RulesFlowAsync(f => f.NewAsync()));
    void OpenRulesPack() => RunAsync(() => RulesFlowAsync(f => f.OpenAsync()));

    void SaveRulesPack(bool saveAs)
    {
        if (_session?.Rules == null) return;
        RunAsync(() => RulesFlowAsync(f => f.SaveAsync(saveAs)));
    }

    /// <summary>Offers to save an edited rules pack; false when the user cancels (WinForms ConfirmRulesSaved).</summary>
    async Task<bool> ConfirmRulesSavedAsync()
    {
        FlushWorkbench();
        if (_session is not { RulesDirty: true } || RulesFlow() is not { } flow) return true;
        if (_rulesFlowBusy) return false;   // another rules dialog is open: not now
        _rulesFlowBusy = true;
        try { return await flow.ConfirmSavedAsync(); }
        finally { _rulesFlowBusy = false; }
    }

    /// <summary><see cref="IRulesPackUiAsync"/> over <see cref="IDialogs"/>.</summary>
    sealed class RulesUi : IRulesPackUiAsync
    {
        readonly MainWindow _w;
        public RulesUi(MainWindow w) => _w = w;

        public Task<bool?> AskSaveChangesAsync(string packName) =>
            _w._dialogs.AskYesNoCancelAsync(_w, $"Save changes to the rules pack '{packName}'?", Caption);
        public Task<string?> PickOpenAsync() => _w._dialogs.OpenFileAsync(_w, "Open Rules Pack", new[] { RulesFilter, AllFiles });
        public Task<string?> PickSaveAsync(string suggestedName) =>
            _w._dialogs.SaveFileAsync(_w, "Save Rules Pack", RulesFilter, "qrules", suggestedName);
        public Task<string?> AskNameAsync(string title, string prompt, string def) => _w._dialogs.AskTextAsync(_w, title, prompt, def);
        public Task WarnAsync(string text) => _w._dialogs.ShowWarningAsync(_w, text, Caption);
    }

    /// <summary>The question to ask before the game goes away, or null when nothing would be lost (WinForms ConfirmDiscard).</summary>
    string? DiscardQuestion()
    {
        FlushNotes();   // pending note text becomes a command first, so the dirty check below counts it
        FlushWorkbench();   // and pending workbench text reaches the pack before RulesDirty is read
        if (_session?.IsGuest == true) return null;   // a guest's game is the host's
        if (_session?.IsReplaying == true) return AbandonReplayText;   // a half-replayed turn is never saved
        if (_session is { Game: not null, CanSave: false }) return null;   // a viewer copy: never saved
        return _dirty && _session?.Game != null ? UnsavedText : null;
    }

    async Task<bool> ConfirmDiscardAsync()
    {
        if (!await ConfirmSendDoneAsync()) return false;   // a turn still on its way to the relay gets its chance first
        return DiscardQuestion() is not { } q || await _dialogs.AskYesNoAsync(this, q, Caption, defaultNo: true);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.Cancel && !_closeConfirmed && (_sendAttempt != null || DiscardQuestion() is not null || _session is { RulesDirty: true }))
        {
            // Dialogs are asynchronous: keep the window, ask, and close again when everything is answered.
            e.Cancel = true;
            if (!_closeAsking) _closeQuestion = AskThenCloseAsync();
        }
        base.OnClosing(e);
        // Refused without a question still to answer (and not already confirmed): a real cancel.
        if (e.Cancel && !_closeAsking && !_closeConfirmed) CancelBackToLauncher();
    }

    /// <summary>Asks the close questions; never throws. No (or a failure) keeps the window and forgets a Back to launcher request.</summary>
    async Task AskThenCloseAsync()
    {
        _closeAsking = true;
        bool yes;
        // WinForms: ConfirmDiscard (a turn still being sent first), then ConfirmRulesSaved.
        try { yes = await ConfirmDiscardAsync() && await ConfirmRulesSavedAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { System.Diagnostics.Trace.WriteLine("close question: " + ex); yes = false; }
        finally { _closeAsking = false; }
        if (!yes) { CancelBackToLauncher(); return; }
        _closeConfirmed = true;
        Dispatcher.UIThread.Post(Close);
    }

    /// <summary>
    /// Shortcuts that bubble up to the window (not handled by the focused control) run here, in the window's class handler: an instance
    /// handler (<see cref="CommandRouter.Attach"/>) would run after the window's own keyboard navigation, which takes the arrow keys, so
    /// Ctrl+Right (Next turn) would never arrive.
    /// </summary>
    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        if (!e.Handled && _router.TryDispatch(e)) e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _tour?.Close();   // an open tour counts as skipped (WinForms: the owned balloon closes with the window)
        if (_backToLauncher) ReturnToLauncher = true;   // the close really completed
        _dice.Stop();
        StopSettings();
        CloseSession();
        DisposeTurns();
        base.OnClosed(e);
    }

    // ---------- session wiring ----------

    /// <summary>Phase and history controllers and the action port, exactly as WinForms MainForm.CreatePhases (without the panels).</summary>
    void CreatePhases(ModuleSession s)
    {
        var c = new PhaseController(s, (cmd, st) => CommandLog.Prepare(cmd, st, s));
        c.IsOwnerThread = () => Dispatcher.UIThread.CheckAccess();   // game changes run on the UI thread
        _phases = c;
        _history = new HistoryController(s, c, (cmd, st) => CommandLog.Prepare(cmd, st, s));
        _history.IsTurnGame = () => _turnIdentity is { LocalPlayerId.Length: > 0 };   // a sent turn cannot be undone
        _history.Rewound += RequestHistoryRefresh;
        _history.Rewound += OnHistoryRewoundAnyThread;
        _localActions = new LocalActions(s, c, _history);
        _actions = new ActionPortSwitch(_localActions);
        HistoryCommands.Register(_router, s, _history, () => _actions, SetStatus);
        CreatePhaseUi(s, c);
        HistoryCommands.RegisterStepBack(_router, s, _history, () => _dispatch, RunAsync);
        CreateAlerts(s);
        CreateOutliner(s);
    }

    /// <summary>WinForms OnHistoryRewound: any rewind (undo, redo, step back, a remote rewind) closes every formula window, batch grid and
    /// cheat sheet of the session.</summary>
    void OnHistoryRewoundAnyThread()
    {
        var s = _session;
        if (s == null) return;
        OnUi(() => { if (ReferenceEquals(_session, s)) FormulaWindows.CloseAllFor(s); });
    }

    void CloseSession()
    {
        _placeWait = null;
        EndOnline(notifyGuests: true);   // WinForms CloseSession: the guests are told first
        EndReplayUi();
        StopMailbox();
        _turnIdentity = null;
        _tour?.Close();   // WinForms CloseSession: the balloon never outlives its targets (ends as skipped)
        DestroyWorkbench();   // first: its pending edits still reach the session
        DestroyExport();
        DestroyLedger();
        DestroyTools();
        DestroyCharts();
        DestroyDocuments();
        SaveOpenMaps();
        Maps.Bind(null, null);
        PaletteHost.Bind(null);
        DestroyOutliner();
        DestroyAlerts();
        DestroyPhaseUi();
        DestroyLog();
        ClearTrees();
        UnhookGame();
        if (_history != null) { _history.Rewound -= RequestHistoryRefresh; _history.Rewound -= OnHistoryRewoundAnyThread; }
        _history = null;
        _phases = null;
        _actions = null;
        _localActions = null;
        if (_session == null) return;
        FormulaWindows.CloseAllFor(_session);
        _session.GameReplaced -= OnGameReplacedAnyThread;
        _session.ViewChanged -= OnViewChangedAnyThread;
        _session.RulesChanged -= OnRulesChangedAnyThread;
        _session.Dispose();
        _session = null;
        _savePath = null;
        _dirty = false;
        SbModule.Text = "No module";
        SbLocation.Text = "-";
        SbZoom.Text = "-";
        SetTilingProgress(null);
    }

    // ---------- log panel (see LogPanel) ----------

    /// <summary>The log panel of the open module; null without one.</summary>
    public LogPanel? Log => _log;

    /// <summary>True while the log dock is shown at the bottom (View > Log checked and the panel not floating).</summary>
    public bool LogShown => _log != null && _logState.Wanted && !_logState.Floating;

    void CreateLog(ModuleSession s)
    {
        _log = new LogPanel(s, CentreOnPiece, _dialogs, () => this);
        _log.ApplySettings(SettingsStore.Current);
        PlaceLog(s, _log);
        ApplyLog();
    }

    void DestroyLog()
    {
        ReleaseLog();
        _log?.Detach();
        _log = null;
        LogHost.Child = null;
        ApplyLog();
    }

    /// <summary>View > Log: show or collapse the bottom panel; while it floats, dock it back instead.</summary>
    void ToggleLog()
    {
        if (_log == null) return;
        _logState.Toggle();
        ApplyLog();
    }

    void ApplyLog()
    {
        var shown = LogShown;
        LogHost.IsVisible = LogSplitter.IsVisible = shown;
        BodyAndLog.RowDefinitions[1].Height = new GridLength(shown ? 4 : 0);
        var row = BodyAndLog.RowDefinitions[2];
        if (!shown && row.Height.Value >= 1) _logHeight = row.Height.Value;   // keep what the user dragged it to
        row.Height = new GridLength(shown ? _logHeight : 0);
        _viewLog.IsChecked = _log != null && (_logState.Floating || _logState.Wanted);
    }

    /// <summary>Scrolls the map holding the piece to it and selects it (WinForms MainForm.CentreOnPiece); only pieces this player may see.</summary>
    public void CentreOnPiece(string pieceId)
    {
        if (_session?.View is not { } seen || !seen.Pieces.TryGetValue(pieceId, out var piece)) return;
        // WinForms MainForm.CentreOnPiece opens the piece's map when it is closed.
        var map = _session.Model.Maps.FirstOrDefault(m => m.Id == piece.MapId) ?? _session.Model.Maps.FirstOrDefault(m => m.Name == piece.MapId);
        if (map == null || Maps.Open(map.Id) is not { } view) return;
        view.CentreOn(piece.Pos);
        view.SelectOnly(pieceId);
    }

    /// <summary>Remembers the open map tabs and the selected one for the module (layout memory, next to its floating windows).</summary>
    void SaveOpenMaps()
    {
        if (_session is { } s) _layout.SaveOpenMaps(s.Archive.Sha256, Maps.OpenMapIds, Maps.ActiveView?.Map.Id);
    }

    void HookGame()
    {
        UnhookGame();
        _hookedGame = _session?.Game;
        if (_hookedGame == null) return;
        _hookedGame.Changed += OnGameChanged;
        _hookedGame.Rewound += OnGameRewound;
    }

    void UnhookGame()
    {
        if (_hookedGame == null) return;
        _hookedGame.Changed -= OnGameChanged;
        _hookedGame.Rewound -= OnGameRewound;
        _hookedGame = null;
    }

    void OnGameChanged(GameCommand _) => OnUi(MarkDirty);
    void OnGameRewound() => OnUi(MarkDirty);

    void MarkDirty()
    {
        _dirty = true;
        UpdateTitle();
        RefreshDice();
        RequestHistoryRefresh();
    }

    /// <summary>WinForms OnGameReplaced: a new game (setup, new, opened) starts clean, without a file.</summary>
    void OnGameReplacedAnyThread() => OnUi(() =>
    {
        _tour?.Close();   // WinForms OnGameReplaced: a new game, an opened save or a rewind to it ends the tour (on the UI thread)
        _placeWait = null;   // a Place waiting for the host belongs to the game before
        HookGame();
        _dirty = false;
        _savePath = null;
        _recoveredAutosave = false;
        UpdateUi();
        UpdateTitle();
        UpdateOnlineUi();   // WinForms OnGameReplaced: a guest's first snapshot, a viewer copy's banner
        // WinForms OnTurnGameReplaced: a play-by-email game gets its player's view, any other local game hot-seat; a replay starting
        // changes nothing (its view stays public-only until it ends).
        OnTurnGameReplaced();
    });

    /// <summary>The player's view changed: maps another side owns lose their tab; the player switcher follows.</summary>
    void OnViewChangedAnyThread() => Dispatcher.UIThread.Post(() => Guard(() =>
    {
        Maps.Rebuild();
        ModuleTreeHost.RefreshVisibility();
        UpdatePlayerButton();
        if (IsOnline) UpdateOnlineUi();
        OfferEndToGuest();
    }));

    void OnRulesChangedAnyThread() => OnUi(() => { UpdateUi(); UpdateTitle(); });

    static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a);
    }

    // ---------- status bar ----------

    public void SetStatus(string text) => SbMessage.Text = text;

    void SetTilingProgress(double? fraction)
    {
        SbTiling.IsVisible = fraction != null;
        if (fraction != null) SbTiling.Value = Math.Clamp(fraction.Value * 100, 0, 100);
    }

    // ---------- errors ----------

    static bool IsUserError(Exception ex) =>
        ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException or InvalidOperationException;

    /// <summary>WinForms MainForm.Guard: expected failures (bad files, wrong module, ...) become a warning box.</summary>
    void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex) when (IsUserError(ex)) { ShowError(ex.Message); }
    }

    async void RunAsync(Func<Task> f)
    {
        try { await f(); }
        catch (Exception ex) when (IsUserError(ex)) { ShowError(ex.Message); }
    }

    async void ShowError(string message)
    {
        try { await _dialogs.ShowWarningAsync(this, message, Caption); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { System.Diagnostics.Trace.WriteLine("error box: " + ex); }
    }
}
