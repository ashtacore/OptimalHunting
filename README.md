# OptimalHunting

**OptimalHunting** is a RimWorld 1.7 mod (`.NET 10`, Harmony 3) that upgrades hunting with smarter pawn positioning and risk-calibrated hunting groups.

## Features

- **Smarter Hunting AI**
  - Closes in tightly on zero-retaliation prey instead of taking low-accuracy max-range shots that trigger endless chases.
  - Positions hunters between prey and the nearest map edge to herd wounded animals inward rather than off the map.
  - Maintains safe range against retaliatory animals and avoids standing inside or between a pack that could trigger pack revenge.
  - Supports configurable melee hunting (safe solo hunts by default, with an optional setting to include armored melee pawns in hunting groups).
- **Risk-Calibrated Hunting Groups**
  - Estimates the probability of completing a hunt with **zero colonists downed or killed** based on target and nearby pack stats (HP, melee DPS, armor penetration, speed, retaliation and pack-revenge risk) against available hunters' live combat stats (accuracy, DPS, `HuntingStealth`, armor, health, speed).
  - Assigns the best available hunters until reaching the player-configured success threshold (default **90%**).
  - Coordinates party rally, friendly-fire-safe spacing, and synchronized engagement.
- **Wild Animal Controls**
  - Replaces the vanilla Hunt gizmo on selected wild animals with:
    - **Solo Hunt:** Assigns a single hunter using the smarter AI.
    - **Auto Hunt (split button):** Default action uses the risk formula to assign a work-integrated hunting party; the dropdown selects a specific hunter count (`N`) still ranked by the risk formula.
    - **Priority Hunt:** Immediately calls up the risk-formula hunting party (non-drafted, non-emergency pawns) to rally and hunt right away.
  - Wildlife tab and `Orders -> Hunt` default to **Auto Hunt** (configurable in Mod Settings).
- **God-Mode Calibration Harness**
  - Choose a solo or pack matchup and a hunter loadout in Dev Mode, or observe an existing hunt. Preset squads use the current hunting eligibility and melee safety settings.
  - Summaries score resolved hunts and confirmed escapes. CSV exports also include excluded observations and the time of the primary kill when observed.
- **Mod Compatibility**
  - Designed for clean coexistence with [PutInTheWork](https://github.com/ashtacore/PutInTheWork), [OptimalWeapons](https://github.com/ashtacore/OptimalWeapons), FSF Complex Jobs, and RimHUD.

## Roadmap

All roadmap milestones and tasks are tracked in [GitHub Issues](https://github.com/ashtacore/OptimalHunting/issues) and the [OptimalHunting Project Board](https://github.com/users/ashtacore/projects/9).

## Build and Test

Use the .NET 10 SDK, RimWorld 1.7, and Harmony 3 Workshop files:

```powershell
dotnet build Source/OptimalHunting.csproj -c Release
dotnet run --project Tests/OptimalHunting.Tests.csproj -c Release
```

Override local game/Harmony paths when needed:

```powershell
dotnet build Source/OptimalHunting.csproj -c Release -p:RimWorldDir="C:/Path/To/RimWorld" -p:HarmonyDir="C:/Path/To/Harmony/1.7/Assemblies"
```

## Contributing & License

See [CONTRIBUTING.md](CONTRIBUTING.md) for guidelines. Licensed under the [MIT License](LICENSE).
