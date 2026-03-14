using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Patches Need_Joy.GetTipString to append information about
    /// caravan recreation sources currently active for this pawn.
    /// This gives the player visible feedback about what the mod is doing.
    /// </summary>
    [HarmonyPatch(typeof(Need_Joy), "GetTipString")]
    internal static class Patch_JoyTooltip
    {
        // Need.pawn is protected; cache a fast field-ref delegate rather than
        // paying Traverse's reflection cost on every tooltip hover.
        private static readonly AccessTools.FieldRef<Need, Pawn> NeedPawnRef =
            AccessTools.FieldRefAccess<Need, Pawn>("pawn");

        [HarmonyPostfix]
        public static void Postfix(Need_Joy __instance, ref string __result)
        {
            Pawn pawn = NeedPawnRef(__instance);
            if (pawn == null || pawn.Dead) return;

            // Only applies to pawns in a caravan
            Caravan caravan = pawn.GetCaravan();
            if (caravan == null) return;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(); // blank line separator
            sb.AppendLine("-- Caravan Recreation --");

            bool isMoving = RecreationUtility.IsCaravanMoving(caravan);

            if (isMoving)
            {
                sb.AppendLine("Traveling: sightseeing");

                if (RecreationUtility.HasSocialCompany(caravan))
                    sb.AppendLine("Socializing while traveling");

                // Check what consumables are available
                List<Thing> inventory = CaravanInventoryUtility.AllInventoryItems(caravan);

                // Joy foods
                List<string> joyFoods = new List<string>();
                foreach (Thing item in inventory)
                {
                    if (RecreationUtility.IsJoyFood(item.def))
                    {
                        if (!joyFoods.Contains(item.def.label))
                            joyFoods.Add(item.def.label + " x" + item.stackCount);
                    }
                }
                if (joyFoods.Count > 0)
                {
                    sb.AppendLine("Snacking: " + string.Join(", ", joyFoods));
                }

                // Joy drugs (that this pawn's policy allows)
                List<string> joyDrugs = new List<string>();
                foreach (Thing item in inventory)
                {
                    if (RecreationUtility.IsJoyDrug(item.def) &&
                        RecreationUtility.DrugPolicyAllowsForJoy(pawn, item.def))
                    {
                        if (!joyDrugs.Contains(item.def.label))
                            joyDrugs.Add(item.def.label + " x" + item.stackCount);
                    }
                }
                if (joyDrugs.Count > 0)
                {
                    sb.AppendLine("Rec. drugs: " + string.Join(", ", joyDrugs));
                }
            }
            else
            {
                // Resting - show available camp recreation equipment
                List<Thing> inventory = CaravanInventoryUtility.AllInventoryItems(caravan);
                List<string> campActivities = new List<string>();

                bool hasBooks = inventory.Any(t => RecreationUtility.IsBook(
                    t.GetInnerIfMinified()?.def ?? t.def));
                if (hasBooks) campActivities.Add("reading");

                bool hasGames = inventory.Any(t => RecreationUtility.IsPortableGameDef(
                    t.GetInnerIfMinified()?.def ?? t.def));
                if (hasGames) campActivities.Add("games");

                bool hasInstruments = inventory.Any(t => RecreationUtility.IsInstrument(
                    t.GetInnerIfMinified()?.def ?? t.def));
                if (hasInstruments) campActivities.Add("music");

                if (campActivities.Count > 0)
                {
                    sb.AppendLine("Camp activities: " + string.Join(", ", campActivities));
                }

                // Show current rest/recreation priority status
                Need_Rest restNeed = pawn.needs?.rest;
                float restLevel = restNeed?.CurLevel ?? 1.0f;
                float joyLevel = __instance.CurLevel;

                if (restLevel <= RecreationUtility.ExhaustedRestThreshold)
                {
                    sb.AppendLine("Too exhausted for camp recreation");
                }
                else if (restLevel >= RecreationUtility.WellRestedThreshold)
                {
                    if (joyLevel >= RecreationUtility.RecSatisfiedThreshold)
                    {
                        sb.AppendLine("Well-rested and satisfied (day/night cycle)");
                    }
                    else
                    {
                        sb.AppendLine("Well-rested, actively recreating");
                    }
                }
                else
                {
                    if (joyLevel < RecreationUtility.RecSatisfiedThreshold)
                    {
                        sb.AppendLine("Recreating before resting");
                    }
                    else
                    {
                        sb.AppendLine("Recreation satisfied, resting");
                    }
                }
            }

            __result += sb.ToString();
        }
    }
}
