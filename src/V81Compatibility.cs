using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace LethalStability
{
    /// <summary>
    /// Repairs a specific failure mode in older Netcode for GameObjects mods:
    /// their ILPP-generated InitializeRPCS_* methods and RPC handler tables are
    /// present in the DLL, but the per-NetworkBehaviour RPC table is not populated
    /// when the mod first sends an RPC. This is deliberately not a prefab respawn.
    /// </summary>
    internal static class LegacyRpcRegistration
    {
        private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool _completed;

        private sealed class RpcTarget
        {
            internal readonly string TypeName;
            internal readonly string InitializerName;
            internal readonly uint[] HandlerIds;

            internal RpcTarget(string typeName, string initializerName, params uint[] handlerIds)
            {
                TypeName = typeName;
                InitializerName = initializerName;
                HandlerIds = handlerIds;
            }
        }

        private static readonly RpcTarget[] Targets =
        {
            new RpcTarget("GottaGoLethal.MonoBehaviours.SonicFalseRing", "InitializeRPCS_SonicFalseRing", 3986776512u),
            new RpcTarget("DevilDeal.Dealer", "InitializeRPCS_Dealer", 1417409867u),
            new RpcTarget("Rika_Furude.Rika_FurudeAI", "InitializeRPCS_Rika_FurudeAI", 4097899432u)
        };

        internal static void Initialize()
        {
            if (_completed) return;
            var networkBehaviour = AccessTools.TypeByName("Unity.Netcode.NetworkBehaviour");
            if (networkBehaviour == null) return;

            var tableField = networkBehaviour.GetField("__rpc_func_table", StaticFlags);
            if (tableField == null)
            {
                Plugin.Log.LogError("[RPC compatibility] Unity.Netcode.NetworkBehaviour.__rpc_func_table was not found. The installed Netcode runtime does not expose the expected RPC registry; no registration was attempted.");
                _completed = true;
                return;
            }

            bool allResolved = true;
            foreach (var target in Targets)
            {
                var type = AccessTools.TypeByName(target.TypeName);
                if (type == null) continue; // Optional mod is not installed.

                if (!TryInitializeTarget(networkBehaviour, tableField, type, target))
                    allResolved = false;
            }

            // Retry on a later frame if an optional mod assembly has not loaded yet.
            _completed = allResolved && Targets.All(t => AccessTools.TypeByName(t.TypeName) == null ||
                IsTargetRegistered(networkBehaviour, tableField, AccessTools.TypeByName(t.TypeName), t));
        }

        private static bool TryInitializeTarget(Type networkBehaviour, FieldInfo tableField, Type targetType, RpcTarget target)
        {
            try
            {
                // Confirm that the DLL contains the exact generated RPC handler(s)
                // before invoking its generated registration routine.
                foreach (uint id in target.HandlerIds)
                {
                    var handler = targetType.GetMethods(StaticFlags)
                        .FirstOrDefault(m => m.Name == "__rpc_handler_" + id);
                    if (handler == null || !HasExpectedHandlerSignature(handler, networkBehaviour))
                    {
                        Plugin.Log.LogError("[RPC compatibility] " + target.TypeName +
                            " does not contain the expected generated handler/signature for RPC " + id + ".");
                        return false;
                    }
                }

                if (IsTargetRegistered(networkBehaviour, tableField, targetType, target))
                    return true;

                RuntimeHelpers.RunClassConstructor(targetType.TypeHandle);
                // The class constructor may itself call the generated initializer.
                // Re-check before invoking it to avoid duplicate Dictionary.Add calls.
                if (IsTargetRegistered(networkBehaviour, tableField, targetType, target))
                    return true;

                var initializer = targetType.GetMethod(target.InitializerName, StaticFlags, null, Type.EmptyTypes, null);
                if (initializer == null || initializer.ReturnType != typeof(void))
                {
                    Plugin.Log.LogError("[RPC compatibility] Verified target type " + target.TypeName +
                        " but its zero-argument static initializer " + target.InitializerName + " is missing or has an unexpected signature.");
                    return false;
                }

                initializer.Invoke(null, null);
                if (!IsTargetRegistered(networkBehaviour, tableField, targetType, target))
                {
                    Plugin.Log.LogError("[RPC compatibility] " + target.InitializerName +
                        " executed, but the expected handler IDs were still absent from Netcode's RPC table.");
                    return false;
                }

                Plugin.Log.LogInfo("[RPC compatibility] Registered generated RPC handlers for " +
                    target.TypeName + (target.HandlerIds.Length == 0 ? "." : " (" + string.Join(", ", target.HandlerIds) + ")."));
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[RPC compatibility] Registration failed for " + target.TypeName + ": " +
                    ex.GetBaseException());
                return false;
            }
        }

        private static bool HasExpectedHandlerSignature(MethodInfo handler, Type networkBehaviour)
        {
            var parameters = handler.GetParameters();
            if (!handler.IsStatic || handler.ReturnType != typeof(void) || parameters.Length != 3)
                return false;

            var fastBufferReader = AccessTools.TypeByName("Unity.Netcode.FastBufferReader");
            var rpcParams = AccessTools.TypeByName("Unity.Netcode.__RpcParams");
            return parameters[0].ParameterType == networkBehaviour &&
                fastBufferReader != null && parameters[1].ParameterType == fastBufferReader &&
                rpcParams != null && parameters[2].ParameterType == rpcParams;
        }

        private static bool IsTargetRegistered(Type networkBehaviour, FieldInfo tableField, Type targetType, RpcTarget target)
        {
            var table = tableField.GetValue(null) as IDictionary;
            if (table == null) return false;

            // NGO 1.12 uses a shared RPC-id to receive-handler dictionary on
            // NetworkBehaviour. Do not assume a per-Type nested dictionary.
            foreach (uint id in target.HandlerIds)
                if (!ContainsRpcId(table, id)) return false;
            return true;
        }

        private static bool ContainsRpcId(IDictionary table, uint id)
        {
            if (table.Contains(id)) return true;
            foreach (DictionaryEntry entry in table)
            {
                if (entry.Value is IDictionary nested && ContainsRpcId(nested, id))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Rewrites only Rika's stale EnemyAI.TargetClosestPlayer(float,bool,float)
    /// call. It invokes a real targeting method exposed by the running game build;
    /// it never skips DoAIInterval.
    /// </summary>
    [HarmonyPatch]
    internal static class RikaFurudeV81TargetingPatch
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool _rewriteLogged;
        private static bool _failureLogged;

        private static Type FindRikaType() => AccessTools.TypeByName("Rika_Furude.Rika_FurudeAI");

        private static bool Prepare() => FindRikaType() != null;

        private static MethodBase TargetMethod()
        {
            var type = FindRikaType();
            return type == null ? null : AccessTools.Method(type, "DoAIInterval", Type.EmptyTypes);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var replacement = AccessTools.Method(typeof(RikaFurudeV81TargetingPatch), nameof(TargetClosestPlayerCompat));
            int replaced = 0;
            foreach (var instruction in instructions)
            {
                string operandName = instruction.operand == null ? string.Empty : instruction.operand.ToString();
                bool isOldTargetCall =
                    (instruction.operand is MethodInfo method && method.Name == "TargetClosestPlayer") ||
                    operandName.IndexOf("TargetClosestPlayer", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isOldTargetCall)
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    replaced++;
                }
                yield return instruction;
            }

            if (replaced > 0 && !_rewriteLogged)
            {
                _rewriteLogged = true;
                Plugin.Log.LogInfo("[Rika v81] Replaced " + replaced +
                    " obsolete TargetClosestPlayer call(s) with the runtime API bridge.");
            }
            else if (replaced == 0 && !_failureLogged)
            {
                _failureLogged = true;
                Plugin.Log.LogError("[Rika v81] Rika was found but DoAIInterval contained no TargetClosestPlayer call to rewrite. AI was not disabled.");
            }
        }

        private static bool TargetClosestPlayerCompat(object enemy, float range, bool requireLineOfSight, float viewWidth)
        {
            if (enemy == null) return false;

            var candidates = enemy.GetType().GetMethods(Flags)
                .Where(m => m.Name == "TargetClosestPlayer" || m.Name == "TargetClosestPlayerInAnyCase")
                .Where(m => m.ReturnType == typeof(bool) || m.ReturnType == typeof(void) ||
                    typeof(UnityEngine.Component).IsAssignableFrom(m.ReturnType))
                .OrderBy(m => m.Name == "TargetClosestPlayer" ? 0 : 1)
                .ThenBy(m => m.GetParameters().Length);

            foreach (var method in candidates)
            {
                if (!TryBuildArguments(method, range, requireLineOfSight, viewWidth, out var args))
                    continue;

                try
                {
                    var result = method.Invoke(enemy, args);
                    if (result is bool found) return found;
                    if (result is UnityEngine.Component target) return target != null;
                    return HasTargetPlayer(enemy);
                }
                catch (TargetInvocationException ex)
                {
                    LogBridgeFailure(ex.GetBaseException());
                }
                catch (Exception ex)
                {
                    LogBridgeFailure(ex);
                }
            }

            if (!_failureLogged)
            {
                _failureLogged = true;
                string available = string.Join(" | ", enemy.GetType().GetMethods(Flags)
                    .Where(m => m.Name.IndexOf("TargetClosest", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(m => m.ToString()).ToArray());
                Plugin.Log.LogError("[Rika v81] No compatible targeting method was callable. Available methods: " +
                    (string.IsNullOrEmpty(available) ? "<none>" : available) +
                    ". DoAIInterval remains enabled; Rika may not acquire a target until a matching game API is identified.");
            }
            return HasTargetPlayer(enemy);
        }

        private static bool TryBuildArguments(MethodInfo method, float range, bool requireLineOfSight, float viewWidth, out object[] args)
        {
            var parameters = method.GetParameters();
            args = new object[parameters.Length];
            int floatIndex = 0;

            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                var parameterType = parameter.ParameterType;
                string name = (parameter.Name ?? string.Empty).ToLowerInvariant();

                if (parameterType == typeof(float) || parameterType == typeof(double))
                {
                    double value;
                    if (name.Contains("view") || name.Contains("width") || floatIndex > 0)
                        value = viewWidth;
                    else
                        value = range;
                    args[i] = parameterType == typeof(float) ? (object)(float)value : value;
                    floatIndex++;
                }
                else if (parameterType == typeof(bool))
                {
                    args[i] = name.Contains("line") || name.Contains("sight") || name.Contains("los")
                        ? (object)requireLineOfSight
                        : (parameter.HasDefaultValue ? parameter.DefaultValue : false);
                }
                else if (parameterType == typeof(int))
                {
                    args[i] = name.Contains("range") ? (object)Math.Max(0, (int)range) :
                        (parameter.HasDefaultValue ? parameter.DefaultValue : 0);
                }
                else if (parameter.HasDefaultValue)
                {
                    args[i] = parameter.DefaultValue;
                }
                else
                {
                    args = null;
                    return false;
                }
            }
            return true;
        }

        private static bool HasTargetPlayer(object enemy)
        {
            for (var type = enemy.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField("targetPlayer", Flags);
                if (field != null) return field.GetValue(enemy) != null;
                var property = type.GetProperty("targetPlayer", Flags);
                if (property != null) return property.GetValue(enemy, null) != null;
            }
            return false;
        }

        private static void LogBridgeFailure(Exception exception)
        {
            if (_failureLogged) return;
            _failureLogged = true;
            Plugin.Log.LogError("[Rika v81] Targeting bridge invocation failed: " + exception);
        }
    }
}
