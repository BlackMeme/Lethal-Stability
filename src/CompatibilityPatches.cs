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
                // The old method token may no longer resolve to a MethodInfo on v81.
                // Match its metadata name as well as a resolved MethodInfo; the call-site
                // still has the legacy (float, bool, float) stack shape.
                string operandName = instruction.operand == null ? "" : instruction.operand.ToString();
                bool isTargetCall = (instruction.operand is MethodInfo method && method.Name == "TargetClosestPlayer") ||
                    operandName.IndexOf("TargetClosestPlayer", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isTargetCall)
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


    // Shared, reflection-only network validation. It avoids compile-time coupling to
    // individual mod assemblies and checks the live NGO spawn registry, not just IsSpawned.
    internal static class NetworkObjectSafety
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static object GetMember(object instance, string name)
        {
            for (var type = instance?.GetType(); type != null; type = type.BaseType)
            {
                var property = type.GetProperty(name, Flags);
                if (property != null) { try { return property.GetValue(instance, null); } catch { } }
                var field = type.GetField(name, Flags);
                if (field != null) { try { return field.GetValue(instance); } catch { } }
            }
            return null;
        }

        internal static bool IsRegistered(object component)
        {
            var networkObject = GetMember(component, "NetworkObject");
            if (networkObject == null) return false;
            var spawned = GetMember(networkObject, "IsSpawned");
            if (!(spawned is bool) || !(bool)spawned) return false;

            var objectId = GetMember(networkObject, "NetworkObjectId");
            if (objectId == null) return false;
            var managerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
            object singleton = null;
            if (managerType != null)
            {
                var singletonProperty = managerType.GetProperty("Singleton", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (singletonProperty != null) { try { singleton = singletonProperty.GetValue(null, null); } catch { } }
                if (singleton == null)
                {
                    var singletonField = managerType.GetField("Singleton", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (singletonField != null) { try { singleton = singletonField.GetValue(null); } catch { } }
                }
            }
            // Treat an uninspectable registry as unknown/unsafe for these RPC repairs.
            // A fail-open result here was allowing calls that the server later rejected.
            if (singleton == null) return false;
            var spawnManager = GetMember(singleton, "SpawnManager");
            var spawnedObjects = GetMember(spawnManager, "SpawnedObjects");
            if (spawnedObjects == null) return false;
            var contains = spawnedObjects.GetType().GetMethod("ContainsKey", new[] { objectId.GetType() });
            if (contains == null) return false;
            try { return (bool)contains.Invoke(spawnedObjects, new[] { objectId }); }
            catch { return false; }
        }

        internal static bool TryRepairRegistration(object component)
        {
            if (IsRegistered(component)) return true;
            try
            {
                var networkObject = GetMember(component, "NetworkObject");
                var networkObjectType = AccessTools.TypeByName("Unity.Netcode.NetworkObject");
                if (networkObject == null && networkObjectType != null && component is UnityEngine.Component unityComponent)
                    networkObject = unityComponent.GetComponent(networkObjectType);
                if (networkObject == null || networkObjectType == null) return false;

                var managerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                var manager = managerType?.GetProperty("Singleton", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null, null);
                if (manager == null || !(GetMember(manager, "IsServer") is bool isServer) || !isServer) return false;

                bool isSpawned = GetMember(networkObject, "IsSpawned") is bool state && state;
                if (isSpawned)
                {
                    var despawn = networkObjectType.GetMethod("Despawn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new[] { typeof(bool) }, null);
                    if (despawn == null) return false;
                    despawn.Invoke(networkObject, new object[] { false });
                }

                var spawn = networkObjectType.GetMethod("Spawn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(bool) }, null);
                if (spawn == null) return false;
                spawn.Invoke(networkObject, new object[] { true });
                return IsRegistered(component);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[Compatibility] NetworkObject registration repair failed: " + ex.GetBaseException().Message);
                return false;
            }
        }
    }

    // RikaFurud WIP still calls the removed three-argument EnemyAI targeting API.
    // Replace only that call inside her AI interval with a runtime-compatible bridge.
    [HarmonyPatch]
    internal static class RikaFurudeTargetingCompatibilityPatch
    {
        private static bool _warningLogged;
        private static Type FindType()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                var found = types.FirstOrDefault(t => t.Name == "Rika_FurudeAI");
                if (found != null) return found;
            }
            return null;
        }

        private static bool Prepare() => FindType() != null;
        private static MethodBase TargetMethod()
        {
            var type = FindType();
            return type == null ? null : AccessTools.Method(type, "DoAIInterval");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var replacement = AccessTools.Method(typeof(RikaFurudeTargetingCompatibilityPatch), nameof(TargetClosestPlayerCompat));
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
                Plugin.Log.LogInfo("[Compatibility] Rika Furude targeting API bridge installed (" + replaced + " call(s)).");
            else if (!_warningLogged)
            {
                _warningLogged = true;
                Plugin.Log.LogWarning("[Compatibility] Rika AI was found, but its obsolete TargetClosestPlayer call signature was not found; no targeting rewrite was applied.");
            }
        }

        private static bool TargetClosestPlayerCompat(object enemy, float range, bool requireLineOfSight, float viewWidth)
        {
            if (enemy == null) return false;
            try
            {
                for (var type = enemy.GetType().BaseType; type != null; type = type.BaseType)
                {
                    var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        .Where(m => m.Name == "TargetClosestPlayer" && m.ReturnType == typeof(bool))
                        .OrderBy(m => m.GetParameters().Length);
                    foreach (var method in methods)
                    {
                        var parameters = method.GetParameters();
                        if (parameters.Any(p => !p.IsOptional && p.ParameterType != typeof(bool) &&
                            p.ParameterType != typeof(float) && p.ParameterType != typeof(int))) continue;
                        var args = new object[parameters.Length];
                        for (int i = 0; i < parameters.Length; i++)
                        {
                            var p = parameters[i];
                            var name = (p.Name ?? "").ToLowerInvariant();
                            if (p.ParameterType == typeof(bool))
                                args[i] = name.Contains("line") ? requireLineOfSight : (p.HasDefaultValue ? p.DefaultValue : false);
                            else if (p.ParameterType == typeof(float))
                                args[i] = name.Contains("width") || name.Contains("view") ? viewWidth :
                                    (p.HasDefaultValue ? p.DefaultValue : range);
                            else if (p.ParameterType == typeof(int))
                                args[i] = name.Contains("range") ? (int)Math.Max(0, range) :
                                    (p.HasDefaultValue ? p.DefaultValue : -1);
                            else args[i] = p.DefaultValue;
                        }
                        var result = method.Invoke(enemy, args);
                        if (result is bool) return (bool)result;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[Compatibility] Rika targeting bridge failed safely: " + ex.GetBaseException().Message);
            }
            return false;
        }
    }

    // Rika also emits animation ClientRpcs from Start/AI. Do not send them until the
    // enemy exists in Netcode's live SpawnedObjects registry.
    [HarmonyPatch]
    internal static class RikaFurudeAnimationRpcGuardPatch
    {
        private static bool _warned;
        private static Type FindType()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                var found = types.FirstOrDefault(t => t.Name == "Rika_FurudeAI");
                if (found != null) return found;
            }
            return null;
        }
        private static bool Prepare() => FindType() != null;
        private static MethodBase TargetMethod()
        {
            var type = FindType();
            return type == null ? null : AccessTools.Method(type, "DoAnimationClientRpc");
        }
        private static bool Prefix(object __instance)
        {
            if (NetworkObjectSafety.TryRepairRegistration(__instance)) return true;
            if (!_warned)
            {
                _warned = true;
                Plugin.Log.LogWarning("[Compatibility] Blocked Rika animation RPC because her NetworkObject could not be registered on the server.");
            }
            return false;
        }
    }

    // Sonic's previous guard checked only IsSpawned during ItemActivate. The failure
    // happens inside GoFastServerRpc, so validate the actual RPC boundary as well.
    [HarmonyPatch]
    internal static class SonicFalseRingRpcBoundaryGuardPatch
    {
        private static bool _warned;
        private static Type FindType() => AccessTools.TypeByName("GottaGoLethal.MonoBehaviours.SonicFalseRing");
        private static bool Prepare() => PatchSettings.SonicRingRpcGuard != null &&
            PatchSettings.SonicRingRpcGuard.Value && FindType() != null;
        private static MethodBase TargetMethod()
        {
            var type = FindType();
            return type == null ? null : AccessTools.Method(type, "GoFastServerRpc");
        }
        private static bool Prefix(object __instance)
        {
            if (NetworkObjectSafety.TryRepairRegistration(__instance)) return true;
            if (!_warned)
            {
                _warned = true;
                Plugin.Log.LogWarning("[Compatibility] Blocked Sonic GoFastServerRpc because the ring could not be registered in the server's Netcode spawn table.");
            }
            return false;
        }
    }

    // DevilDeal sends the interacting player's network ID to its server RPC.
    // Validate both network objects before allowing that interaction to reach the RPC.
    [HarmonyPatch]
    internal static class DevilDealInteractionNetworkGuardPatch
    {
        private static bool _warned;
        private static Type FindType()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                var found = types.FirstOrDefault(t => t.Name == "Dealer" &&
                    t.GetMethod("OnInteract", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null);
                if (found != null) return found;
            }
            return null;
        }
        private static bool Prepare() => FindType() != null;
        private static MethodBase TargetMethod()
        {
            var type = FindType();
            return type == null ? null : type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "OnInteract" && m.GetParameters().Length == 1);
        }
        private static bool Prefix(object __instance, object __0)
        {
            if (NetworkObjectSafety.IsRegistered(__instance) && NetworkObjectSafety.IsRegistered(__0)) return true;
            if (!_warned)
            {
                _warned = true;
                Plugin.Log.LogWarning("[Compatibility] Blocked DevilDeal interaction because the Dealer or interacting player was not registered in Netcode's spawn table.");
            }
            return false;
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


namespace LethalStability
{


    // DevilDeal 1.0.4 calls its ServerRpc from OnInteract even when the Dealer's
    // NetworkObject has not entered Netcode's SpawnedObjects table. On the host,
    // register the already-loaded Dealer object before allowing the RPC to execute.
    // The first interaction is consumed while the host establishes the network object.
    [HarmonyPatch]
    internal static class DevilDealEnsureDealerSpawnedPatch
    {
        private static bool _reported;
        private static Type FindDealerType()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }
                var found = types.FirstOrDefault(t => t.Name == "Dealer" &&
                    t.GetMethod("OnInteract", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null);
                if (found != null) return found;
            }
            return null;
        }

        private static bool Prepare() => FindDealerType() != null;

        private static MethodBase TargetMethod()
        {
            var type = FindDealerType();
            return type?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "OnInteract" && m.GetParameters().Length == 1);
        }

        private static bool Prefix(object __instance)
        {
            try
            {
                var networkObjectType = AccessTools.TypeByName("Unity.Netcode.NetworkObject");
                var networkObject = networkObjectType == null ? null :
                    (__instance as UnityEngine.Component)?.GetComponent(networkObjectType)
                    ?? (__instance as UnityEngine.Component)?.GetComponentInParent(networkObjectType);
                if (networkObject == null)
                {
                    WarnOnce("Dealer has no NetworkObject component; cannot repair its RPC registration.");
                    return false;
                }

                bool spawned = (bool)(networkObjectType.GetProperty("IsSpawned")?.GetValue(networkObject, null) ?? false);
                if (spawned) return true;

                var managerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                var manager = managerType?.GetProperty("Singleton", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                bool isServer = (bool)(managerType?.GetProperty("IsServer")?.GetValue(manager, null) ?? false);
                bool listening = (bool)(managerType?.GetProperty("IsListening")?.GetValue(manager, null) ?? false);
                if (manager == null || !isServer || !listening)
                {
                    WarnOnce("Dealer is not network-spawned on this client. The host must register the Dealer before interaction.");
                    return false;
                }

                var spawn = networkObjectType.GetMethod("Spawn", BindingFlags.Instance | BindingFlags.Public,
                    null, new[] { typeof(bool) }, null);
                if (spawn == null)
                {
                    WarnOnce("NetworkObject.Spawn(bool) is unavailable; Dealer RPC cannot be repaired.");
                    return false;
                }

                spawn.Invoke(networkObject, new object[] { true });
                bool nowSpawned = (bool)(networkObjectType.GetProperty("IsSpawned")?.GetValue(networkObject, null) ?? false);
                if (!nowSpawned)
                {
                    WarnOnce("Tried to register Dealer on the host, but Netcode did not mark it spawned.");
                    return false;
                }

                WarnOnce("Registered the DevilDeal Dealer NetworkObject on the host. Interact once more to begin the deal.");
                return false;
            }
            catch (Exception ex)
            {
                WarnOnce("Dealer network-spawn repair failed: " + ex.GetBaseException().Message);
                return false;
            }
        }

        private static void WarnOnce(string message)
        {
            if (_reported) return;
            _reported = true;
            Plugin.Log.LogWarning("[DevilDeal] " + message);
        }
    }

}
