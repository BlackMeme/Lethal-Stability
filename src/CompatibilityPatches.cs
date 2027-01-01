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
        internal static ConfigEntry<bool> RedLocustNullGuard;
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

        private static bool HasInvalid(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            return value.IndexOfAny(new[] { '=', (char)10, (char)9, (char)92, '"', (char)39, '[', ']' }) >= 0;
        }

        private static void Prefix(ref string __0, ref string __1)
        {
            if (PatchSettings.RansomConfigSanitizer == null || !PatchSettings.RansomConfigSanitizer.Value)
                return;

            string oldSection = __0 ?? "";
            string oldKey = __1 ?? "";
            if (!HasInvalid(oldSection) && !HasInvalid(oldKey)) return;

            var frames = new System.Diagnostics.StackTrace(2, false).GetFrames();
            if (frames == null) return;
            var caller = frames.Select(f => f.GetMethod())
                .FirstOrDefault(m => m != null && (
                    (m.DeclaringType?.FullName ?? "").Contains("MyMonsterMod.RansomConfig") ||
                    (m.DeclaringType?.FullName ?? "").Contains("Scopophobia")));

            if (caller == null) return;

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

    // The old Roomba transpiler is intentionally retained as an isolated experimental patch.
    // A failure here can no longer prevent the other compatibility patches from installing.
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
            var replacement = AccessTools.Method(typeof(RoombaTargetClosestPlayerPatch), nameof(TargetClosestPlayerCompat));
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
                Plugin.Log.LogWarning("[Compatibility] Roomba compatibility enabled, but the expected obsolete call was not found. The Roomba method was left unchanged.");
        }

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
                            args[i] = name.Contains("lineofsight") ? requireLineOfSight : (p.HasDefaultValue ? p.DefaultValue : false);
                        else if (p.ParameterType == typeof(float))
                            args[i] = name.Contains("viewwidth") ? viewWidth : (p.HasDefaultValue ? p.DefaultValue : 1.5f);
                        else if (p.ParameterType == typeof(int))
                            args[i] = name.Contains("range") ? (int)Math.Max(0, range) : (p.HasDefaultValue ? p.DefaultValue : -1);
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
                    Plugin.Log.LogWarning("[Compatibility] Blocked Sonic False Ring activation because its NetworkObject was already despawned.");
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

    // Narrow containment for the repeated RedLocustBees.IsHiveMissing null reference.
    // The guard is deliberately limited to this mod's AI interval and this exact stack frame.
    [HarmonyPatch]
    internal static class RedLocustBeesNullGuardPatch
    {
        private static bool _warningLogged;

        private static Type FindTargetType()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }

                var match = types.FirstOrDefault(t => t.Name == "RedLocustBees" &&
                    t.GetMethod("DoAIInterval", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null);
                if (match != null) return match;
            }
            return null;
        }

        private static bool Prepare() =>
            PatchSettings.RedLocustNullGuard != null &&
            PatchSettings.RedLocustNullGuard.Value &&
            FindTargetType() != null;

        private static MethodBase TargetMethod()
        {
            var type = FindTargetType();
            return type == null ? null : AccessTools.Method(type, "DoAIInterval");
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (!(__exception is NullReferenceException) ||
                PatchSettings.RedLocustNullGuard == null ||
                !PatchSettings.RedLocustNullGuard.Value ||
                (__exception.StackTrace ?? "").IndexOf("IsHiveMissing", StringComparison.OrdinalIgnoreCase) < 0)
                return __exception;

            if (!_warningLogged)
            {
                _warningLogged = true;
                Plugin.Log.LogWarning("[Compatibility] Contained a NullReferenceException originating from RedLocustBees.IsHiveMissing. This prevents repeated AI exception spam; the underlying missing hive state still needs in-game validation.");
            }
            return null;
        }
    }

    // Catch the exact SnowyLib targeting failure at SCP-999's AI interval boundary.
    // The prior SnowyLib overload patch did not catch the runtime overload used by v2.4.0.
    [HarmonyPatch]
    internal static class Scp999AiNullGuardPatch
    {
        private static bool _warningLogged;

        private static Type FindTargetType()
        {
            var direct = AccessTools.TypeByName("SCP999.SCP999AI");
            if (direct != null) return direct;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                var match = types.FirstOrDefault(t => t.Name == "SCP999AI");
                if (match != null) return match;
            }
            return null;
        }

        private static bool Prepare() =>
            PatchSettings.SnowyLibNullGuard != null &&
            PatchSettings.SnowyLibNullGuard.Value && FindTargetType() != null;

        private static MethodBase TargetMethod()
        {
            var type = FindTargetType();
            return type == null ? null : AccessTools.Method(type, "DoAIInterval");
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (!(__exception is NullReferenceException) ||
                PatchSettings.SnowyLibNullGuard == null || !PatchSettings.SnowyLibNullGuard.Value ||
                (__exception.StackTrace ?? "").IndexOf("SnowyLib.EnemyAIExtensions.TargetClosestEnemy", StringComparison.OrdinalIgnoreCase) < 0)
                return __exception;

            if (!_warningLogged)
            {
                _warningLogged = true;
                Plugin.Log.LogWarning("[Compatibility] Contained SCP-999's repeated SnowyLib targeting NullReferenceException at DoAIInterval. This prevents the exception loop but does not yet restore a valid follow target.");
            }
            return null;
        }
    }

}
