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
        public static void TryGrantPassengerReading(Caravan caravan, int tickNow, ref bool? hasBooks)
        {
            InitReflection();
            if (reflectionFailed) return;

            // Check if this caravan is actually a VehicleCaravan
            if (!vehicleCaravanType.IsInstanceOfType(caravan)) return;

            // Get all humanlike pawns in the caravan
            List<Pawn> humanPawns = new List<Pawn>();
            int vehicleCount = 0;

            foreach (Pawn pawn in caravan.PawnsListForReading)
            {
                if (pawn.Dead || pawn.Downed) continue;

                // Check if this pawn is a vehicle
                if (vehiclePawnType.IsInstanceOfType(pawn))
                {
                    vehicleCount++;
                    continue;
                }

                if (pawn.RaceProps.Humanlike && !pawn.InMentalState)
                {
                    humanPawns.Add(pawn);
                }
            }

            // Need at least 2 humanlike pawns for passenger reading
            // (implies someone else can drive while you read)
            if (humanPawns.Count < 2) return;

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

            // Grant reading joy to roughly half the human pawns
            // (the other half are assumed to be taking driving shifts)
            int readersCount = Math.Max(1, humanPawns.Count / 2);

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
                if ((tickNow + readerOffset) % RecreationUtility.VehicleReadingIntervalTicks == 0)
                {
                    RecreationUtility.GainJoy(reader,
                        RecreationUtility.VehicleReadingJoyGain,
                        readingKind);
                }
            }
        }
    }
}
