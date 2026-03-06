# Caravan Recreation — Design Document

## Overview

Vanilla RimWorld caravans only grant two recreation types while traveling (Solitary) and stopped (Social). This mod layers additional recreation sources on top of the vanilla system without replacing it, using a postfix patch on `Caravan_NeedsTracker.TrySatisfyPawnsNeeds`.

## Core Mechanics

### Recreation Sources

**While Moving:**

| Source | Joy Kind | Mechanism |
|---|---|---|
| Passive sightseeing | Meditative | Small constant gain; scales with tile rainfall as a biome richness proxy |

**While Resting (stopped):**

| Source | Joy Kind | Mechanism |
|---|---|---|
| Books | Reading | Detects `BookComp` on item def; supports MinifiedThing unwrapping |
| Portable games (chess set, etc.) | Gaming_Cerebral / Gaming_Dexterity | Detects `building.joyKind` |
| Instruments | HighCulture | Detects `MusicalInstrumentComp` on item def |

**Moving or Stopped (fallback when joy is critically low):**

| Source | Joy Kind | Mechanism |
|---|---|---|
| Joy foods (chocolate, etc.) | Gluttonous | Consumes item from inventory; also grants nutrition. Non-renewable, so only fires below `ConsumptionRecThreshold` (30%). |
| Recreational drugs | Chemical | Uses `Ingested()` so hediffs/addictions apply; respects drug policy. Same threshold. |

**Vehicle Passengers** *(soft dependency — Vehicle Framework):*

| Source | Joy Kind | Mechanism |
|---|---|---|
| Passenger reading | Reading | Via reflection on `VehicleCaravan`/`VehiclePawn` types; only when `humanPawns.Count >= 2` |

### Rest/Recreation Priority System (Resting Caravans)

Vanilla already handles rest gain. The priority system determines whether to also grant recreation:

| Condition | Behaviour |
|---|---|
| Rest ≤ 5% | Skip recreation — too exhausted, sleep immediately |
| Rest ≥ 90% | Recreate freely |
| Rest < 90%, Joy < 90% | Recreate until joy ≥ 90%, then let vanilla handle rest |
| Rest ≥ 90% AND Joy ≥ 90% | Day/night cycle: recreate during daylight (6:00–21:00 local), rest at night |

### Tolerance Awareness

When multiple joy types are available in camp, `PickLeastBoredJoyKind` selects the type with the lowest current tolerance for the pawn, maximising effective gain.

## Architecture

### Harmony Patches

| Patch Target | Type | Purpose |
|---|---|---|
| `Caravan_NeedsTracker.TrySatisfyPawnsNeeds` | Postfix | Main hook — runs all recreation logic after vanilla need satisfaction |
| `Need_Joy.GetTipString` | Postfix | Appends caravan recreation status to the joy tooltip |

### Key Classes

| Class | Purpose |
|---|---|
| `HarmonyPatches` | `[StaticConstructorOnStartup]` entry point; detects Vehicle Framework |
| `RecreationUtility` | Item classification, drug policy checks, joy granting, caravan state helpers, tuning constants |
| `VehiclePassengerHelper` | Reflection-based Vehicle Framework integration; isolated so reflection failures don't affect the rest of the mod |

## Tuning Constants

All numeric thresholds live as `public const` values in `RecreationUtility`, making them easy to find and adjust without recompilation.

| Constant | Value | Description |
|---|---|---|
| `SightseeingIntervalTicks` | 1250 | Ticks between sightseeing checks (matches vanilla interval) |
| `ConsumableIntervalTicks` | 2500 | Ticks between consumable use checks |
| `CampRecIntervalTicks` | 1250 | Ticks between camp recreation checks |
| `SightseeingJoyGain` | 0.025 | Joy per sightseeing tick (half of vanilla camp rate) |
| `CampEquipmentJoyGain` | 0.05 | Joy per camp recreation tick (matches vanilla camp rate) |
| `VehicleReadingJoyGain` | 0.04 | Joy per vehicle reading tick |
| `ExhaustedRestThreshold` | 0.05 | Rest level below which recreation is skipped |
| `WellRestedThreshold` | 0.90 | Rest level considered "well-rested" |
| `RecSatisfiedThreshold` | 0.90 | Joy level considered "satisfied" |
| `ConsumptionRecThreshold` | 0.30 | Joy level below which consumables are used |

## Compatibility

### Hard Dependencies
- Harmony

### Soft Dependencies
- Vehicle Framework (SmashPhil) — detected via `ModsConfig.IsActive` at startup; VF types accessed via reflection in `VehiclePassengerHelper` to avoid a compile-time reference

### Known Interactions
- Any mod replacing `Caravan_NeedsTracker.TrySatisfyPawnsNeeds` entirely (destructive prefix) would suppress this mod's effects — postfixes are preferred for this reason

## Performance Considerations

- The main patch fires on every caravan tick; all work is gated behind modular tick intervals (`% intervalTicks == 0`) with per-pawn offsets (`pawn.thingIDNumber`) to spread load across ticks
- Inventory cache (`hasJoyFood`, `hasJoyDrugs`, `hasBooks`) is lazily evaluated once per tick and invalidated on consumption
- `GetAblePawns` allocates a new list each call — acceptable given caravan tick rates

## Implementation Notes

- `pather.MovingNow` (not `pather.Moving`) correctly identifies whether the caravan is actually advancing; `Moving` is true even during night rest
- `CaravanInventoryUtility.AllInventoryItems` must be used rather than iterating `PawnsListForReading` directly to cover all carried items
- MinifiedThings must be unwrapped with `GetInnerIfMinified()` before checking the building def for joy kind
- Books are detected by checking for a comp class with "Book" in the name — this avoids a hard reference to the `CompBook` class and supports modded book types
- Instruments similarly use a string-match on "Musical" in the comp class name
