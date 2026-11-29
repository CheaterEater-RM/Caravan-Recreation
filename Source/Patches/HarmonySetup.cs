using System.Reflection;
using HarmonyLib;
using Verse;

namespace CaravanRecreation
{
    [StaticConstructorOnStartup]
    public static class HarmonyPatches
    {
        public static Harmony harmonyInstance;
        public static bool VehicleFrameworkLoaded = false;

        static HarmonyPatches()
        {
            harmonyInstance = new Harmony("com.cheatereater.caravanrecreation");
            harmonyInstance.PatchAll(Assembly.GetExecutingAssembly());

            // Soft-detect Vehicle Framework at startup
            VehicleFrameworkLoaded = ModsConfig.IsActive("SmashPhil.VehicleFramework");
            if (VehicleFrameworkLoaded)
            {
                Log.Message("[CaravanRecreation] Vehicle Framework detected - passenger reading enabled.");
            }
            else
            {
                Log.Message("[CaravanRecreation] Vehicle Framework not detected - passenger reading disabled.");
            }
        }
    }
}
