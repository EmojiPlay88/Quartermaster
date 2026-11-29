# Aggregate Masking by What Is Counted (B11) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A piece aggregate is hidden from a viewer only when it may count a counter that viewer cannot see, or reads a value it cannot see (also inside the filter); own-alliance sums show in the formula dialog (hot-seat, host, online guest) and in the log. Applies to every pack (controller, 2026-11-29): `Hidden = Today && Data`, so no result that is visible today becomes hidden, and nothing leaks; calls visible today cost nothing and serialize as before. A Workbench warning flags a filter that reads a Private value before its `side()` test.

**Architecture:** Core gains one verdict function `AggregateVisibility.Hidden` (seen counters judged on their data with a tracking filter context; unseen counters judged by per-side phantoms that only answer `side()`), used by `AggregateFilters.HiddenInView` (views) and, in Render, `FormulaMasking.HiddenVariables`. `PlayerView.For` tells a view which held sides have counters on maps it cannot see (`GameState.ViewHeldOnHiddenMaps`), so host and guest compute the same verdict. A run records `SeenBy` (sides whose alliance view sees every aggregate) on its working commands; PlayerView shows a working hidden only by aggregates to those sides.

**Tech Stack:** C# .NET 10, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-29-b11-aggregate-masking-design.md`

## Before Task 1: baseline

The branch starts at master `b8e2e91` (B10 merged); no merge is needed. Run the Rules, Core and Render test projects once as a baseline and record the counts in the ledger (`.superpowers/sdd/2026-11-29-b11-aggregate-masking/`).

## Global Constraints

Read `.superpowers/sdd/2026-11-29-b11-aggregate-masking/global-constraints.md` (git-ignored) before each task. It holds the invariants, the invented fixture with **every expected verdict and value** (W1-W9, H1-H8, A1-A2, S1, N1-N7), the perf budgets and **every exact wiki string**; use them verbatim. In short:
- Public repo: invented Riverland data only. No content from any published game.
- Every pack: `Hidden = Today && Data` (`Today` = `FormulaVariables.AggregateCallHidden(..., PiecesMayHide)`, unchanged). A call visible today: no pass (`Passes == 0`), no `SeenBy`; no Rules model change, `CurrentFormat` 4.
- One verdict function (`AggregateVisibility.Hidden`); host (full state) and guest (its view) agree; never more hidden than today, never decided from an unseen counter.
- `-c Release`, one test project at a time, headless only, never stash/push, repo-local identity, commits end with `Co-Authored-By: Claude <Model> 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **No leak through the verdict**: no code path of `AggregateVisibility` evaluates the filter on, or reads a value of, a counter the viewer does not see (`PieceAccess.CanSee` false or masked for the viewer; a placeholder on a view); H3's three positions give the same verdict; a filter reading an enemy Private value is hidden even when it does not match (W4, H6); `and`/`or` short-circuit relied on, not re-implemented.
2. **Host == guest**: `Verdict_full_state_equals_view` over every fixture row; Render online test: the host's `Prepare` hidden set equals the guest dialog's `Hidden`, and the guest's local value equals the host's Apply.
3. **Never more hidden**: for every fixture row (all variants, viewers north and south) `Hidden` implies `Today`; calls visible today run no pass; serialized commands of a run whose aggregates are visible today contain no `seenBy`; `git diff b8e2e91 -- src/Quartermaster.Rules/Model src/Quartermaster.Rules/Io` empty.
4. **Monotone / log soundness**: `SeenBy` sides only; PlayerView shows a working only when `held ∩ SeenBy ≠ ∅` and the formula is hidden by nothing but aggregates; entries without `SeenBy` keep `calculated (inputs hidden)`.
5. **Cost**: perf budgets of the constraints file; caches reused (`AggregateFilters` compiled filters, side map, hex/map indexes; phantoms per (filter, side)).

---

### Task 1: Core — the verdict function, views, aggregates on a view — model: opus

**Files:**
- Create: `src/Quartermaster.Core/AggregateVisibility.cs`:
  ```csharp
  /// <summary>B11: whether a piece aggregate may show a viewer data it cannot see (spec "The rule"). The one verdict for aggregates:
  /// AggregateFilters.HiddenInView, FormulaMasking and the runner's SeenBy call it. Works on the full state and on the viewer's own view
  /// alike (same answer). Null or every-side held set: false. Hidden = Today && Data, Today = FormulaVariables.AggregateCallHidden(pack,
  /// fn, property, filter, PieceAccess.PiecesMayHide(pack, model, held)); Today false returns false without a pass.</summary>
  public static class AggregateVisibility
  {
      [ThreadStatic] internal static int Passes;   // data passes run (tests read it)
      public static bool Hidden(GameState state, RulesPack pack, ModuleModel? model, IReadOnlySet<string>? held,
          string fn, string? property, string? filter, PieceInstance? self, Cache? cache = null);
      /// <summary>The sides (pack order) whose alliance view (SideFacts.Held(pack, [s])) sees every aggregate call of the formula
      /// (FormulaVariables.AggregateReads) on this full state with this run piece; only sides for which some call is hidden Today; null when
      /// none, when the formula has no aggregate reads, or when every player of the state sees everything.</summary>
      public static IReadOnlyList<string>? SeenBy(GameState full, RulesPack pack, ModuleModel? model, FormulaDef f, PieceInstance? self,
          Cache? cache = null);
      /// <summary>Per state and evaluation: compiled filters, side map, phantom results per (filter, side name), verdicts per
      /// (held key, fn, property, filter, scope key). Not thread-safe; never kept across states.</summary>
      public sealed class Cache { public Cache(GameState state, RulesPack pack, ModuleModel? model); }
  }
  ```
  Internals: `SeenBy(state, pack, model, held)` predicate (full: `PieceAccess.CanSee` and not masked for held — the `PlayerView.Filter` test; view: present and not `PlayerView.IsPlaceholder`); a tracking `IEvalContext` wrapping `PieceFilter.FilterContext` that flags a hidden read (`GetVariable`/`Has` of a Units property where `HiddenValues.PieceValueHidden(pack, def, side, held.Contains)` is true); `PhantomContext : IEvalContext` (`Side()` = the side's name or ""; globals, `Turn`, `Stage`, `Segment`, `PhaseSide` as `PieceFilter`'s game context; every other member throws an internal unknown-read `EvalError`); held phantoms from `HeldOnHiddenMaps(state, pack, model, held)` (view: `state.ViewHeldOnHiddenMaps`; full: held sides with a piece where `PieceAccess.MapHidden` is true). Scope pieces exactly as `PieceAggregates.Evaluate` (reuse `AggregateFilters.InHex`/`OnMap`/`FormationDisplay`).
- Modify: `src/Quartermaster.Rules/Validation/FormulaVariables.cs`: add
  ```csharp
  /// <summary>B11: the reasons an aggregate call stays hidden whatever the data (spec "B. Kept static"). Pack only.</summary>
  public static bool AggregateCallStaticHidden(RulesPack pack, string function, string? property, string? filter)
  ```
  (`AggregateCallHidden` unchanged.)
- Modify: `src/Quartermaster.Core/PieceAggregates.cs`: `AggregateFilters.HiddenInView(string fn, string? property, string? filter, PieceInstance? self)` → `AggregateVisibility.Hidden(s, pack, model, s.ViewSides set, ...)` with one `Cache` per `AggregateFilters` (drop `_piecesMayHide`); `Evaluate` passes `self`; on a view, skip `PlayerView.IsPlaceholder` pieces and compile aggregate filters with held defaults (below).
- Modify: `src/Quartermaster.Core/PieceFilter.cs`: `CompileStrict(..., bool heldDefaults = false)`; `FilterContext` gets `heldDefaults` — when true, `HiddenInView(def)` is false for a non-placeholder piece whose side is in `s.ViewSides` (its unset Private value reads the Default, as on the host). Default false everywhere else (no behaviour change outside the data rule).
- Modify: `src/Quartermaster.Core/GameState.cs`: `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? ViewHeldOnHiddenMaps { get; set; }` (doc: B11, only on a view, held side ids with a counter on a map the view cannot see, ordinal, null when none).
- Modify: `src/Quartermaster.Core/PlayerView.cs`: `For` sets `ViewHeldOnHiddenMaps` from the removal loop (`MapHidden` and the piece's side held); null when none (a pack without owned maps never sets it).
- Test: `tests/Quartermaster.Core.Tests/AggregateMaskingFixture.cs`, `tests/Quartermaster.Core.Tests/AggregateVisibilityTests.cs`; `tests/Quartermaster.Rules.Tests/AggregateTests.cs` (append).
- [ ] **Step 1: Failing tests** (fixture and expected rows in the constraints file):
  - Rules: `Static_hidden_reasons` (holder() / nested aggregate / keyed() / hidden-override lookup / parse failure / computed-from-hidden property and filter variable → true; `side() == "Northern League" and Reserve > 4` → false).
  - Core `AggregateVisibilityTests`:
    - `Whole_game_rows_W1_to_W7` and `Hex_rows_H1_to_H3`, `Attached_rows_A1_A2`, `Owned_only_rows_H4_to_H8_W9`, `South_viewer_S1` (verdict per row; for visible rows also `PieceAggregates` value on north's view equals the row's value and equals the full-state value);
    - `Captive_W8_hidden_and_view_lists_north` (`PlayerView.For(...).ViewHeldOnHiddenMaps` = [`north`]; full fixture without captive: null);
    - `Hidden_does_not_depend_on_unseen_counter_presence` (H3 at the three positions; and W3 with `SC 2` deleted: still hidden);
    - `Filter_reading_enemy_private_hidden_even_without_match` (W4, H6; `Reserve > 100`: still hidden);
    - `Verdict_full_state_equals_view` (every row, both variants, viewer north and south);
    - `Never_more_hidden_than_today` (every row, every variant, viewers north and south: `Hidden` implies today's `AggregateCallHidden(pack, fn, p, f, PiecesMayHide(...))`);
    - `No_hide_rows_N1_to_N7` (verdicts and values of the constraints file: own-side count and own Private sum now visible, N4/N5/N7 hidden; `PlayerView.For` sets no `ViewHeldOnHiddenMaps`);
    - `Visible_today_runs_no_pass` (N2: `Passes == 0`);
    - `View_aggregate_skips_placeholders_and_reads_held_defaults` (W2 on north's view = 9: `NL 2`'s unset Reserve reads Default 1; `countof("side() != \"Northern League\"")` on the view is hidden, not a count of placeholders);
    - `Warning_with_own_sum_matches_on_view` (`Decisions.Warnings`/alert with `sum(Trucks, "P") > 10` on north's view: matches; with W3: does not match, as today);
    - `Perf_aggregate_visibility_1200Pieces`, `Perf_visible_today_no_pass_1200Pieces` (budgets in the constraints file).
- [ ] **Step 2: Run** `dotnet test tests/Quartermaster.Rules.Tests -c Release --filter "FullyQualifiedName~AggregateTests"`, Core `--filter "FullyQualifiedName~AggregateVisibility"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2; Core `--filter "FullyQualifiedName~PieceAggregates|FullyQualifiedName~AttachedAggregates|FullyQualifiedName~PlayerView|FullyQualifiedName~B7|FullyQualifiedName~Alert|FullyQualifiedName~Draw|FullyQualifiedName~PieceBinding"`; then the full Rules.Tests and Core.Tests, one at a time (flaky list: re-run once, report both) → PASS. Build Render, Desktop, App (`-c Release`). Paste the `PiecesMayHide` grep (constraints file) in the report.
- [ ] **Step 5: Commit** `feat: aggregates hidden only when they may count what a viewer cannot see`

- **Addendum 2 (controller, 2026-11-29, absorbed by Task 1):** `PhantomContext` evaluates `lookup()`/`lookuprange()` of a table no property overrides (spec "Addendum 2"); tests `Alliance_lookup_filter_visible_to_that_alliance` (own alliance visible, values 11 / 4 / hex 7; enemy alliance counted hidden), `Alliance_lookup_of_an_overridden_table_stays_hidden` (Private and Public override), `Alliance_lookup_with_a_hidden_argument_stays_hidden`; fixture table `SideAlliance`.

### Task 2: Log `SeenBy` and the formula masking — model: opus

**Files:**
- Modify: `src/Quartermaster.Core/FormulaRunner.cs`: `FormulaTrace` gains `public IReadOnlyList<string>? AggregateSeenBy { get; init; }`, set at the end of a run on a full state (`!s.IsPlayerView`) from `AggregateVisibility.SeenBy(s, pack, model, formula, piece)` (one `Cache` per run; a `BeginPass` shares one per state version if cheap, else per run). `Commands(...)` copies it as `SeenBy` onto the own `LedgerDelta`s and the working `AddLogLine` (not onto Piece/Placed target lines, draw, effect or reveal lines).
- Modify: `src/Quartermaster.Core/Commands.cs`: `LedgerDelta` and `AddLogLine` gain `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? SeenBy { get; init; }`.
- Modify: `src/Quartermaster.Core/Ledger.cs` (`LedgerEntry.SeenBy`), `src/Quartermaster.Core/GameLog.cs` (`LogEntry.SeenBy`, and `LogBuilder.Ledger` copies it), `src/Quartermaster.Core/GameState.cs` (`DoLedgerDelta`, `AddLogLine` apply copy it), `src/Quartermaster.Core/FormerSides.cs` (maps `SeenBy` ids of both commands).
- Modify: `src/Quartermaster.Render/PhaseController.cs`: the calc lines at the `AddLogLine(LogKind.Calc, ...)` sites that log a trace's working (`$"{unit}: {trace.Working}"` and the `Line(text, pieceId, formulaId)` helper when given a trace) carry `SeenBy = trace.AggregateSeenBy`.
- Modify: `src/Quartermaster.Core/PlayerView.cs`: split the formula set: `_aggregateOnlyFormulas` (hidden for this viewer only because `FormulaVariables.AggregateReadsHidden(pack, f, piecesMayHide)` with `piecesMayHide` true, every other term false). `HidesInput(LedgerEntry)` and the calc-line check take the entry: such a formula hides its working unless `entry.SeenBy` contains a side in `_held`. Doc comments say so.
- Modify: `src/Quartermaster.Render/FormulaMasking.cs`: `HiddenVariables(..., AggregateVisibility.Cache? cache = null)`: `AggregateCallInput` when any `FormulaVariables.AggregateReads(f)` call is `AggregateVisibility.Hidden(state, pack, model, sides, ..., self = state piece pieceId)` (no piece for a hex/attached call: hidden). Update the class and member doc comments. `BatchModel` (refresh of all rows) and `MenuBatchModel` create one cache per refresh; `IntentExecutor.Prepare` and `FormulaBatchRunner` one per intent.
- Test: `tests/Quartermaster.Core.Tests/AggregateSeenByTests.cs`, `tests/Quartermaster.Render.Tests/AggregateMaskingHotSeatTests.cs`, `tests/Quartermaster.Render.Tests/AggregateMaskingOnlineTests.cs`.
- [ ] **Step 1: Failing tests:**
  - Core: `SeenBy_lists_pact_sides_for_own_sum` (`Pact trucks` on `NL 1`: [`north`, `north-boats`]); `SeenBy_null_for_enemy_sum` (`Enemy trucks`); `SeenBy_null_when_visible_today_and_json_has_no_member` (no-hide variant, a `sum(Trucks, "")` formula: the run's serialized commands have no `seenBy`); `SeenBy_no_hide_own_count` (no-hide variant, N1 formula: [`north`, `north-boats`]; north's view shows the working); `SeenBy_null_in_solo_game`; `PlayerView_shows_working_to_seen_by_side_only` (north view: the line's working is the run's text with `11`; south view: `Pact trucks: calculated (inputs hidden)`; ledger history `Working` likewise); `PlayerView_old_entry_without_seen_by_stays_hidden`; `PlayerView_other_hidden_reason_wins` (a formula also reading an enemy run piece's Private Unit binding: hidden for north despite `SeenBy`); `FormerSides_maps_seen_by`; `Replay_keeps_seen_by` (undo/redo and save round trip keep it); `Perf_seen_by_50_runs_1200Pieces`.
  - Render `AggregateMaskingHotSeatTests` (hot-seat, two players `north` / `south`): `Own_pact_sum_dialog_shows_result` (`Pact trucks` on `NL 1` for north: `Hidden` empty, result box `11`, working shown); `Enemy_sum_dialog_hidden` (`Enemy trucks`: result box `hidden`, working `calculated (inputs hidden)`); `Filter_reading_enemy_private_hidden` (`Reserve check`); `Masked_counter_possible_hidden` (an `hexsum(Trucks)` formula on `NL 2` next to `SC 2`: hidden); `Verdict_follows_state_while_open` (`Pact trucks` dialog open for north: visible; move `NL 2` onto `South Chart` (a captive): hidden after the next `Configure`; move it back: visible again); `Applied_own_sum_log_visible_to_north_hidden_to_south`; `No_hide_pack_own_count_shown` (no-hide variant, `countof("side() == \"Northern League\"")` formula: result `3` shown to north; `countof("Reserve > 4")`: hidden, as today); `Visible_today_dialog_unchanged` (no-hide variant, a `sum(Trucks, "")` formula: shown, as today).
  - Render `AggregateMaskingOnlineTests` (host + guest holding `north`, as the B8/B10 online tests): `Guest_dialog_shows_own_pact_sum` (guest `Hidden` empty, local result `11`); `Host_prepare_hidden_equals_guest_hidden` (for `Pact trucks`, `Enemy trucks`, `Reserve check`, `Hex pact`, and the captive variant's `Pact trucks`); `Guest_preview_values_equal_host_apply`; `Guest_log_shows_working_after_apply` (guest snapshot line not `calculated (inputs hidden)`); `Guest_enemy_sum_host_calculates` (`hidden — the host calculates`); `Captive_variant_guest_and_host_both_hidden`.
- [ ] **Step 2: Run** Core `--filter "FullyQualifiedName~AggregateSeenBy"`, Render `--filter "FullyQualifiedName~AggregateMasking"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** Step 2; Core `--filter "FullyQualifiedName~PlayerView|FullyQualifiedName~B7Log|FullyQualifiedName~FormerSides|FullyQualifiedName~Undo"`; Render `--filter "FullyQualifiedName~FormulaMasking|FullyQualifiedName~B7|FullyQualifiedName~Batch|FullyQualifiedName~IntentExecutor|FullyQualifiedName~Online"`; then full Core.Tests and Render.Tests, one at a time → PASS. Build Desktop, App (`-c Release`).
- [ ] **Step 5: Commit** `feat: log working of aggregates follows what each side saw`

### Task 3: Validator warning, wiki, RESUME, full runs — model: sonnet

**Files:**
- Modify: `src/Quartermaster.Rules/Expr/ExprFacts.cs` (where `AggregateReads` lives): add
  ```csharp
  /// <summary>B11: the first non-Public Units property (PropertyFacts.IsPublic false; computed counts) the filter reads, in evaluation
  /// order (left to right through and/or/not, comparisons and calls), before its first side() call; null when it has no side() call or
  /// reads none before it.</summary>
  public static string? PrivateReadBeforeSide(RulesPack pack, Expr filter)
  ```
- Modify: `src/Quartermaster.Rules/Validation/RulesValidator.cs`: `AggregateHints(Call c, RulesPack pack)` yields the warning tail of the constraints file when `SideFacts.Groups(pack) >= 2`, the filter parses and `PrivateReadBeforeSide` is non-null; reported as `RulesIssueSeverity.Warning` with the same prefix and record wherever `AggregateProblems` is reported (formulas, warnings, alerts, phase conditions, computed properties, filters), once per call.
- Test: `tests/Quartermaster.Rules.Tests/AggregateTests.cs` (append): `Private_read_before_side_warns`, `Side_first_no_warning`, `No_side_call_no_warning`, `One_side_pack_no_warning`, `Or_left_private_read_warns` (the five cases of the constraints file), `Warning_not_an_error` (severity Warning; the pack still validates).
- Modify: `docs/wiki/Formula-Reference.md` (`**Piece sums and hidden information.**` section and the appended sentence), `docs/wiki/Window-Formula-Dialog.md`, `docs/wiki/Playing-With-Others.md`, `docs/wiki/Making-a-Rules-Pack.md` — every string verbatim from the constraints file.
- Modify: `docs/superpowers/RESUME.md`: a new CURRENT STATE section for B11 (B10 moved under Previous): what changed, `AggregateVisibility.Hidden` as the one verdict, `ViewHeldOnHiddenMaps`, `SeenBy`, what hot-seat / host / guest see, downstream note in neutral wording ("downstream pack": no pack bytes change; in a pack with owned maps or hide traits, sums over a side's own counters now show to that side when the filter tests `side()` first).
- Test: Docs `WikiLintTests`.
- [ ] **Step 1: Warning**: failing tests, run Rules `--filter "FullyQualifiedName~AggregateTests"` → FAIL; implement → PASS.
- [ ] **Step 1b: Implement** the wiki (including the new errors-table row) and RESUME texts (RESUME names the new warning; downstream note: a downstream pack may now get this warning; it is not an error).
- [ ] **Step 2: Run** `dotnet test tests/Quartermaster.Docs.Tests -c Release --filter "FullyQualifiedName~WikiLint"` → PASS; `grep -n "Then every piece sum counts" docs/wiki/*.md` → nothing.
- [ ] **Step 3: Full runs**, one at a time: Rules, Vassal, Core, Render, Desktop, Docs, Net → PASS (flaky: re-run once, report both). Build `src/Quartermaster.App -c Release`.
- [ ] **Step 4: Commit** `feat: Workbench warns of a Private read before side(); B11 docs`
