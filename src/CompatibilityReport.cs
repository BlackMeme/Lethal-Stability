using BepInEx.Logging;
using System;
using System.Linq;
using System.Reflection;

namespace LethalStability
{
    internal static class CompatibilityReport
    {
        internal static void Write(ManualLogSource log)
        {
            log.LogInfo("[Compatibility] Starting read-only mod/API scan.");
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var name in new[] { "LethalThings", "SnowyLib", "SCP999", "MyMonsterMod", "GottaGoLethal", "LethalPerformance", "HDLethalCompany", "LethalSponge" })
            {
                var found = assemblies.FirstOrDefault(a =>
                    string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
                log.LogInfo("[Compatibility] " + name + ": " + (found == null ? "not loaded / not detected" : "loaded"));
            }

            ReportMethod(log, assemblies, "LethalThings.RoombaAI", "Update");
            ReportMethod(log, assemblies, "SnowyLib.EnemyAIExtensions", "TargetClosestEnemy");
            ReportMethod(log, assemblies, "GottaGoLethal.MonoBehaviours.SonicFalseRing", "GoFastServerRpc");
            log.LogInfo("[Compatibility] Scan complete. No mods or game objects were modified.");
        }

        private static void ReportMethod(ManualLogSource log, Assembly[] assemblies, string typeName, string methodName)
        {
            var type = assemblies.Select(a => a.GetType(typeName, false)).FirstOrDefault(t => t != null);
            if (type == null)
            {
                log.LogInfo("[Compatibility] " + typeName + " not found.");
                return;
            }

            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Instance | BindingFlags.Static)
                              .Where(m => m.Name == methodName)
                              .ToArray();
            log.LogInfo("[Compatibility] " + typeName + "." + methodName +
                        ": " + (methods.Length == 0 ? "missing" : string.Join(" | ", methods.Select(m => m.ToString()))));
        }
    }
}
