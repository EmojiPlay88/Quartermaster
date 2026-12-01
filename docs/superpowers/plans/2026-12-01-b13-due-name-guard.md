# Name list with a guard on the due list fast path (B13) Implementation Plan

**Goal:** wishlist 115 (b). **Spec:** `docs/superpowers/specs/2026-12-01-b13-due-name-guard-design.md`

Constraints: public repo (generic fixtures), `-c Release`, headless, one test project, commits end with the Co-Authored-By line.

### Task 1: Core — guard fast path

- [ ] Tests first in `tests/Quartermaster.Core.Tests/ScheduleDuePerfTests.cs`: guarded pack refresh budget (logs the general-path
      reference), equivalence over viewers and views, edge cases (guard first, intersected name lists, name list under `or`, guard error,
      upper-case names, a Leave row with a guard).
- [ ] `ScheduleDue`: `NameKey(e)` returns the names and whether a guard must be evaluated (cached per expression); `Compute` evaluates
      the shared compiled filter on the named candidates when guarded.
- [ ] Run Core tests; commit.

### Task 2: Review, fix wave, PR

- [ ] Final review (correctness, masking, cache invalidation, old packs); one fix wave; PR; CI green on 3 OSes. No merge.
