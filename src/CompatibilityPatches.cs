using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace LethalStability
{
    internal static class PatchSettings
    {
        internal static ConfigEntry<bool> RansomConfigSanitizer;
        internal static ConfigEntry<bool> RoombaApiCompatibility;
        internal static ConfigEntry<bool> SnowyLibNullGuard;
        internal static ConfigEntry<bool> SonicRingRpcGuard;
        internal static readonly HashSet<string> SanitizedConfigKeys = new HashSet<string>();
        internal static bool SnowyWarningLogged;
    }

    // Ransom's moon registration passes invalid characters into BepInEx ConfigDefinition.
    // Only sanitize calls originating from the two known affected config binders.
    [HarmonyPatch]
    internal static class InvalidConfigDefinitionPatch
    {
        private static ConstructorInfo TargetMethod()
        {
            return AccessTools.Constructor(typeof(ConfigDefinition), new[] { typeof(string), typeof(string) });
        }

        private static void Prefix(ref string __0, ref string __1)
        {
            if (PatchSettings.RansomConfigSanitizer == null || !PatchSettings.RansomConfigSanitizer.Value)
                return;

            var caller = new System.Diagnostics.StackTrace(2, false).GetFrames()
                ?.Select(f => f.GetMethod())
                .FirstOrDefault(m => m != null && (
                    (m.DeclaringType?.FullName ?? "").Contains("MyMonsterMod.RansomConfig") ||
                    (m.DeclaringType?.FullName ?? "").Contains("Scopophobia")));

            if (caller == null) return;

            string oldSection = __0 ?? "";
            string oldKey = __1 ?? "";
            __0 = Clean(oldSection);
            __1 = Clean(oldKey);

            if ((oldSection != __0 || oldKey != __1) &&
                PatchSettings.SanitizedConfigKeys.Add(caller.DeclaringType.FullName + "." + caller.Name))
            {
                Plugin.Log.LogWarning("[Compatibility] Sanitized invalid config characters from " +
                    caller.DeclaringType.FullName + "." + caller.Name +
                    ". This prevents repeated BepInEx config registration exceptions.");
            }
        }

        private static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            char[] invalid = { '=', (char)10, (char)9, (char)92, '"', (char)39, '[', ']' };
            return new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }
    }

    // The LethalThings build in the supplied log calls an obsolete three-argument
    // TargetClosestPlayer(float,bool,float) overload. Replace only that call inside RoombaAI.
    [HarmonyPatch]
    internal static class RoombaTargetClosestPlayerPatch
    {
        private static bool Prepare() =>
            PatchSettings.RoombaApiCompatibility != null &&
            PatchSettings.RoombaApiCompatibility.Value &&
            AccessTools.TypeByName("LethalThings.RoombaAI") != null;

        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("LethalThings.RoombaAI");
            return type == null ? null : AccessTools.Method(type, "DoAIInterval");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            if (PatchSettings.RoombaApiCompatibility == null || !PatchSettings.RoombaApiCompatibility.Value)
            {
                foreach (var original in instructions) yield return original;
                yield break;
            }

            var replacement = AccessTools.Method(typeof(RoombaTargetClosestPlayerPatch),
                nameof(TargetClosestPlayerCompat));
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo method &&
                    method.Name == "TargetClosestPlayer" &&
                    method.GetParameters().Length == 3 &&
                    method.GetParameters()[0].ParameterType == typeof(float) &&
                    method.GetParameters()[1].ParameterType == typeof(bool) &&
                    method.GetParameters()[2].ParameterType == typeof(float))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    replaced++;
                }
                yield return instruction;
            }

            if (replaced > 0)
                Plugin.Log.LogInfo("[Compatibility] Installed LethalThings Roomba TargetClosestPlayer compatibility bridge.");
            else
                Plugin.Log.LogWarning("[Compatibility] Roomba compatibility enabled, but the expected obsolete call was not found. No Roomba IL was changed.");
        }

        // Stack-compatible replacement for the obsolete instance call.
        private static bool TargetClosestPlayerCompat(object enemy, float range, bool requireLineOfSight, float viewWidth)
        {
            if (enemy == null) return false;

            try
            {
                var methods = enemy.GetType().BaseType?
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.Name == "TargetClosestPlayer")
                    .ToArray() ?? Array.Empty<MethodInfo>();

                foreach (var method in methods.OrderBy(m => Math.Abs(m.GetParameters().Length - 7)))
                {
                    var parameters = method.GetParameters();
                    if (parameters.Length == 0 || parameters.Any(p => !p.IsOptional && p.ParameterType != typeof(bool) &&
                        p.ParameterType != typeof(float) && p.ParameterType != typeof(int)))
                        continue;

                    var args = new object[parameters.Length];
                    for (int i = 0; i < parameters.Length; i++)
                    {
                        var p = parameters[i];
                        string name = (p.Name ?? "").ToLowerInvariant();
                        if (p.ParameterType == typeof(bool))
                            args[i] = name.Contains("lineofsight") ? requireLineOfSight :
                                      (p.HasDefaultValue ? p.DefaultValue : false);
                        else if (p.ParameterType == typeof(float))
                            args[i] = name.Contains("viewwidth") ? viewWidth :
                                      (p.HasDefaultValue ? p.DefaultValue : 1.5f);
                        else if (p.ParameterType == typeof(int))
                            args[i] = name.Contains("range") ? (int)Math.Max(0, range) :
                                      (p.HasDefaultValue ? p.DefaultValue : -1);
                        else
                            args[i] = p.DefaultValue;
                    }

                    var result = method.Invoke(enemy, args);
                    if (result is bool found) return found;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[Compatibility] Roomba target bridge failed safely: " + ex.GetBaseException().Message);
            }

            return false;
        }
    }

    // SnowyLib's helper can dereference transient/null enemy entries during SCP-999 scans.
    // Suppress only NullReferenceException from this one helper; other errors remain visible.
    [HarmonyPatch]
    internal static class SnowyLibTargetNullGuardPatch
    {
        private static bool Prepare() =>
            PatchSettings.SnowyLibNullGuard != null &&
            PatchSettings.SnowyLibNullGuard.Value &&
            AccessTools.TypeByName("SnowyLib.EnemyAIExtensions") != null;

        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("SnowyLib.EnemyAIExtensions");
            if (type == null) return null;
            return type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "TargetClosestEnemy");
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception is NullReferenceException &&
                PatchSettings.SnowyLibNullGuard != null &&
                PatchSettings.SnowyLibNullGuard.Value &&
                (__exception.StackTrace ?? "").IndexOf("SCP999", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!PatchSettings.SnowyWarningLogged)
                {
                    PatchSettings.SnowyWarningLogged = true;
                    Plugin.Log.LogWarning("[Compatibility] Suppressed a NullReferenceException from SnowyLib.TargetClosestEnemy. SCP-999 will retry targeting on its next AI interval.");
                }
                return null;
            }
            return __exception;
        }
    }

    // A Sonic False Ring can outlive/despawn its NetworkObject while its activation
    // callback still attempts to send an RPC. Skip only that invalid activation.
    [HarmonyPatch]
    internal static class SonicFalseRingNetworkGuardPatch
    {
        private static bool _warningLogged;

        private static bool Prepare() =>
            PatchSettings.SonicRingRpcGuard != null &&
            PatchSettings.SonicRingRpcGuard.Value &&
            AccessTools.TypeByName("GottaGoLethal.MonoBehaviours.SonicFalseRing") != null;

        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("GottaGoLethal.MonoBehaviours.SonicFalseRing");
            return type == null ? null : AccessTools.Method(type, "ItemActivate");
        }

        private static bool Prefix(object __instance)
        {
            if (__instance == null) return false;
            try
            {
                var type = __instance.GetType();
                var property = type.GetProperty("NetworkObject", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var networkObject = property?.GetValue(__instance, null);
                if (networkObject == null)
                {
                    var field = type.GetField("NetworkObject", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    networkObject = field?.GetValue(__instance);
                }

                if (networkObject == null) return true;

                var spawnedProperty = networkObject.GetType().GetProperty("IsSpawned",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (spawnedProperty == null || !(spawnedProperty.GetValue(networkObject, null) is bool isSpawned) || isSpawned)
                    return true;

                if (!_warningLogged)
                {
                    _warningLogged = true;
                    Plugin.Log.LogWarning("[Compatibility] Blocked Sonic False Ring activation because its NetworkObject was already despawned. The invalid RPC was not sent.");
                }
                return false;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogDebug("[Compatibility] Sonic ring spawn-state check failed; leaving vanilla activation untouched: " + ex.Message);
                return true;
            }
        }
    }
}
