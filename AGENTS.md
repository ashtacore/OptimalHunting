# Development Rules

## Default Context

This repository contains **OptimalHunting**, a RimWorld 1.7 mod (`net10.0`, Harmony 3) that improves hunting with smarter pawn positioning/approach AI and risk-calibrated hunting groups.

### Repository Structure

| Path | Description |
| --- | --- |
| `OptimalHunting/` | RimWorld 1.7 mod output (`About/About.xml`, `Defs/`, build output in `Assemblies/` — gitignored) |
| `Source/` | C# mod project (`OptimalHunting.csproj`), split into pure domain logic and thin RimWorld/Harmony integration |
| `Tests/` | Standalone `net10.0` console test runner (`OptimalHunting.Tests.csproj`) that links pure logic files from `Source/` |
| `README.md` | User-facing overview, features, configuration summary, and build/test instructions |
| `CONTRIBUTING.md` | Contribution, issue, and PR guidelines |

**No `MOD-PLAN.md` in repo:** Roadmap planning, milestone breakdowns, and task tracking live exclusively in GitHub Issues and the [OptimalHunting GitHub Project](https://github.com/users/ashtacore/projects/9), with high-level user-facing documentation in `README.md`.

## GitHub & Project Workflow

All non-trivial work is driven by GitHub Issues tracked on the **OptimalHunting** GitHub Project (`https://github.com/users/ashtacore/projects/9`):

- **Plan in Issues, not repo plan files:** Divide work into focused GitHub Issues linked to the OptimalHunting Project board before implementing features.
- **Branch & PR discipline:** Create focused branches from `main` linked to the target issue (`gh issue develop <issue> --name <branch>`). Keep each PR scoped to its issue.
- **Project status:** Move issues across the project board (`Todo` → `In Progress` → `Done`) as work progresses and merges.
- **External actions & confirmations:**
  - Before posting a public comment or opening an issue on a third-party/upstream repo, confirm target and text first.
  - On this repository (`ashtacore/OptimalHunting`), follow `CONTRIBUTING.md`: every PR must reference its linked issue, summarize the change, report build/test verification, and note any untested RimWorld/mod combinations.
  - Never merge PRs to `main`, delete remote branches, or force-push shared history without explicit maintainer approval.

## Architecture & RimWorld Mod Rules

### Keep Domain Logic Pure and Testable

- **Strict separation of concerns:** Combat risk estimation, retaliation/pack-revenge modeling, hunting party selection (Auto and Manual-N), safe melee eligibility, and tactical firing-position scoring MUST live in pure C# classes with **zero dependency on `Verse`, `RimWorld`, or `UnityEngine`**.
- **Thin RimWorld adapter layer:** `MapComponent` party coordination, custom `JobDriver`s, Harmony 3 patches, animal gizmos, `ModSettings` UI, dev-mode calibration actions, and save-state (`Scribe_*`) map RimWorld game objects into pure domain snapshots and apply planned actions back to the game.
- **Data-driven combat & risk scoring:** Compute animal and hunter combat metrics from RimWorld's live stats, `RaceProperties`, `Tool`s, `VerbProperties`, `HuntingStealth`, armor ratings, movement speed, and difficulty multipliers. **NEVER hardcode vanilla or modded animal/weapon `defName` tables** for risk or scoring calculations.
- **Player configurability:** Target a Steam Workshop-ready mod where key behaviors (success probability threshold defaulting to 90%, Wildlife tab / Orders drag-box default mode, melee hunting solo vs. group eligibility, positioning/rally parameters, debug logging) are cleanly exposed in Mod Settings with safe defaults.

### Confirmed Core Gameplay Contracts

- **Risk target:** Default **90% probability of zero colonists downed or killed** (minor scratches allowed), modifiable in Mod Settings.
- **Wild animal controls:** Replace the vanilla Hunt gizmo on selected wild animals with:
  - **Solo Hunt:** Single hunter with smarter AI.
  - **Auto Hunt (split button):** Default click assigns a work-integrated hunting party using the risk formula; split dropdown selects a specific hunter count (`N`) still ranked by the risk formula.
  - **Priority Hunt:** Immediately calls up the risk-formula hunting party (non-drafted, non-emergency hunters) to rally and hunt without waiting for ordinary work-priority turnover.
- **Wildlife tab & Architect → Orders → Hunt:** Default to **Auto Hunt**, configurable in Mod Settings.
- **Melee hunters:** Configurable in Mod Settings—default to **safe solo hunts only** (only when risk formula predicts minimal damage), with an option to include melee pawns in hunting groups as armored blockers/finishers.
- **Smarter positioning:** Close in tightly for 0%-retaliation prey; maintain safe range for retaliatory prey; prefer cells between the animal and the nearest map edge to herd fleeing prey inward; avoid standing inside or between a retaliatory pack; keep ranged party members within RimWorld's 5-tile friendly-fire-safe spacing where practical.

### Non-Disruption & Compatibility Invariants

- **Never override player intent:** Never interrupt or replace `job.playerForced` jobs, drafted pawns, mental states, or emergency jobs (firefighting, emergency tending, rescue).
- **Clean `PutInTheWork` integration:**
  - **NEVER mutate `Pawn_WorkSettings` priorities.**
  - **NEVER hijack, replace, or install conflicting transpilers on `JobGiver_Work.TryIssueJobPackage`** used by `PutInTheWork` (humanlike tending/refueling).
  - Ordinary **Solo Hunt** and **Auto Hunt** assignments MUST flow through normal Hunting work eligibility and respect higher-priority work. Only explicit player-initiated **Priority Hunt** orders may pull non-drafted, non-emergency pawns directly into a hunting party job.
- **Dynamic Def & UI compatibility:**
  - Never hardcode which `WorkTypeDef` owns hunting `WorkGiverDef`s; read live `WorkGiverDef.workType` after XML patches load (FSF Complex Jobs compatible).
  - Keep gizmo and settings UI clean and independent of the pawn inspect pane so RimHUD and similar UI mods remain unaffected.
  - Respect allowed areas, forbidden flags, Ideology rules (`KilledInnocentAnimal`, venerated animals), incapability of violence, and clean save/load (persist durable hunt orders; rebuild transient runtime claims on load).

## Code Quality & Central Utilities

- Target **`net10.0`** with `<Nullable>enable</Nullable>` and clean compiler warnings.
- **Search before writing helpers:** Reuse existing domain calculators, snapshot mappers, and eligibility/guard utilities rather than duplicating pawn eligibility, weapon/combat profiling, or reachability checks across `MapComponent`, `WorkGiver`, `JobDriver`, and gizmo code.
- **TPS & allocation hygiene:** RimWorld runs on a single main thread at 60+ TPS. Avoid per-tick LINQ allocations, full-map scans on every tick, or repeated `StatExtension.GetStatValue` calls in hot loops. Cache party evaluations and tactical position scans on throttled intervals and invalidate cleanly on relevant events.
- **Logging:** Do not spam `Log.Message` on normal ticks. Gate diagnostic output behind a debug-logging mod setting; reserve `Log.Warning` / `Log.Error` for real failures or invalid state.
- **No swallowed failures:** Do not add empty `catch` blocks that hide Harmony patch errors, null `Def` mismatches, or save/load (`ExposeData`) bugs.

## Commands

- **Build mod (Release):**
  ```powershell
  dotnet build Source/OptimalHunting.csproj -c Release
  ```
- **Run unit tests (Release):**
  ```powershell
  dotnet run --project Tests/OptimalHunting.Tests.csproj -c Release
  ```
- Override local game/Harmony locations when needed:
  ```powershell
  dotnet build Source/OptimalHunting.csproj -c Release -p:RimWorldDir="C:/Path/To/RimWorld" -p:HarmonyDir="C:/Path/To/Harmony/1.7/Assemblies"
  ```
- **Never commit** `OptimalHunting/Assemblies/`, `bin/`, `obj/`, RimWorld DLLs, saves (`*.rws`), or logs (`*.log`).
- Never commit unless explicitly asked or working within an authorized implementation batch.

## Testing Guidance

Test the contract the system exposes — not internal wiring.

- Every test in `Tests/` must defend one **concrete, externally observable contract**: risk probability monotonicity, retaliation & pack-revenge scaling, 90% (and custom) threshold party sizing, best-pawn ranking in Auto and Manual-N modes, melee safety gating, map-edge herding preference, pack-avoidance positioning, or friendly-fire-safe formation spacing. If you cannot name the failure mode a test catches, do not add it.

### Good vs. Bad Test Filter

- **Good — risk & party sizing:** Adding a stronger hunter increases predicted zero-downed probability; nearby same-species pack members increase required party size; raising the configured threshold (e.g., 80% → 95%) monotonically requires at least as many hunters; Manual-N mode selects the top `N` hunters by marginal risk reduction.
- **Good — melee eligibility:** An unarmored melee pawn is rejected for a high-retaliation predator while a heavily armored high-melee pawn passes; disabling group melee excludes melee pawns from party selection even when strong.
- **Good — tactical positioning:** For a 0%-retaliation animal, closer firing cells outscore max-range cells; for a retaliatory animal, cells blocking the nearest map edge while staying outside lunge range and away from nearby pack members outscore cells inside the pack or behind the animal relative to the map edge.
- **Good — calibration sanity:** Synthetic high-overmatch matchups approach ~100% success and severely undermatched solo hunts drop well below the threshold.
- **Bad — static echo / tautology:** Never assert that a constructor copied a property, that a list is merely non-empty, or that a default literal equals itself without testing downstream hunting behavior.
- **Bad — source-grepping:** Never write tests that read `.cs` files as text and assert on code strings or comments. Test runtime behavior and observable outputs instead.
- **Isolation:** Tests must be deterministic and order-independent with no shared mutable static state leaking between test cases.

## Changelog & Releases

Once releases begin, maintain `CHANGELOG.md` under `## [Unreleased]` with brief, one-line, user-facing entries grouped under `### Added`, `### Changed`, `### Fixed`, and `### Removed`:

- Link internal issue fixes: `Fixed party rally stall when a member is drafted ([#12](https://github.com/ashtacore/OptimalHunting/issues/12))`.
- Link external PRs with contributor credit: `Added custom preset profiles for risk thresholds ([#34](https://github.com/ashtacore/OptimalHunting/pull/34) by [@username](https://github.com/username))`.
- Never rewrite already-released sections.
