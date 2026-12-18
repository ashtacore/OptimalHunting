# Changelog

All notable user-facing changes to **OptimalHunting** are documented in this file.

## [Unreleased]

### Added
- RimWorld 1.7 (`.NET 10`, Harmony 3) mod foundation, fail-safe Harmony bootstrapper, and standalone unit test suite ([#1](https://github.com/ashtacore/OptimalHunting/issues/1)).
- Data-driven combat risk evaluator and party selector targeting a configurable zero-colonists-downed/killed probability (default 90%) with Auto, Manual-N, and melee safety gating ([#2](https://github.com/ashtacore/OptimalHunting/issues/2)).
- Scrollable Mod Settings menu and wild-animal **Solo Hunt**, **Auto Hunt** split button (`Auto`, `2–8`, `Cancel`), and **Priority Hunt** gizmos synced with the Wildlife tab and `Orders -> Hunt` ([#3](https://github.com/ashtacore/OptimalHunting/issues/3)).
- Smarter solo hunting AI with close-in docile approach, retaliatory standoff, map-edge herding, pack avoidance, dangerous-death standoff, and safe solo melee hunting ([#4](https://github.com/ashtacore/OptimalHunting/issues/4)).
- Coordinated multi-pawn hunting groups (`OptimalHunting_GroupHunt`) with safe rally staging, friendly-fire-aware ranged positioning, melee-blocker shot-line avoidance, work-integrated Auto/Manual-N dispatch (`PutInTheWork`-compatible), and immediate non-emergency Priority Hunt call-up ([#5](https://github.com/ashtacore/OptimalHunting/issues/5)).
- Dev/God-Mode calibration harness (`[DebugAction]` menu with 7 matchups × 5 hunter loadouts, live trial tracking, summary logging, and CSV export) and RimWorld 1.7.5041 damage-path retaliation reconciliation ([#6](https://github.com/ashtacore/OptimalHunting/issues/6)).
- Isolated RimWorld 1.7 desktop QA verification covering core gameplay, settings UI, gizmos, calibration harness, save/load, and coexistence with `PutInTheWork`, `OptimalWeapons`, `RimHUD`, and `FSF Complex Jobs` ([#7](https://github.com/ashtacore/OptimalHunting/issues/7)).
