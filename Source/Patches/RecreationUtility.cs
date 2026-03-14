using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Utility methods for caravan recreation logic.
    /// Handles item classification, drug policy checks, and joy granting.
    /// </summary>
    public static class RecreationUtility
    {
        // ── Tick intervals ──────────────────────────────────────────────
        // Vanilla stationary caravan grants 5% joy every 1250 ticks (0.5 hours).
        // We use similar intervals for our features.

        /// <summary>Ticks between passive sightseeing checks while moving.</summary>
        public const int SightseeingIntervalTicks = 1250;

        /// <summary>Ticks between consumable use checks while moving.</summary>
        public const int ConsumableIntervalTicks = 2500;

        /// <summary>Ticks between camp recreation checks while resting.</summary>
        public const int CampRecIntervalTicks = 1250;

        /// <summary>Ticks between vehicle passenger reading checks.</summary>
        public const int VehicleReadingIntervalTicks = 1250;

        // ── Joy amounts ─────────────────────────────────────────────────
        // Tuned relative to vanilla's 5% per 1250 ticks for stationary caravans.

        /// <summary>Joy gained from passive sightseeing per interval (smaller than camp).</summary>
        public const float SightseeingJoyGain = 0.025f;

        /// <summary>Joy gained from camp entertainment with equipment per interval.
        /// Intentionally below vanilla's 5% stopped rate — equipment supplements, not doubles.</summary>
        public const float CampEquipmentJoyGain = 0.03f;

        /// <summary>Joy gained from vehicle passenger reading per interval.</summary>
        public const float VehicleReadingJoyGain = 0.04f;

        // ── Consumable thresholds ───────────────────────────────────
        // Per-type thresholds are now user-configurable via Settings.
        // These pass-through properties keep call sites readable.

        public static float JoyFoodThreshold  => CaravanRecreation_Mod.Settings.joyFoodThreshold;
        public static float JoyDrugThreshold  => CaravanRecreation_Mod.Settings.joyDrugThreshold;

        // ── Rest/recreation priority thresholds ──────────────────────
        // These are now user-configurable. Use the Settings properties at call sites.
        // Kept as pass-through properties here for readability at call sites.

        public static float ExhaustedRestThreshold  => CaravanRecreation_Mod.Settings.exhaustedRestThreshold;
        public static float WellRestedThreshold     => CaravanRecreation_Mod.Settings.wellRestedThreshold;
        public static float RecSatisfiedThreshold   => CaravanRecreation_Mod.Settings.recSatisfiedThreshold;

        // ── Item classification ─────────────────────────────────────────

        /// <summary>
        /// Checks whether a ThingDef is a consumable that grants joy (chocolate, insect jelly, etc.)
        /// These are food items with a joy value > 0 and Gluttonous joy kind.
        /// </summary>
        public static bool IsJoyFood(ThingDef def)
        {
            if (def?.ingestible == null) return false;
            if (def.ingestible.joy <= 0f) return false;

            // Must be Gluttonous type (food consumption recreation)
            JoyKindDef joyKind = def.ingestible.JoyKind;
            return joyKind == JoyKindDefOf.Gluttonous;
        }

        /// <summary>
        /// Checks whether a ThingDef is a drug that grants Chemical joy.
        /// </summary>
        public static bool IsJoyDrug(ThingDef def)
        {
            if (def?.ingestible == null) return false;
            if (def.ingestible.joy <= 0f) return false;
            if (!def.IsDrug) return false;

            JoyKindDef joyKind = def.ingestible.JoyKind;
            return joyKind != null && joyKind.defName == "Chemical";
        }

        /// <summary>
        /// Checks whether a ThingDef is a book (provides Reading joy in camp or vehicle).
        /// Books in RimWorld 1.5+ have the BookComp.
        /// </summary>
        public static bool IsBook(ThingDef def)
        {
            if (def == null) return false;
            if (def.comps != null)
            {
                for (int i = 0; i < def.comps.Count; i++)
                {
                    if (def.comps[i].compClass != null &&
                        def.comps[i].compClass.Name.Contains("Book"))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Checks whether a Thing (possibly minified) is a portable game or recreation item.
        /// These provide Gaming_Cerebral or Gaming_Dexterity recreation.
        /// Items in caravan inventory may be MinifiedThings wrapping the actual building def.
        /// </summary>
        public static bool IsPortableGame(Thing thing)
        {
            if (thing == null) return false;

            // Get the inner def - for MinifiedThings this unwraps to the actual building
            ThingDef def = thing.GetInnerIfMinified()?.def;
            if (def == null) def = thing.def;

            return IsPortableGameDef(def);
        }

        /// <summary>
        /// Checks whether a ThingDef is a recreation building/item.
        /// Checks building.joyKind for gaming types.
        /// </summary>
        public static bool IsPortableGameDef(ThingDef def)
        {
            if (def == null) return false;
            if (def.building != null && def.building.joyKind != null)
            {
                string joyKindName = def.building.joyKind.defName;
                return joyKindName == "Gaming_Cerebral" || joyKindName == "Gaming_Dexterity";
            }
            return false;
        }

        /// <summary>
        /// Checks whether a ThingDef is a musical instrument (provides HighCulture/Music joy).
        /// </summary>
        public static bool IsInstrument(ThingDef def)
        {
            if (def == null) return false;
            if (def.comps != null)
            {
                for (int i = 0; i < def.comps.Count; i++)
                {
                    if (def.comps[i].compClass != null &&
                        def.comps[i].compClass.Name.Contains("Musical"))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Gets the JoyKindDef for a piece of carried recreation equipment.
        /// Properly unwraps MinifiedThings to check the inner building def.
        /// Returns null if the item doesn't provide recreation.
        /// </summary>
        public static JoyKindDef GetEquipmentJoyKind(Thing thing)
        {
            ThingDef def = thing.GetInnerIfMinified()?.def ?? thing.def;

            if (IsBook(def))
                return DefDatabase<JoyKindDef>.GetNamedSilentFail("Reading");

            if (IsInstrument(def))
                return DefDatabase<JoyKindDef>.GetNamedSilentFail("HighCulture");

            if (IsPortableGameDef(def))
            {
                if (def.building?.joyKind != null)
                    return def.building.joyKind;
            }

            return null;
        }

        // ── Drug policy checks ──────────────────────────────────────────

        /// <summary>
        /// Checks whether a pawn's drug policy allows them to use a specific drug
        /// for recreational purposes.
        /// </summary>
        public static bool DrugPolicyAllowsForJoy(Pawn pawn, ThingDef drugDef)
        {
            if (pawn?.drugs?.CurrentPolicy == null) return false;

            DrugPolicyEntry entry = pawn.drugs.CurrentPolicy[drugDef];
            if (entry == null) return false;

            return entry.allowedForJoy;
        }

         /// <summary>──

        /// <summary>
        /// Returns true if the caravan is actually moving this tick.
        /// IMPORTANT: pather.Moving means the caravan has a destination set,
        /// but it can still be stopped for night rest. We need pather.MovingNow
        /// which accounts for night resting and pausing.
        /// </summary>
        public static bool IsCaravanMoving(Caravan caravan)
        {
            if (caravan.pather != null && caravan.pather.MovingNow)
                return true;
            return false;
        }

        /// <summary>
        /// Gets all humanlike, non-dead, non-downed pawns in the caravan.
        /// </summary>
        public static List<Pawn> GetAblePawns(Caravan caravan)
        {
            List<Pawn> result = new List<Pawn>();
            foreach (Pawn pawn in caravan.PawnsListForReading)
            {
                if (pawn.Dead) continue;
                if (pawn.Downed) continue;
                if (!pawn.RaceProps.Humanlike) continue;
                if (pawn.InMentalState) continue;
                result.Add(pawn);
            }
            return result;
        }

        /// <summary>
        /// Grants joy to a pawn of a specific type, respecting tolerance.
        /// Wraps Need_Joy.GainJoy which handles tolerance internally.
        /// </summary>
        public static void GainJoy(Pawn pawn, float amount, JoyKindDef joyKind)
        {
            Need_Joy joyNeed = pawn.needs?.joy;
            if (joyNeed == null) return;
            if (joyKind == null) return;
            if (joyNeed.CurLevel >= 1.0f) return;

            joyNeed.GainJoy(amount, joyKind);
        }

        /// <summary>
        /// Tries to find and consume a joy food item from the caravan inventory.
        /// Grants both joy AND nutrition from the consumed food.
        /// Returns the joy amount granted, or 0 if none found/consumed.
        /// </summary>
        public static float TryConsumeJoyFood(Pawn pawn, Caravan caravan)
        {
            List<Thing> inventory = CaravanInventoryUtility.AllInventoryItems(caravan);

            foreach (Thing item in inventory)
            {
                if (!IsJoyFood(item.def)) continue;

                float joyAmount = item.def.ingestible.joy;
                JoyKindDef joyKind = item.def.ingestible.JoyKind;
                float nutrition = item.def.ingestible.CachedNutrition;

                Pawn owner = CaravanInventoryUtility.GetOwnerOf(caravan, item);
                if (item.stackCount > 1)
                {
                    // SplitOff creates a new detached Thing; destroy that.
                    item.SplitOff(1).Destroy(DestroyMode.Vanish);
                }
                else
                {
                    // Must remove from container before destroying, otherwise
                    // the container holds a reference to an already-destroyed Thing.
                    if (owner != null)
                        owner.inventory.innerContainer.Remove(item);
                    item.Destroy(DestroyMode.Vanish);
                }

                // Grant recreation
                GainJoy(pawn, joyAmount, joyKind);

                // Grant nutrition - chocolate and insect jelly are food after all
                Need_Food foodNeed = pawn.needs?.food;
                if (foodNeed != null && nutrition > 0f)
                {
                    foodNeed.CurLevel += nutrition;
                }

                return joyAmount;
            }

            return 0f;
        }

        // ── Camp equipment scan ─────────────────────────────────────

        /// <summary>
        /// Scans caravan inventory once and returns every joy kind available from
        /// carried equipment (books, instruments, games).
        /// Call this once per caravan tick and pass the result into each pawn's
        /// resting recreation handler — do not call per-pawn.
        /// </summary>
        public static List<JoyKindDef> BuildAvailableJoyKinds(Caravan caravan)
        {
            List<JoyKindDef> result = new List<JoyKindDef>();
            foreach (Thing item in CaravanInventoryUtility.AllInventoryItems(caravan))
            {
                JoyKindDef kind = GetEquipmentJoyKind(item);
                if (kind != null && !result.Contains(kind))
                    result.Add(kind);
            }
            return result;
        }

        // ── Caravan state helpers ─────────────────────────────────────

        /// <summary>
        /// Tries to find and consume a recreational drug from the caravan inventory,
        /// respecting the pawn's drug policy.
        /// Returns the joy amount granted, or 0 if none found/allowed/consumed.
        /// </summary>
        public static float TryConsumeJoyDrug(Pawn pawn, Caravan caravan)
        {
            List<Thing> inventory = CaravanInventoryUtility.AllInventoryItems(caravan);

            foreach (Thing item in inventory)
            {
                if (!IsJoyDrug(item.def)) continue;
                if (!DrugPolicyAllowsForJoy(pawn, item.def)) continue;

                float joyAmount = item.def.ingestible.joy;
                JoyKindDef joyKind = item.def.ingestible.JoyKind;

                Pawn owner = CaravanInventoryUtility.GetOwnerOf(caravan, item);
                Thing toIngest;

                if (item.stackCount > 1)
                {
                    toIngest = item.SplitOff(1);
                }
                else
                {
                    toIngest = item;
                    if (owner != null)
                    {
                        owner.inventory.innerContainer.Remove(item);
                    }
                }

                // Use the ingestion system so hediffs, addictions, etc. apply
                toIngest.Ingested(pawn, 0f);

                return joyAmount;
            }

            return 0f;
        }
    }
}