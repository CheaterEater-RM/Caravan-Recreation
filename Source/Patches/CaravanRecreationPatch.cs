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
    /// Patches on Caravan_NeedsTracker that together replace vanilla joy/rest handling
    /// for pawns actively using camp entertainment equipment.
    ///
    /// Execution order each caravan tick:
    ///   1. Prefix on TrySatisfyPawnsNeeds  — pre-computes which pawns are entertaining
    ///      this tick and populates ActiveEntertainers. Also builds availableJoyKinds once.
    ///   2. Vanilla loops per pawn:
    ///        a. Prefix on TrySatisfyRestNeed — if pawn is in ActiveEntertainers, skip rest gain
    ///        b. Prefix on TrySatisfyJoyNeed  — if pawn is in ActiveEntertainers, skip vanilla
    ///           joy and grant our equipment joy instead
    ///   3. Postfix on TrySatisfyPawnsNeeds — handles sightseeing (moving) and consumables,
    ///      then clears ActiveEntertainers for next tick.
    ///
    /// When equipment is NOT available or our priority system decides the pawn should sleep,
    /// vanilla rest and joy run completely unmodified.
    ///
    /// Entertainment sources provided:
    ///   WHILE MOVING:
    ///     1. Passive sightseeing (Meditative) — small constant joy from new landscapes
    ///
    ///   WHILE STOPPED — equipment active (replaces vanilla joy + rest this tick):
    ///     2. Equipment-based camp entertainment (Reading, Gaming, Music, etc.)
    ///
    ///   WHILE STOPPED — no equipment (vanilla runs unchanged):
    ///     Vanilla Meditative/Social joy at 10%/hr, normal rest gain
    ///
    ///   MOVING OR STOPPED (fallback when joy is critically low, settings-gated):
    ///     3. Consumable joy foods like chocolate (Gluttonous)
    ///     4. Recreational drugs per drug policy (Chemical)
    ///
    ///   VEHICLE PASSENGERS (soft dependency on Vehicle Framework):
    ///     5. Reading books while riding as a passenger
    /// </summary>
    [HarmonyPatch(typeof(Caravan_NeedsTracker), "TrySatisfyPawnsNeeds")]
    internal static class Patch_TrySatisfyPawnsNeeds
    {
        // Pawns actively entertaining this tick — populated by Prefix, consumed by inner
        // patches, cleared by Postfix. Main-thread only; no locking needed.
        internal static readonly HashSet<int> ActiveEntertainers = new HashSet<int>();

        // Available joy kinds from equipment — built once per tick in Prefix.
        internal static List<JoyKindDef> AvailableJoyKinds = null;

        // ── Prefix: pre-compute who entertains this tick ────────────────

        [HarmonyPrefix]
        public static void Prefix(Caravan_NeedsTracker __instance)
        {
            ActiveEntertainers.Clear();
            AvailableJoyKinds = null;

            Caravan caravan = __instance.caravan;
            if (caravan == null) return;
            if (RecreationUtility.IsCaravanMoving(caravan)) return;

            // Build equipment list once. If empty, nothing to do — vanilla runs for all pawns.
            List<JoyKindDef> joyKinds = RecreationUtility.BuildAvailableJoyKinds(caravan);
            if (joyKinds.Count == 0) return;

            int tickNow = Find.TickManager.TicksGame;

            foreach (Pawn pawn in RecreationUtility.GetAblePawns(caravan))
            {
                Need_Joy joyNeed = pawn.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                // Only claim this pawn if their hash interval is due this tick.
                // Mirrors vanilla's IsHashIntervalTick(1250) gate in TrySatisfyJoyNeed.
                if (!pawn.IsHashIntervalTick(RecreationUtility.CampRecIntervalTicks)) continue;

                if (!ShouldEntertainThisTick(pawn, caravan, joyNeed))  continue;

                // This pawn will be entertained — register them.
                ActiveEntertainers.Add(pawn.thingIDNumber);
            }

            // Only cache kinds if at least one pawn is entertaining.
            if (ActiveEntertainers.Count > 0)
                AvailableJoyKinds = joyKinds;
        }

        // ── Postfix: sightseeing + consumables + cleanup ─────────────────

        [HarmonyPostfix]
        public static void Postfix(Caravan_NeedsTracker __instance)
        {
            Caravan caravan = __instance.caravan;
            if (caravan == null) return;

            int tickNow = Find.TickManager.TicksGame;
            bool isMoving = RecreationUtility.IsCaravanMoving(caravan);

            List<Pawn> ablePawns = RecreationUtility.GetAblePawns(caravan);
            if (ablePawns.Count == 0) return;

            bool? hasJoyFood = null;
            bool? hasJoyDrugs = null;

            foreach (Pawn pawn in ablePawns)
            {
                Need_Joy joyNeed = pawn.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                int pawnOffset = pawn.thingIDNumber;

                if (isMoving)
                    HandleSightseeing(pawn, caravan, joyNeed, tickNow, pawnOffset);

                HandleConsumables(pawn, caravan, joyNeed, tickNow, pawnOffset,
                    ref hasJoyFood, ref hasJoyDrugs);
            }

            // Vehicle passenger reading (soft dependency)
            if (isMoving && HarmonyPatches.VehicleFrameworkLoaded)
            {
                bool? hasBooks = null;
                HandleVehiclePassengerReading(caravan, tickNow, ref hasBooks);
            }

            // Clear for next tick — must happen after all inner patches have run.
            ActiveEntertainers.Clear();
            AvailableJoyKinds = null;
        }

        // ── Priority logic (shared between Prefix and tests) ────────────

        /// <summary>
        /// Returns true if this pawn should be entertained (not sleeping) this tick.
        /// Does not check equipment availability or tick intervals — caller handles those.
        ///
        /// Priority 1: Rest at or below exhausted threshold → always sleep, never entertain
        /// Priority 2: Well-rested, joy not yet satisfied → entertain
        /// Priority 3: Tired, joy not yet satisfied → entertain until joy reaches threshold
        /// Priority 4: Both needs satisfied → entertain during day, sleep at night
        /// </summary>
        internal static bool ShouldEntertainThisTick(Pawn pawn, Caravan caravan, Need_Joy joyNeed)
        {
            Need_Rest restNeed = pawn.needs?.rest;
            float restLevel = restNeed?.CurLevel ?? 1.0f;
            float joyLevel = joyNeed.CurLevel;

            if (restLevel <= RecreationUtility.ExhaustedRestThreshold)
                return false;

            if (restLevel >= RecreationUtility.WellRestedThreshold)
            {
                if (joyLevel >= RecreationUtility.RecSatisfiedThreshold)
                    // Both satisfied — entertain during day only
                    return !CaravanNightRestUtility.RestingNowAt(caravan.Tile);
                else
                    // Well-rested, joy low — entertain
                    return true;
            }
            else
            {
                // Tired — only entertain if joy still needs filling
                return joyLevel < RecreationUtility.RecSatisfiedThreshold;
            }
        }

        // ── Sightseeing (moving only) ───────────────────────────────────

        private static void HandleSightseeing(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset)
        {
            if ((tickNow + pawnOffset) % RecreationUtility.SightseeingIntervalTicks != 0) return;

            JoyKindDef meditativeKind = DefDatabase<JoyKindDef>.GetNamedSilentFail("Meditative");
            if (meditativeKind == null) return;

            float biomeFactor = GetBiomeSightseeingFactor(caravan.Tile);
            RecreationUtility.GainJoy(pawn,
                RecreationUtility.SightseeingJoyGain * biomeFactor,
                meditativeKind);
        }

        // ── Consumables (moving or stopped) ────────────────────────────

        /// <summary>
        /// Fallback consumable use when joy is critically low.
        /// Each type is independently gated by its settings flag and threshold.
        /// </summary>
        private static void HandleConsumables(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset,
            ref bool? hasJoyFood, ref bool? hasJoyDrugs)
        {
            if ((tickNow + pawnOffset) % RecreationUtility.ConsumableIntervalTicks != 0) return;

            var settings = CaravanRecreation_Mod.Settings;
            if (settings == null) return;

            if (settings.enableJoyFood && joyNeed.CurLevel < RecreationUtility.JoyFoodThreshold)
            {
                if (!hasJoyFood.HasValue)
                    hasJoyFood = CaravanInventoryUtility.AllInventoryItems(caravan)
                        .Any(t => RecreationUtility.IsJoyFood(t.def));

                if (hasJoyFood.Value)
                {
                    float gained = RecreationUtility.TryConsumeJoyFood(pawn, caravan);
                    if (gained > 0f) hasJoyFood = null;
                }
            }

            if (settings.enableJoyDrugs && joyNeed.CurLevel < RecreationUtility.JoyDrugThreshold)
            {
                if (!hasJoyDrugs.HasValue)
                    hasJoyDrugs = CaravanInventoryUtility.AllInventoryItems(caravan)
                        .Any(t => RecreationUtility.IsJoyDrug(t.def));

                if (hasJoyDrugs.Value)
                {
                    float gained = RecreationUtility.TryConsumeJoyDrug(pawn, caravan);
                    if (gained > 0f) hasJoyDrugs = null;
                }
            }
        }

        // ── Vehicle passenger reading ───────────────────────────────────

        private static void HandleVehiclePassengerReading(Caravan caravan, int tickNow,
            ref bool? hasBooks)
        {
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

        private static float GetBiomeSightseeingFactor(int tile)
        {
            if (tile < 0) return 1.0f;
            try
            {
                Tile worldTile = Find.WorldGrid[tile];
                if (worldTile == null) return 1.0f;
                float rainfallFactor = worldTile.rainfall / 2000f;
                return Mathf.Clamp(0.5f + Mathf.Min(rainfallFactor, 1.0f), 0.5f, 1.5f);
            }
            catch (Exception ex)
            {
                Log.ErrorOnce($"[CaravanRecreation] Biome factor error for tile {tile}: {ex.Message}",
                    "CaravanRecBiomeError".GetHashCode());
                return 1.0f;
            }
        }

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

            return lowestTolerance >= 0.95f ? null : best;
        }

        // ── Exposed for inner patches ────────────────────────────────────

        internal static void GrantEquipmentJoy(Pawn pawn)
        {
            if (AvailableJoyKinds == null) return;
            JoyKindDef bestKind = PickLeastBoredJoyKind(pawn, AvailableJoyKinds);
            if (bestKind != null)
                RecreationUtility.GainJoy(pawn, RecreationUtility.CampEquipmentJoyGain, bestKind);
        }
    }

    // ── Suppress vanilla joy for active entertainers ────────────────────

    /// <summary>
    /// When a pawn is actively using camp equipment this tick, skip vanilla's
    /// Meditative/Social joy grant and replace it with our equipment joy.
    /// When no equipment is active, vanilla runs unchanged.
    /// </summary>
    [HarmonyPatch(typeof(Caravan_NeedsTracker), "TrySatisfyJoyNeed",
        new[] { typeof(Pawn), typeof(Need_Joy), typeof(int) })]
    internal static class Patch_TrySatisfyJoyNeed
    {
        [HarmonyPrefix]
        public static bool Prefix(Pawn pawn)
        {
            if (!Patch_TrySatisfyPawnsNeeds.ActiveEntertainers.Contains(pawn.thingIDNumber))
                return true; // not entertaining — run vanilla normally

            // Grant our equipment joy in place of vanilla's Meditative/Social
            Patch_TrySatisfyPawnsNeeds.GrantEquipmentJoy(pawn);
            return false; // skip vanilla joy
        }
    }

    // ── Suppress rest gain for active entertainers ──────────────────────

    /// <summary>
    /// When a pawn is actively using camp equipment this tick, skip rest gain.
    /// Pawns are either sleeping or entertaining — not both simultaneously.
    /// When no equipment is active, vanilla rest runs unchanged.
    /// </summary>
    [HarmonyPatch(typeof(Caravan_NeedsTracker), "TrySatisfyRestNeed",
        new[] { typeof(Pawn), typeof(Need_Rest), typeof(int) })]
    internal static class Patch_TrySatisfyRestNeed
    {
        [HarmonyPrefix]
        public static bool Prefix(Pawn pawn)
        {
            if (!Patch_TrySatisfyPawnsNeeds.ActiveEntertainers.Contains(pawn.thingIDNumber))
                return true; // not entertaining — run vanilla rest normally

            return false; // skip rest gain — pawn is entertaining, not sleeping
        }
    }
}
