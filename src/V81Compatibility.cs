using HarmonyLib;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LethalStability
{
    /// <summary>
    /// Let NGO's generated static constructors register legacy RPC handlers.
    /// Never invoke InitializeRPCS_* directly: those methods use Dictionary.Add
    /// and are not idempotent. Running the class constructor is idempotent.
    /// </summary>
    internal static class LegacyRpcRegistration
    {
        private static bool _attempted;

        private static readonly string[] TargetTypes =
        {
            "GottaGoLethal.MonoBehaviours.SonicFalseRing",
            "DevilDeal.Dealer",
            "Rika_Furude.Rika_FurudeAI"
        };

        internal static void Initialize()
        {
            if (_attempted) return;
            _attempted = true;

            foreach (string typeName in TargetTypes)
            {
                Type type = AccessTools.TypeByName(typeName);
                if (type == null) continue;

                try
                {
                    // NGO's IL post-processor emits the registration call from
                    // the type initializer. This triggers it once if not run yet.
                    RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                    Plugin.Log.LogInfo("[RPC compatibility] Checked generated registration initializer for " + typeName + ".");
                }
                catch (Exception ex)
                {
                    // Do not retry on Update: a retry can repeatedly call a
                    // non-idempotent generated Dictionary.Add initializer.
                    Plugin.Log.LogError("[RPC compatibility] One-time registration check failed for " +
                        typeName + ": " + ex.GetBaseException().Message);
                }
            }
        }
    }
}
