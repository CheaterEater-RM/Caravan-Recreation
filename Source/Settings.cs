using UnityEngine;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Persisted mod settings.
    /// </summary>
    public class CaravanRecreation_Settings : ModSettings
    {
        // ── Consumables ─────────────────────────────────────────────────
        // Off by default so players are not surprised by items being consumed.

        /// <summary>Allow pawns to eat joy foods (chocolate, insect jelly) when recreation is low.</summary>
        public bool enableJoyFood = false;

        /// <summary>Joy level below which joy foods will be consumed. Only active when enableJoyFood is true.</summary>
        public float joyFoodThreshold = 0.30f;

        /// <summary>Allow pawns to use recreational drugs per their drug policy when recreation is low.</summary>
        public bool enableJoyDrugs = false;

        /// <summary>Joy level below which recreational drugs will be used. Only active when enableJoyDrugs is true.</summary>
        public float joyDrugThreshold = 0.30f;

        // ── Rest/recreation priority thresholds ─────────────────────────

        /// <summary>
        /// Rest level at or below which pawns skip recreation entirely and go straight to sleep.
        /// Keep this low — it should only catch genuinely exhausted pawns.
        /// </summary>
        public float exhaustedRestThreshold = 0.05f;

        /// <summary>
        /// Rest level at or above which pawns are considered well-rested and will prioritise recreation.
        /// Raise this to make pawns rest more aggressively before recreating.
        /// </summary>
        public float wellRestedThreshold = 0.90f;

        /// <summary>
        /// Recreation level at or above which it is considered satisfied.
        /// Pawns will stop actively recreating once this is reached.
        /// </summary>
        public float recSatisfiedThreshold = 0.90f;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref enableJoyFood,           "enableJoyFood",           false);
            Scribe_Values.Look(ref joyFoodThreshold,        "joyFoodThreshold",        0.30f);
            Scribe_Values.Look(ref enableJoyDrugs,          "enableJoyDrugs",          false);
            Scribe_Values.Look(ref joyDrugThreshold,        "joyDrugThreshold",        0.30f);
            Scribe_Values.Look(ref exhaustedRestThreshold,  "exhaustedRestThreshold",  0.05f);
            Scribe_Values.Look(ref wellRestedThreshold,     "wellRestedThreshold",     0.90f);
            Scribe_Values.Look(ref recSatisfiedThreshold,   "recSatisfiedThreshold",   0.90f);
            base.ExposeData();
        }
    }

    /// <summary>
    /// Mod entry point — registers settings. Fires very early; do NOT reference Defs here.
    /// </summary>
    public class CaravanRecreation_Mod : Mod
    {
        public static CaravanRecreation_Settings Settings { get; private set; }

        public CaravanRecreation_Mod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<CaravanRecreation_Settings>();
        }

        public override string SettingsCategory() => "Caravan Recreation";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);

            // ── Consumables ─────────────────────────────────────────────
            listing.Label("Consumables");
            listing.GapLine();

            listing.CheckboxLabeled(
                "Allow joy foods (chocolate, insect jelly, etc.)",
                ref Settings.enableJoyFood,
                "When enabled, pawns with critically low recreation will consume joy foods " +
                "from caravan inventory. These are non-renewable — off by default.");

            if (Settings.enableJoyFood)
            {
                listing.Label(
                    "  Joy food threshold: " + Settings.joyFoodThreshold.ToStringPercent() +
                    "   (consume when joy falls below this level)",
                    tooltip: "Lower values mean pawns will only eat joy foods when nearly miserable. " +
                             "Higher values make consumption more frequent.");
                Settings.joyFoodThreshold = listing.Slider(Settings.joyFoodThreshold, 0.10f, 0.60f);
            }

            listing.Gap();

            listing.CheckboxLabeled(
                "Allow recreational drugs (per pawn drug policy)",
                ref Settings.enableJoyDrugs,
                "When enabled, pawns with critically low recreation will use recreational drugs " +
                "if their drug policy allows it. Non-renewable — off by default.");

            if (Settings.enableJoyDrugs)
            {
                listing.Label(
                    "  Joy drug threshold: " + Settings.joyDrugThreshold.ToStringPercent() +
                    "   (use drugs when joy falls below this level)",
                    tooltip: "Drug consumption always respects each pawn's individual drug policy settings.");
                Settings.joyDrugThreshold = listing.Slider(Settings.joyDrugThreshold, 0.10f, 0.60f);
            }

            listing.GapLine();

            // ── Rest / recreation priority ───────────────────────────────
            listing.Label("Rest / Recreation Priority");
            listing.GapLine();

            listing.Label(
                "Exhausted threshold: " + Settings.exhaustedRestThreshold.ToStringPercent() +
                "   (skip all recreation below this rest level)",
                tooltip: "Pawns below this rest level will ignore recreation entirely and sleep. " +
                         "Keep this low — it should only catch genuinely exhausted pawns.");
            Settings.exhaustedRestThreshold = listing.Slider(Settings.exhaustedRestThreshold, 0.01f, 0.30f);

            listing.Gap();

            listing.Label(
                "Well-rested threshold: " + Settings.wellRestedThreshold.ToStringPercent() +
                "   (prioritise recreation above this rest level)",
                tooltip: "Pawns above this rest level will actively seek recreation. " +
                         "Raise this to make pawns rest more before recreating.");
            Settings.wellRestedThreshold = listing.Slider(Settings.wellRestedThreshold, 0.40f, 1.00f);

            listing.Gap();

            listing.Label(
                "Recreation satisfied threshold: " + Settings.recSatisfiedThreshold.ToStringPercent() +
                "   (stop recreating once joy reaches this level)",
                tooltip: "Pawns stop actively seeking recreation once joy reaches this level. " +
                         "Lower this to let pawns rest sooner once recreation is partially filled.");
            Settings.recSatisfiedThreshold = listing.Slider(Settings.recSatisfiedThreshold, 0.40f, 1.00f);

            listing.GapLine();

            // Reset button
            if (listing.ButtonText("Reset to defaults"))
            {
                Settings.enableJoyFood          = false;
                Settings.joyFoodThreshold       = 0.30f;
                Settings.enableJoyDrugs         = false;
                Settings.joyDrugThreshold       = 0.30f;
                Settings.exhaustedRestThreshold = 0.05f;
                Settings.wellRestedThreshold    = 0.90f;
                Settings.recSatisfiedThreshold  = 0.90f;
            }

            listing.End();
        }
    }
}
