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
    ///      this tick and populates ActiveEntertainers. Builds AvailableJoyKinds once
    ///      (JoyKindDef → best joy amount from carried equipment).
    ///   2. Vanilla loops per pawn:
    ///        a. Prefix on TrySatisfyRestNeed — if pawn is in ActiveEntertainers, skip rest gain
    ///        b. Prefix on TrySatisfyJoyNeed  — if pawn is in ActiveEntertainers, skip vanilla
    ///           joy and grant our equipment joy instead (quality-scaled, best item wins)
    ///   3. Postfix on TrySatisfyPawnsNeeds — handles sightseeing (moving) and consumables,
    ///      then clears ActiveEntertainers for next tick.
    ///
    /// When equipment is NOT available or priority says sleep, vanilla runs unchanged.
    ///
    /// Entertainment sources:
    ///   WHILE MOVING:
    ///     1. Passive sightseeing (Meditative) — small constant joy
    ///     2. Travelling socialising (Social) — reduced rate, requires 2+ conscious pawns
    ///
    ///   WHILE STOPPED — equipment active (replaces vanilla joy + rest):
    ///     2. Equipment joy, quality-scaled via vanilla formula:
    ///        joy = joyGainRate × (0.36/2500) × 1250 × JoyGainFactor (or Book.JoyFactor)
    ///        Best item per joy kind is used. Normal chess table ≈ 18%/interval,
    ///        Legendary book ≈ 45%/interval.
    ///
    ///   WHILE STOPPED — no equipment (vanilla runs unchanged):
    ///     Vanilla Meditative/Social at 10%/hr, normal rest gain
    ///
    ///   MOVING OR STOPPED (fallback, settings-gated):
    ///     3. Consumable joy foods (Gluttonous)
    ///     4. Recreational drugs (Chemical, per drug policy)
    ///
    ///   VEHICLE PASSENGERS (soft dependency on Vehicle Framework):
    ///     5. Reading books while riding as a passenger
    /// </summary>
    [HarmonyPatch(typeof(Caravan_NeedsTracker), "TrySatisfyPawnsNeeds")]
    internal static class Patch_TrySatisfyPawnsNeeds
    {
        // Pawns actively entertaining this tick.
        // Populated by Prefix, consumed by inner patches, cleared by Postfix.
        // Main-thread only — no locking needed.
        internal static readonly HashSet<int> ActiveEntertainers = new HashSet<int>();

        // Best joy amount per kind from carried equipment, built once per tick.
        // Null when moving (no camp entertainment) or when no equipment is present.
        internal static Dictionary<JoyKindDef, float> AvailableJoyKinds = null;

        // ── Prefix: pre-compute who entertains this tick ────────────────
        // Also pre-compute whether moving social is available this tick.
        internal static bool MovingSocialAvailable = false;

        [HarmonyPrefix]
        public static void Prefix(Caravan_NeedsTracker __instance, int delta)
        {
            ActiveEntertainers.Clear();
            AvailableJoyKinds = null;
            MovingSocialAvailable = false;

            Caravan caravan = __instance.caravan;
            if (caravan == null) return;

            if (RecreationUtility.IsCaravanMoving(caravan))
            {
                // Pre-compute social eligibility once for this tick.
                // Mirrors vanilla's 2+ conscious humanlike pawn requirement.
                MovingSocialAvailable = RecreationUtility.HasSocialCompany(caravan);
                return;
            }

            // Build equipment map once. If empty, nothing to override — vanilla runs.
            Dictionary<JoyKindDef, float> joyKinds =
                RecreationUtility.BuildAvailableJoyKinds(caravan);
            if (joyKinds.Count == 0) return;

            int tickNow = Find.TickManager.TicksGame;

            foreach (Pawn pawn in RecreationUtility.GetAblePawns(caravan))
            {
                Need_Joy joyNeed = pawn.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                // Mirror vanilla's IsHashIntervalTick(1250, delta) gate in TrySatisfyJoyNeed
                // so we only claim a pawn on ticks where vanilla would also have fired.
                if (!pawn.IsHashIntervalTick(RecreationUtility.CampRecIntervalTicks, delta)) continue;

                if (!ShouldEntertainThisTick(pawn, caravan, joyNeed)) continue;

                ActiveEntertainers.Add(pawn.thingIDNumber);
            }

            if (ActiveEntertainers.Count > 0)
                AvailableJoyKinds = joyKinds;
        }

        // ── Postfix: sightseeing + consumables + cleanup ─────────────────

        [HarmonyPostfix]
        public static void Postfix(Caravan_NeedsTracker __instance, int delta)
        {
            Caravan caravan = __instance.caravan;
            if (caravan == null) return;

            int tickNow = Find.TickManager.TicksGame;
            bool isMoving = RecreationUtility.IsCaravanMoving(caravan);

            List<Pawn> ablePawns = RecreationUtility.GetAblePawns(caravan);
            if (ablePawns.Count == 0) return;

            bool? hasJoyFood  = null;
            bool? hasJoyDrugs = null;

            foreach (Pawn pawn in ablePawns)
            {
                Need_Joy joyNeed = pawn.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                int pawnOffset = pawn.thingIDNumber;

                if (isMoving)
                {
                    HandleSightseeing(pawn, caravan, joyNeed, tickNow, pawnOffset, delta);
                    HandleMovingSocial(pawn, joyNeed, tickNow, pawnOffset, delta);
                }

                HandleConsumables(pawn, caravan, joyNeed, tickNow, pawnOffset, delta,
                    ref hasJoyFood, ref hasJoyDrugs);
            }

            if (isMoving && HarmonyPatches.VehicleFrameworkLoaded)
            {
                bool? hasBooks = null;
                HandleVehiclePassengerReading(caravan, tickNow, delta, ref hasBooks);
            }

            // Clear for next tick — must happen after all inner patches have run.
            ActiveEntertainers.Clear();
            AvailableJoyKinds = null;
            MovingSocialAvailable = false;
        }

        // ── Priority logic ──────────────────────────────────────────────

        /// <summary>
        /// Returns true if this pawn should be entertained (not sleeping) this tick.
        ///
        /// Priority 1: Rest ≤ exhausted threshold → sleep, never entertain
        /// Priority 2: Well-rested, joy not satisfied → entertain
        /// Priority 3: Tired, joy not satisfied → entertain until joy threshold, then sleep
        /// Priority 4: Both satisfied → entertain during day, sleep at night
        /// </summary>
        internal static bool ShouldEntertainThisTick(Pawn pawn, Caravan caravan, Need_Joy joyNeed)
        {
            Need_Rest restNeed = pawn.needs?.rest;
            float restLevel = restNeed?.CurLevel ?? 1.0f;
            float joyLevel  = joyNeed.CurLevel;

            if (restLevel <= RecreationUtility.ExhaustedRestThreshold)
                return false;

            if (restLevel >= RecreationUtility.WellRestedThreshold)
            {
                if (joyLevel >= RecreationUtility.RecSatisfiedThreshold)
                    return !CaravanNightRestUtility.RestingNowAt(caravan.Tile);
                else
                    return true;
            }
            else
            {
                return joyLevel < RecreationUtility.RecSatisfiedThreshold;
            }
        }

        // ── Sightseeing (moving only) ───────────────────────────────────

        private static void HandleSightseeing(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset, int delta)
        {
            if (!RecreationUtility.IsIntervalTick(tickNow, pawnOffset, RecreationUtility.SightseeingIntervalTicks, delta)) return;

            JoyKindDef meditativeKind = DefDatabase<JoyKindDef>.GetNamedSilentFail("Meditative");
            if (meditativeKind == null) return;

            float biomeFactor = GetBiomeSightseeingFactor(caravan.Tile);
            RecreationUtility.GainJoy(pawn,
                RecreationUtility.SightseeingJoyGain * biomeFactor,
                meditativeKind);
        }

        // ── Moving social (moving only) ─────────────────────────────────

        /// <summary>
        /// Grants reduced-rate Social joy to pawns travelling together.
        /// Requires 2+ conscious humanlike pawns (mirrors vanilla's stopped Social check).
        /// Rate is half of vanilla's stopped Social rate — talking while marching
        /// is less leisurely than sitting around a campfire.
        /// </summary>
        private static void HandleMovingSocial(Pawn pawn,
            Need_Joy joyNeed, int tickNow, int pawnOffset, int delta)
        {
            if (!MovingSocialAvailable) return;
            if (!RecreationUtility.IsIntervalTick(tickNow, pawnOffset, RecreationUtility.SightseeingIntervalTicks, delta)) return;

            if (joyNeed.tolerances.BoredOf(JoyKindDefOf.Social)) return;

            RecreationUtility.GainJoy(pawn,
                RecreationUtility.MovingSocialJoyGain,
                JoyKindDefOf.Social);
        }

        // ── Consumables (moving or stopped) ────────────────────────────

        private static void HandleConsumables(Pawn pawn, Caravan caravan,
            Need_Joy joyNeed, int tickNow, int pawnOffset, int delta,
            ref bool? hasJoyFood, ref bool? hasJoyDrugs)
        {
            if (!RecreationUtility.IsIntervalTick(tickNow, pawnOffset, RecreationUtility.ConsumableIntervalTicks, delta)) return;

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

        private static void HandleVehiclePassengerReading(Caravan caravan, int tickNow, int delta,
            ref bool? hasBooks)
        {
            try
            {
                VehiclePassengerHelper.TryGrantPassengerReading(caravan, tickNow, delta, ref hasBooks);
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
                Log.WarningOnce("[CaravanRecreation] Biome sightseeing factor failed, using 1.0: " + ex.Message,
                    "CaravanRecBiomeFactor".GetHashCode());
                return 1.0f;
            }
        }

        // ── Exposed for inner patches ────────────────────────────────────

        /// <summary>
        /// Grants equipment joy to a pawn using the best available item for their
        /// least-bored joy kind. Called from Patch_TrySatisfyJoyNeed.
        /// </summary>
        internal static void GrantEquipmentJoy(Pawn pawn)
        {
            if (AvailableJoyKinds == null || AvailableJoyKinds.Count == 0) return;

            Need_Joy joyNeed = pawn.needs?.joy;
            if (joyNeed == null) return;

            // Pick the joy kind with the lowest tolerance (pawn benefits most from it),
            // using the best available item's joy amount for that kind.
            JoyKindDef bestKind   = null;
            float bestAmount      = 0f;
            float lowestTolerance = float.MaxValue;

            foreach (var kv in AvailableJoyKinds)
            {
                float tolerance = joyNeed.tolerances[kv.Key];
                if (tolerance >= 0.95f) continue; // completely bored — skip
                if (tolerance < lowestTolerance)
                {
                    lowestTolerance = tolerance;
                    bestKind        = kv.Key;
                    bestAmount      = kv.Value;
                }
            }

            if (bestKind != null)
                RecreationUtility.GainJoy(pawn, bestAmount, bestKind);
        }
    }

    // ── Suppress vanilla joy for active entertainers ────────────────────

    /// <summary>
    /// When a pawn is actively using camp equipment this tick, skip vanilla's
    /// Meditative/Social joy grant and replace it with quality-scaled equipment joy.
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
                return true; // not entertaining — run vanilla

            Patch_TrySatisfyPawnsNeeds.GrantEquipmentJoy(pawn);
            return false; // skip vanilla joy
        }
    }

    // ── Suppress rest gain for active entertainers ──────────────────────

    /// <summary>
    /// When a pawn is actively using camp equipment, skip rest gain.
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
                return true; // not entertaining — run vanilla rest

            return false; // skip rest — pawn is entertaining, not sleeping
        }
    }
}
