# Visibility and aggregates (batch B19) — design (short)

Date: 2026-12-02. Branch `b19-visibility-aggregates` (from master `6d4e765`). Engine wishlist #91, #104, #88. The controller set the
defaults; they are marked "decided". Builds on B6 places, B7 `HiddenValues` / private dice, B8 alliance closure, B11 aggregate
masking and B15 #84 neutral formula ids.

Every new pack field is optional and omitted from JSON when null; blank text becomes null on load (`RulesPackIo.Normalise`). Old packs
keep their bytes and SHA-256, `CurrentFormat` stays 4. Every new command member is omitted when default, so old saves keep their bytes.
Invented test data only.

## #91 A place value that belongs to one side (decided)

- `PropertyDef.PlaceSideId : string?` (`WhenWritingNull`; blank → null, trimmed, in `Normalise`): the side that owns a place property
  (`KeyedBy = "hex"`). `SideFacts.MapReferences` maps a former side id to its side, as for holders.
- **Rule** (decided): a place property that is not Public and has an owning side is seen by a viewer holding that side; the B8 held
  set already holds every side of the owner's alliance, so allies see it too. Everyone else is hidden from it, as from a Private place.
  A Public place is public whatever its owner (validator warning). A place owned by a side the pack lacks is hidden from every player
  view (fail closed). A full view (solo, every side held, game over) sees it as before.
- **One rule**: `HiddenValues.PlaceHidden(RulesPack, PropertyDef?, Func<string,bool> holds)` (new, public) is the place step of
  `HolderValueHidden` / `PieceValueHidden`; so `PlayerView` (Keyed values, ledger history, log redaction), `KeyedValues` (`keyed()` on a
  view, `HiddenIn`, `HiddenFor`, `HiddenForEdit`: Places tab, map hover, local and guest edits) follow it at once. The places that
  judged a place by `IsPublic` alone now ask `PlaceHidden` for the viewer: `PlayerView`'s private-place set (formula working that writes
  or reads a place), `FormulaMasking.AddKeyedHidden` (keyed() reads, filter reads of a place, place outputs), the runner's
  "no preview of a change of a hidden place on a view".
- **Static rules stay fail closed**: `PropertyFacts.IsPublic` is unchanged (an owned place is not Public), so computed properties
  reading it, aggregates (`keyed()` in a filter is already static-hidden) and the B11 verdict treat it as hidden data for everybody;
  nothing becomes visible that the owner rule does not name.
- **Acting rules** unchanged: writing a place still needs the Global write right; a guest or hot-seat player who does not hold the owner
  is refused a manual edit (no blind write, `HiddenForEdit`), as for a Private place.
- **Reveal** (decided): B7's Reveal output does not take keyed properties (one value per target), so a pack makes a secret place value
  public by a formula that writes it to a Public place: `Set KnownSnags, Key = hex(), Expr = keyed(Snags, hex())`. The
  formula's working stays hidden from other sides (it reads the owned place); the Public value shows in every view. Wiki documents it.
- **Validator**: `Property "{p}" has an owning side but is not a place (keyed by hex)` (error); `Property "{p}" is owned by side "{s}",
  which does not exist` (error); `Property "{p}" is Public, so every player sees it; its owning side hides nothing` (warning).
- **Workbench**: Properties grid column `Place side` (19, combo: blank + side names), tooltip; `PropertyEdit.WithPlaceSide`.
- Wiki: Making-a-Rules-Pack (places section), Window-Rules-Workbench.

## #104 A skipped die of a secret roll (decided)

- When a Roll binding of a formula with `PrivateRolls` is skipped by its `When` (its "Only when" is false) the run records a skipped
  roll at that point of the roll order (`FormulaTrace.SkippedRolls : IReadOnlyList<SkippedRoll>`, `SkippedRoll(int Position, string
  Purpose, int Count, int Sides)`; Position = rolled dice before it). Not for a key a dice group shares (B4; the rolled die would log
  nothing either), not for a formula without PrivateRolls (unchanged).
- `FormulaRunner.Commands` interleaves them with the rolled dice: `RollDice(Purpose, Count, Sides, [])` with the new
  `RollDice.Skipped : bool` (`WhenWritingDefault`). Count is the binding's fixed count (`DiceCount ?? 1`), 0 when it has a count
  expression (decided: a skipped branch's expression is never evaluated, it could roll or ask). Reducer: a dice entry with no results;
  log line `{Purpose}: not rolled` (`LogBuilder.Dice`), same piece, side and formula id as a rolled line.
- **Views** (decided): another side's view redacts both as today (`{Side} rolled dice`, neutral formula id, no piece, no results) and
  now also drops the entry's count (Count 0) for every redacted private roll, so a rolled and a skipped die read the same (count, order,
  shape) and a count read from hidden data no longer shows. The owner's view keeps the `not rolled` line (it knows the branch).
  `FilterDice` pairs entry and line by purpose prefix and formula id as before.
- Old logs have no skipped dice; their redacted entries lose only their count (views are never saved).

## #88 One aggregate pass shared by a formula's calls (decided)

- `AggregateVisibility.Cache`: the data pass is memoised per (held set, filter, scope) instead of per call: one tracked pass over the
  scope evaluates the filter on each seen counter and records whether a read was hidden (or a phantom unsafe, or an error) and the sides
  of the matched seen counters; each call's verdict (its property) is then decided from that record. Same answer as the per-call pass
  (proof: a hidden read or error makes every call of the filter hidden in both; a property is hidden exactly when some matched seen
  counter's side hides it, which depends on the side only). `Passes` counts the shared passes.
- `AggregateVisibility.Shared(state, pack, model)` (new): a per-thread cache per state object (weak), invalidated by the cache's
  existing fingerprint (`GameState.ChangeCount` and collection identities): used by `FormulaMasking.HiddenFor` when no cache is given
  and by the runner's `SeenBy` outside a pass, so a dialog's recalcs on an unchanged state do no pass at all.
- Tests: equivalence of verdicts and `SeenBy` with the shared pass and with the per-call pass (kept as an internal test switch) over
  every viewer of an invented fixture and many filters; a perf test with 1300 invented counters and six whole-game sums (one pass per
  viewer instead of six; repeated recalcs reuse it; generous time budget).

## Non-goals

Reveal of keyed values; per-alliance place owners other than through a side; aggregates over keyed properties.
