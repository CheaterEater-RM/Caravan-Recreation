using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Utility methods for caravan entertainment logic.
    /// Handles item classification, joy amount calculation, drug policy checks, and joy granting.
    /// </summary>
    public static class RecreationUtility
    {
        // ── Tick intervals ──────────────────────────────────────────────
        // Vanilla stopped caravan grants joy every 1250 ticks (0.5 in-game hrs).
        // We use the same base interval so rates are directly comparable.

        /// <summary>Ticks between passive sightseeing checks while moving.</summary>
        public const int SightseeingIntervalTicks = 1250;

        /// <summary>Ticks between consumable use checks (moving or stopped).</summary>
        public const int ConsumableIntervalTicks = 2500;

        /// <summary>Ticks between camp entertainment checks while stopped.</summary>
        public const int CampRecIntervalTicks = 1250;

        /// <summary>Ticks between vehicle passenger reading checks.</summary>
        public const int VehicleReadingIntervalTicks = 1250;

        // ── Joy amounts ─────────────────────────────────────────────────

        /// <summary>
        /// Passive sightseeing gain per interval — intentionally small.
        /// Sightseeing is a background benefit of travel, not a primary source.
        /// </summary>
        public const float SightseeingJoyGain = 0.01f;

        /// <summary>
        /// Base joy gain per interval before quality scaling, matching vanilla's formula:
        ///   joyGainRate(1.0) × (0.36 / 2500) × 1250 ticks = 0.18
        ///
        /// This is then multiplied by StatDefOf.JoyGainFactor (buildings) or
        /// Book.JoyFactor (books) to get the quality-scaled final amount:
        ///   Normal building  → 0.18 × 1.00 = 18% per interval
        ///   Legendary building → 0.18 × 1.80 = 32.4% per interval
        ///   Normal book      → 0.18 × 1.80 = 32.4% per interval  (QualityJoyFactor curve)
        ///   Legendary book   → 0.18 × 2.50 = 45% per interval
        /// </summary>
        public const float BaseJoyGainPerInterval = 0.18f;

        /// <summary>Joy gained from vehicle passenger reading per interval.</summary>
        public const float VehicleReadingJoyGain = 0.04f;

        /// <summary>
        /// Social joy granted per interval while moving with 2+ conscious pawns.
        /// Half of vanilla's stopped Social rate (0.18) — marching conversation
        /// is less leisurely than a proper social break.
        /// </summary>
        public const float MovingSocialJoyGain = 0.09f;

        // ── Consumable and priority thresholds ──────────────────────────
        // All configurable via Settings. Pass-through properties for readable call sites.

        public static float JoyFoodThreshold       => CaravanRecreation_Mod.Settings.joyFoodThreshold;
        public static float JoyDrugThreshold       => CaravanRecreation_Mod.Settings.joyDrugThreshold;
        public static float ExhaustedRestThreshold => CaravanRecreation_Mod.Settings.exhaustedRestThreshold;
        public static float WellRestedThreshold    => CaravanRecreation_Mod.Settings.wellRestedThreshold;
        public static float RecSatisfiedThreshold  => CaravanRecreation_Mod.Settings.recSatisfiedThreshold;

        // ── Item classification ─────────────────────────────────────────

        /// <summary>
        /// Returns true if this def is a consumable joy food (chocolate, insect jelly, etc.).
        /// Must have positive joy value and Gluttonous joy kind.
        /// </summary>
        public static bool IsJoyFood(ThingDef def)
        {
            if (def?.ingestible == null) return false;
            if (def.ingestible.joy <= 0f) return false;
            return def.ingestible.JoyKind == JoyKindDefOf.Gluttonous;
        }

        /// <summary>
        /// Returns true if this def is a recreational drug (Chemical joy kind).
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
        /// Returns true if this def is a book (has CompBook, provides Reading joy).
        /// </summary>
        public static bool IsBook(ThingDef def)
        {
            if (def?.comps == null) return false;
            for (int i = 0; i < def.comps.Count; i++)
                if (def.comps[i].compClass?.Name.Contains("Book") == true)
                    return true;
            return false;
        }

        /// <summary>
        /// Returns true if this def is a recreation building with a gaming joy kind
        /// (Gaming_Cerebral or Gaming_Dexterity).
        /// </summary>
        public static bool IsPortableGameDef(ThingDef def)
        {
            if (def?.building?.joyKind == null) return false;
            string name = def.building.joyKind.defName;
            return name == "Gaming_Cerebral" || name == "Gaming_Dexterity";
        }

        /// <summary>
        /// Returns true if this def has a musical instrument comp (provides HighCulture joy).
        /// </summary>
        public static bool IsInstrument(ThingDef def)
        {
            if (def?.comps == null) return false;
            for (int i = 0; i < def.comps.Count; i++)
                if (def.comps[i].compClass?.Name.Contains("Musical") == true)
                    return true;
            return false;
        }

        /// <summary>
        /// Returns the JoyKindDef for a carried item, unwrapping MinifiedThings.
        /// Returns null if the item provides no camp entertainment.
        /// </summary>
        public static JoyKindDef GetEquipmentJoyKind(Thing thing)
        {
            ThingDef def = thing.GetInnerIfMinified()?.def ?? thing.def;

            if (IsBook(def))
                return DefDatabase<JoyKindDef>.GetNamedSilentFail("Reading");

            if (IsInstrument(def))
                return DefDatabase<JoyKindDef>.GetNamedSilentFail("HighCulture");

            if (IsPortableGameDef(def))
                return def.building.joyKind;

            return null;
        }

        /// <summary>
        /// Returns the joy amount this item grants per CampRecIntervalTicks,
        /// using vanilla's formula:
        ///
        ///   joy = joyGainRate × (0.36 / 2500) × delta × extraJoyGainFactor
        ///
        /// where extraJoyGainFactor is:
        ///   - Buildings / instruments: StatDefOf.JoyGainFactor (Recreation Power, quality-scaled)
        ///     Awful=0.76x, Normal=1.0x, Masterwork=1.4x, Legendary=1.8x
        ///   - Books: Book.JoyFactor (quality curve from QualityJoyFactor)
        ///     Awful=1.2x, Normal=1.8x, Masterwork=2.25x, Legendary=2.5x
        ///
        /// joyGainRate is the XML field on JobDef (defaults 1.0).
        /// Most equipment is 1.0; Gaming_Dexterity activities are 1.3 per vanilla XML.
        /// </summary>
        public static float GetEquipmentJoyAmount(Thing thing)
        {
            Thing inner  = thing.GetInnerIfMinified() ?? thing;
            ThingDef def = inner.def;

            // Books: JoyFactor is quality-scaled by QualityJoyFactor curve
            if (inner is Book book)
                return BaseJoyGainPerInterval * book.JoyFactor;

            // Buildings with a joy kind: use JoyGainFactor stat + joyGainRate for kind
            if (def.building?.joyKind != null)
            {
                float joyGainFactor = inner.GetStatValue(StatDefOf.JoyGainFactor);
                float joyGainRate   = GetJoyGainRateForKind(def.building.joyKind);
                return BaseJoyGainPerInterval * joyGainRate * joyGainFactor;
            }

            // Instruments: JoyGainFactor only (no separate joyGainRate in vanilla XML)
            if (IsInstrument(def))
                return BaseJoyGainPerInterval * inner.GetStatValue(StatDefOf.JoyGainFactor);

            return BaseJoyGainPerInterval;
        }

        /// <summary>
        /// Returns the joyGainRate XML value for a given joy kind.
        /// Vanilla job defs default to 1.0 when the field is absent.
        /// Gaming_Dexterity activities (horseshoes, hoopstone, billiards) use 1.3.
        ///
        /// We cannot distinguish billiards from chess by joyKind alone (both Gaming_Cerebral
        /// and Gaming_Dexterity), so Gaming_Cerebral conservatively uses 1.0.
        /// Modded items with unknown rates fall back to 1.0.
        /// </summary>
        private static float GetJoyGainRateForKind(JoyKindDef kind)
        {
            if (kind == null) return 1.0f;
            if (kind.defName == "Gaming_Dexterity") return 1.3f;
            return 1.0f;
        }

        // ── Camp equipment scan ─────────────────────────────────────────

        /// <summary>
        /// Scans caravan inventory once per tick and returns a map of
        /// JoyKindDef → best (highest) joy amount from carried equipment.
        ///
        /// "Best" means the highest joy-per-interval item for each kind.
        /// A Legendary book beats a Normal book; an Excellent chess set beats Poor.
        ///
        /// Returns an empty dictionary when no entertainment equipment is present.
        /// Call this once per caravan tick in the Prefix — not per pawn.
        /// </summary>
        public static Dictionary<JoyKindDef, float> BuildAvailableJoyKinds(Caravan caravan)
        {
            var result = new Dictionary<JoyKindDef, float>();

            foreach (Thing item in CaravanInventoryUtility.AllInventoryItems(caravan))
            {
                JoyKindDef kind = GetEquipmentJoyKind(item);
                if (kind == null) continue;

                float amount = GetEquipmentJoyAmount(item);
                if (!result.TryGetValue(kind, out float existing) || amount > existing)
                    result[kind] = amount;
            }

            return result;
        }

        // ── Drug policy checks ──────────────────────────────────────────

        /// <summary>
        /// Returns true if the pawn's current drug policy allows recreational use
        /// of the given drug.
        /// </summary>
        public static bool DrugPolicyAllowsForJoy(Pawn pawn, ThingDef drugDef)
        {
            if (pawn?.drugs?.CurrentPolicy == null) return false;
            DrugPolicyEntry entry = pawn.drugs.CurrentPolicy[drugDef];
            return entry?.allowedForJoy == true;
        }

        // ── Caravan state helpers ───────────────────────────────────────

        /// <summary>
        /// Returns true if the caravan is actually moving this tick.
        /// pather.Moving = has a destination (true even during night rest).
        /// pather.MovingNow = actually advancing, accounting for rest and pauses.
        /// </summary>
        public static bool IsCaravanMoving(Caravan caravan)
        {
            return caravan.pather?.MovingNow == true;
        }

        /// <summary>
        /// Returns true if the caravan has at least 2 conscious, living humanlike pawns.
        /// Mirrors vanilla's Social joy eligibility check in GetAvailableJoyKindsFor.
        /// </summary>
        public static bool HasSocialCompany(Caravan caravan)
        {
            int count = 0;
            foreach (Pawn pawn in caravan.PawnsListForReading)
            {
                if (pawn.Dead || pawn.Downed || pawn.InMentalState) continue;
                if (!pawn.RaceProps.Humanlike) continue;
                if (++count >= 2) return true;
            }
            return false;
        }

        /// <summary>
        /// Returns all humanlike, conscious, living pawns in the caravan.
        /// </summary>
        public static List<Pawn> GetAblePawns(Caravan caravan)
        {
            var result = new List<Pawn>();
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
        /// Grants joy of the given kind to a pawn, respecting tolerance.
        /// Need_Joy.GainJoy handles tolerance scaling internally.
        /// </summary>
        public static void GainJoy(Pawn pawn, float amount, JoyKindDef joyKind)
        {
            Need_Joy joyNeed = pawn.needs?.joy;
            if (joyNeed == null || joyKind == null) return;
            if (joyNeed.CurLevel >= 1.0f) return;
            joyNeed.GainJoy(amount, joyKind);
        }

        // ── Consumable consumption ──────────────────────────────────────

        /// <summary>
        /// Consumes one joy food item from caravan inventory for the pawn.
        /// Grants both joy and nutrition. Returns joy granted, or 0 if none found.
        /// </summary>
        public static float TryConsumeJoyFood(Pawn pawn, Caravan caravan)
        {
            foreach (Thing item in CaravanInventoryUtility.AllInventoryItems(caravan))
            {
                if (!IsJoyFood(item.def)) continue;

                float joyAmount = item.def.ingestible.joy;
                JoyKindDef kind = item.def.ingestible.JoyKind;
                float nutrition = item.def.ingestible.CachedNutrition;
                Pawn owner      = CaravanInventoryUtility.GetOwnerOf(caravan, item);

                if (item.stackCount > 1)
                {
                    item.SplitOff(1).Destroy(DestroyMode.Vanish);
                }
                else
                {
                    if (owner != null)
                        owner.inventory.innerContainer.Remove(item);
                    else
                        item.holdingOwner?.Remove(item);
                    item.Destroy(DestroyMode.Vanish);
                }

                GainJoy(pawn, joyAmount, kind);

                Need_Food foodNeed = pawn.needs?.food;
                if (foodNeed != null && nutrition > 0f)
                    foodNeed.CurLevel += nutrition;

                return joyAmount;
            }
            return 0f;
        }

        /// <summary>
        /// Consumes one recreational drug from caravan inventory, respecting drug policy.
        /// Uses Ingested() so hediffs and addictions apply correctly.
        /// Returns joy granted, or 0 if none found or policy disallows.
        /// </summary>
        public static float TryConsumeJoyDrug(Pawn pawn, Caravan caravan)
        {
            foreach (Thing item in CaravanInventoryUtility.AllInventoryItems(caravan))
            {
                if (!IsJoyDrug(item.def)) continue;
                if (!DrugPolicyAllowsForJoy(pawn, item.def)) continue;

                float joyAmount = item.def.ingestible.joy;
                Pawn owner      = CaravanInventoryUtility.GetOwnerOf(caravan, item);

                Thing toIngest;
                if (item.stackCount > 1)
                {
                    toIngest = item.SplitOff(1);
                }
                else
                {
                    toIngest = item;
                    if (owner != null)
                        owner.inventory.innerContainer.Remove(item);
                    else
                        item.holdingOwner?.Remove(item);
                }

                toIngest.Ingested(pawn, 0f);
                return joyAmount;
            }
            return 0f;
        }
    }
}
