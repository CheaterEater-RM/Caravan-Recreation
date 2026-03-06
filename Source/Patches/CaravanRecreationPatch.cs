using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Main Harmony patch on Caravan_NeedsTracker.TrySatisfyPawnsNeeds.
    /// This fires every caravan tick and is where we layer in additional
    /// recreation sources beyond the vanilla Solitary/Social.
    ///
    /// Recreation sources provided:
    ///   WHILE MOVING:
    ///     1. Passive sightseeing (Meditative/Solitary) - small, constant
    ///
    ///   WHILE RESTING (stopped):
    ///     Recreation and rest are handled as separate concerns with a priority system:
    ///       - Rest &lt;= 5%:  Skip recreation entirely, pawn collapses to sleep
    ///       - Rest &gt;= 90%: Do recreation continuously (not tired)
    ///       - Rest &lt; 90%:  Do recreation until recreation reaches 90%, then rest
    ///       - Rest &gt;= 90% AND recreation &gt;= 90%: Recreate during the day, rest at night
    ///     2. Equipment-based camp recreation (Reading, Gaming, Music, etc.)
    ///
    ///   MOVING OR STOPPED (fallback when joy is critically low):
    ///     3. Consumable joy foods like chocolate (Gluttonous) - uses inventory
    ///     4. Recreational drugs per drug policy (Chemical) - uses inventory
    ///     These are non-renewable, so they only trigger below ConsumptionRecThreshold.
    ///
    ///   VEHICLE PASSENGERS (soft dependency on Vehicle Framework):
    ///     5. Reading books while riding as a passenger
    /// </summary>
    [HarmonyPatch(typeof(Caravan_NeedsTracker), "TrySatisfyPawnsNeeds")]
    internal static class Patch_CaravanRecreation
    {
        [HarmonyPostfix]
        public static void Postfix(Caravan_NeedsTracker __instance)
        {
            Caravan caravan = __instance.caravan;
            if (caravan == null) return;

            int tickNow = Find.TickManager.TicksGame;
            bool isMoving = RecreationUtility.IsCaravanMoving(caravan);

            List<Pawn> ablePawns = RecreationUtility.GetAblePawns(caravan);
            if (ablePawns.Count == 0) return;

            // Lazy-init inventory caches to avoid re-scanning per pawn
            bool? hasJoyFood = null;
            bool? hasJoyDrugs = null;

            foreach (Pawn pawn in ablePawns)
            {
                Need_Joy joyNeed = pawn.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                int pawnOffset = pawn.thingIDNumber;

                if (isMoving)
                    HandleMovingRecreation(pawn, caravan, joyNeed, tickNow, pawnOffset);
                else
                    HandleRestingRecreation(pawn, caravan, joyNeed, tickNow, pawnOffset);

                // Consumables are a fallback for critically low joy regardless of movement state.
                // They're non-renewable so the threshold is intentionally strict.
                HandleConsumables(pawn, caravan, joyNeed, tickNow, pawnOffset,
                    ref hasJoyFood, ref hasJoyDrugs);
            }

            // Vehicle passenger reading (soft dependency check)
            if (isMoving && HarmonyPatches.VehicleFrameworkLoaded)
            {
                bool? hasBooks = null;
                HandleVehiclePassengerReading(caravan, tickNow, ref hasBooks);
            }
        }

        // ── Moving recreation ───────────────────────────────────────────

        private static void HandleMovingRecreation(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset)
        {
            // PASSIVE SIGHTSEEING - small Meditative joy from traveling through new landscapes
            if ((tickNow + pawnOffset) % RecreationUtility.SightseeingIntervalTicks == 0)
            {
                JoyKindDef meditativeKind = DefDatabase<JoyKindDef>.GetNamedSilentFail("Meditative");
                if (meditativeKind != null)
                {
                    float biomeFactor = GetBiomeSightseeingFactor(caravan.Tile);
                    RecreationUtility.GainJoy(pawn,
                        RecreationUtility.SightseeingJoyGain * biomeFactor,
                        meditativeKind);
                }
            }
        }

        // ── Consumables (moving or stopped) ────────────────────────────

        /// <summary>
        /// Handles joy food and drug consumption as a fallback when joy is critically low.
        /// Runs regardless of movement state — pawns will eat chocolate on the march or in camp.
        /// These are non-renewable items so the joy threshold is intentionally strict.
        /// </summary>
        private static void HandleConsumables(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset,
            ref bool? hasJoyFood, ref bool? hasJoyDrugs)
        {
            if ((tickNow + pawnOffset) % RecreationUtility.ConsumableIntervalTicks != 0) return;
            if (joyNeed.CurLevel >= RecreationUtility.ConsumptionRecThreshold) return;

            // JOY FOODS (chocolate, insect jelly, etc.)
            if (!hasJoyFood.HasValue)
                hasJoyFood = CaravanInventoryUtility.AllInventoryItems(caravan)
                    .Any(t => RecreationUtility.IsJoyFood(t.def));

            if (hasJoyFood.Value)
            {
                float gained = RecreationUtility.TryConsumeJoyFood(pawn, caravan);
                if (gained > 0f)
                    hasJoyFood = null; // invalidate — one item was consumed
            }

            // RECREATIONAL DRUGS (per drug policy)
            if (!hasJoyDrugs.HasValue)
                hasJoyDrugs = CaravanInventoryUtility.AllInventoryItems(caravan)
                    .Any(t => RecreationUtility.IsJoyDrug(t.def));

            if (hasJoyDrugs.Value)
            {
                float gained = RecreationUtility.TryConsumeJoyDrug(pawn, caravan);
                if (gained > 0f)
                    hasJoyDrugs = null;
            }
        }

        // ── Resting recreation ──────────────────────────────────────────

        /// <summary>
        /// Handles recreation while the caravan is stopped.
        /// Uses a priority system to determine whether to grant recreation:
        ///
        /// Priority 1: Rest &lt;= 5%  - No recreation (too exhausted, sleep immediately)
        /// Priority 2: Rest &gt;= 90% - Always recreate (well-rested, no need to sleep yet)
        /// Priority 3: Rest &lt; 90%  - Recreate until recreation &gt;= 90%, then let them rest
        /// Priority 4: Rest &gt;= 90% AND Recreation &gt;= 90% - Recreate during day, rest at night
        ///
        /// The key insight is that vanilla caravans handle rest gain internally.
        /// Our job is to ALSO grant recreation when appropriate, so both needs
        /// get fulfilled rather than rest always winning.
        /// </summary>
        private static void HandleRestingRecreation(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset)
        {
            if ((tickNow + pawnOffset) % RecreationUtility.CampRecIntervalTicks != 0) return;

            Need_Rest restNeed = pawn.needs?.rest;
            float restLevel = restNeed?.CurLevel ?? 1.0f;
            float joyLevel = joyNeed.CurLevel;

            // ── PRIORITY 1: Completely exhausted → skip recreation, sleep immediately ──
            if (restLevel <= RecreationUtility.ExhaustedRestThreshold)
                return;

            // ── Determine if we should be doing recreation right now ──
            bool shouldRecreate = false;

            if (restLevel >= RecreationUtility.WellRestedThreshold)
            {
                if (joyLevel >= RecreationUtility.RecSatisfiedThreshold)
                {
                    // PRIORITY 4: Both needs high → day/night cycle
                    // Recreate during daylight, rest at night
                    shouldRecreate = IsDaylightAtTile(caravan.Tile);
                }
                else
                {
                    // PRIORITY 2: Well rested but recreation not full → always recreate
                    shouldRecreate = true;
                }
            }
            else
            {
                // PRIORITY 3: Tired (rest < 90%) → recreate until recreation is high enough
                if (joyLevel < RecreationUtility.RecSatisfiedThreshold)
                {
                    shouldRecreate = true;
                }
                // else: recreation is fine, let vanilla handle rest
            }

            if (!shouldRecreate) return;

            // ── Grant camp recreation from carried equipment ──
            List<Thing> inventory = CaravanInventoryUtility.AllInventoryItems(caravan);
            List<JoyKindDef> availableJoyKinds = new List<JoyKindDef>();

            // Scan all inventory items for recreation equipment,
            // unwrapping MinifiedThings to find the real building def inside.
            foreach (Thing item in inventory)
            {
                JoyKindDef kind = RecreationUtility.GetEquipmentJoyKind(item);
                if (kind != null && !availableJoyKinds.Contains(kind))
                    availableJoyKinds.Add(kind);
            }

            // Pick the type the pawn is least bored of
            if (availableJoyKinds.Count > 0)
            {
                JoyKindDef bestKind = PickLeastBoredJoyKind(pawn, availableJoyKinds);
                if (bestKind != null)
                {
                    RecreationUtility.GainJoy(pawn,
                        RecreationUtility.CampEquipmentJoyGain,
                        bestKind);
                }
            }
        }

        // ── Vehicle passenger reading ───────────────────────────────────

        private static void HandleVehiclePassengerReading(Caravan caravan, int tickNow,
            ref bool? hasBooks)
        {
            // Note: no outer tick gate here. VehiclePassengerHelper applies per-pawn offsets
            // so each reader fires on their own staggered tick, not all on the same tick.
            try
            {
                VehiclePassengerHelper.TryGrantPassengerReading(caravan, tickNow, ref hasBooks);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce(
                    "[CaravanRecreation] Vehicle passenger reading error: " + ex.Message,
                    "CaravanRecVehicleError".GetHashCode());
            }
        }

        // ── Helpers ─────────────────────────────────────────────────────

        /// <summary>
        /// Checks if it's currently daylight at the given world tile.
        /// Uses the world's longitude-based sun cycle.
        /// </summary>
        private static bool IsDaylightAtTile(int tile)
        {
            if (tile < 0) return true;

            try
            {
                Vector2 lonLat = Find.WorldGrid.LongLatOf(tile);
                float hourOfDay = GenDate.HourFloat(Find.TickManager.TicksAbs, lonLat.x);

                // Consider 6 AM to 9 PM as "daylight" broadly
                return hourOfDay >= 6f && hourOfDay < 21f;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Biome-based multiplier for sightseeing joy.
        /// Uses the tile's rainfall as a proxy for visual interest.
        /// </summary>
        private static float GetBiomeSightseeingFactor(int tile)
        {
            if (tile < 0) return 1.0f;

            try
            {
                Tile worldTile = Find.WorldGrid[tile];
                if (worldTile == null) return 1.0f;

                float rainfallFactor = worldTile.rainfall / 2000f;
                float factor = 0.5f + Mathf.Min(rainfallFactor, 1.0f);

                return Mathf.Clamp(factor, 0.5f, 1.5f);
            }
            catch
            {
                return 1.0f;
            }
        }

        /// <summary>
        /// Picks the JoyKindDef from the available list that the pawn has
        /// the lowest tolerance for (will benefit most from).
        /// </summary>
        private static JoyKindDef PickLeastBoredJoyKind(Pawn pawn, List<JoyKindDef> available)
        {
            Need_Joy joyNeed = pawn.needs?.joy;
            if (joyNeed == null || available.Count == 0) return null;

            JoyKindDef best = null;
            float lowestTolerance = float.MaxValue;

            foreach (JoyKindDef kind in available)
            {
                float tolerance = joyNeed.tolerances[kind];
                if (tolerance < lowestTolerance)
                {
                    lowestTolerance = tolerance;
                    best = kind;
                }
            }

            // Don't use a type the pawn is completely bored of
            if (lowestTolerance >= 0.95f) return null;

            return best;
        }
    }
}