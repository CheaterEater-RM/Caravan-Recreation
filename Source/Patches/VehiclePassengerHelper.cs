using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace CaravanRecreation
{
    /// <summary>
    /// Handles Vehicle Framework integration for passenger reading.
    /// Uses reflection to access VF types so we don't need a hard reference.
    ///
    /// The key concept: in a Vehicle Caravan, vehicles have crew roles.
    /// If there are more humanlike pawns than required driver slots,
    /// the passengers can read books while traveling.
    /// </summary>
    public static class VehiclePassengerHelper
    {
        // Cached reflection lookups
        private static Type vehicleCaravanType;
        private static Type vehiclePawnType;
        private static bool reflectionInitialized = false;
        private static bool reflectionFailed = false;

        private static void InitReflection()
        {
            if (reflectionInitialized) return;
            reflectionInitialized = true;

            try
            {
                // Look up Vehicle Framework types by name
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (vehicleCaravanType == null)
                        vehicleCaravanType = asm.GetType("Vehicles.World.VehicleCaravan");
                    if (vehiclePawnType == null)
                        vehiclePawnType = asm.GetType("Vehicles.VehiclePawn");

                    if (vehicleCaravanType != null && vehiclePawnType != null)
                        break;
                }

                if (vehicleCaravanType == null || vehiclePawnType == null)
                {
                    Log.Warning("[CaravanRecreation] Could not find Vehicle Framework types via reflection.");
                    reflectionFailed = true;
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[CaravanRecreation] Reflection init failed: " + ex.Message);
                reflectionFailed = true;
            }
        }

        /// <summary>
        /// Attempts to grant reading joy to vehicle passengers.
        /// Only passengers (not the sole driver) can read.
        /// </summary>
        public static void TryGrantPassengerReading(Caravan caravan, int tickNow, int delta, ref bool? hasBooks)
        {
            InitReflection();
            if (reflectionFailed) return;

            // Check if this caravan is actually a VehicleCaravan
            if (!vehicleCaravanType.IsInstanceOfType(caravan)) return;

            // Count vehicles and collect humanlike pawns separately.
            // Reading is only possible if there are more humans than vehicles,
            // meaning at least one pawn isn't needed as a driver.
            List<Pawn> humanPawns = new List<Pawn>();
            int vehicleCount = 0;

            foreach (Pawn pawn in caravan.PawnsListForReading)
            {
                if (pawn.Dead || pawn.Downed) continue;

                if (vehiclePawnType.IsInstanceOfType(pawn))
                {
                    vehicleCount++;
                    continue;
                }

                if (pawn.RaceProps.Humanlike && !pawn.InMentalState)
                    humanPawns.Add(pawn);
            }

            // Every vehicle needs at least one driver, so passengers = humans - vehicles.
            // If that's <= 0, everyone is driving and nobody can read.
            if (humanPawns.Count <= vehicleCount) return;

            // Check if books are available
            if (!hasBooks.HasValue)
            {
                hasBooks = CaravanInventoryUtility.AllInventoryItems(caravan)
                    .Any(t => RecreationUtility.IsBook(
                        t.GetInnerIfMinified()?.def ?? t.def));
            }
            if (!hasBooks.Value) return;

            JoyKindDef readingKind = DefDatabase<JoyKindDef>.GetNamedSilentFail("Reading");
            if (readingKind == null) return;

            // Only the surplus humans beyond what's needed for driving can read.
            int readersCount = humanPawns.Count - vehicleCount;

            // Sort by joy level (lowest joy first gets priority to read)
            humanPawns.Sort((a, b) =>
            {
                float joyA = a.needs?.joy?.CurLevel ?? 1f;
                float joyB = b.needs?.joy?.CurLevel ?? 1f;
                return joyA.CompareTo(joyB);
            });

            for (int i = 0; i < readersCount && i < humanPawns.Count; i++)
            {
                Pawn reader = humanPawns[i];
                Need_Joy joyNeed = reader.needs?.joy;
                if (joyNeed == null) continue;
                if (joyNeed.CurLevel >= 0.95f) continue;

                int readerOffset = reader.thingIDNumber;
                if (RecreationUtility.IsIntervalTick(tickNow, readerOffset, RecreationUtility.VehicleReadingIntervalTicks, delta))
                {
                    RecreationUtility.GainJoy(reader,
                        RecreationUtility.VehicleReadingJoyGain,
                        readingKind);
                }
            }
        }
    }
}
