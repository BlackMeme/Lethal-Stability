using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace LethalStability
{
    // Temporary host-only diagnostic helper for testing TetoFumoMod's real item activation.
    // It finds the registered Teto scrap prefab and spawns that prefab; it does not emulate
    // the music action or call private Teto methods.
    internal static class TetoDebugSpawner
    {
        private static bool _reportedMissingItem;
        private static bool _reportedSpawnFailure;

        internal static void TrySpawn(KeyboardShortcut shortcut)
        {
            if (!shortcut.IsDown()) return;

            try
            {
                var networkManagerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                var singleton = networkManagerType?.GetProperty("Singleton", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                if (singleton == null)
                {
                    Plugin.Log.LogWarning("[Teto Debug] NetworkManager is not ready; cannot spawn the test plushie yet.");
                    return;
                }

                var isHost = networkManagerType.GetProperty("IsHost", BindingFlags.Instance | BindingFlags.Public)?.GetValue(singleton, null);
                if (!(isHost is bool host) || !host)
                {
                    Plugin.Log.LogWarning("[Teto Debug] Only the host can use the Teto test-spawn key.");
                    return;
                }

                var startType = AccessTools.TypeByName("StartOfRound");
                var start = GetStaticOrInstance(startType, null, "Instance");
                if (start == null)
                {
                    Plugin.Log.LogWarning("[Teto Debug] The round has not started yet.");
                    return;
                }

                // StartOfRound.allItemsList is an ItemsList wrapper; the actual
                // collection is its nested itemsList member.
                var allItems = GetMember(start, "allItemsList");
                var items = GetMember(allItems, "itemsList") as IEnumerable;
                if (items == null)
                    items = allItems as IEnumerable;

                if (items == null)
                {
                    Plugin.Log.LogWarning("[Teto Debug] Could not read StartOfRound.allItemsList.itemsList. The round may still be initializing.");
                    return;
                }

                GameObject prefab = null;
                string foundName = null;
                int tetoCandidates = 0;
                foreach (var item in items)
                {
                    if (item == null) continue;
                    var name = Convert.ToString(GetMember(item, "itemName"));
                    if (string.IsNullOrEmpty(name) ||
                        name.IndexOf("teto", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var candidatePrefab = GetMember(item, "spawnPrefab") as GameObject;
                    if (candidatePrefab == null) continue;
                    tetoCandidates++;
                    if (prefab == null)
                    {
                        prefab = candidatePrefab;
                        foundName = name;
                    }
                }

                if (tetoCandidates > 1)
                    Plugin.Log.LogInfo("[Teto Debug] Found " + tetoCandidates + " registered Teto items; using '" + foundName + "'. Item selection will be added to the future debug menu.");

                if (prefab == null)
                {
                    if (!_reportedMissingItem)
                    {
                        _reportedMissingItem = true;
                        Plugin.Log.LogWarning("[Teto Debug] No registered Teto Fumo item prefab was found. Check that TetoFumoMod is installed and loaded.");
                    }
                    return;
                }

                var localPlayer = GetMember(start, "localPlayerController") as Component;
                if (localPlayer == null)
                {
                    Plugin.Log.LogWarning("[Teto Debug] Local player is not available yet.");
                    return;
                }

                var position = localPlayer.transform.position + localPlayer.transform.forward * 1.4f + Vector3.up * 0.35f;
                var instance = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
                var networkObjectType = AccessTools.TypeByName("Unity.Netcode.NetworkObject");
                var networkObject = networkObjectType == null ? null : instance.GetComponent(networkObjectType);
                if (networkObject == null)
                {
                    UnityEngine.Object.Destroy(instance);
                    Plugin.Log.LogWarning("[Teto Debug] The Teto prefab has no NetworkObject; destroyed the local test instance to avoid an unsynchronized item.");
                    return;
                }

                // In current Netcode builds Spawn has a bool destroyWithScene parameter
                // (optional in C#, but still present in reflection metadata).
                var spawn = networkObjectType.GetMethod("Spawn", BindingFlags.Instance | BindingFlags.Public,
                    null, new[] { typeof(bool) }, null);
                if (spawn == null)
                {
                    UnityEngine.Object.Destroy(instance);
                    Plugin.Log.LogWarning("[Teto Debug] NetworkObject.Spawn(bool) was not found; test instance was discarded.");
                    return;
                }

                spawn.Invoke(networkObject, new object[] { false });
                Plugin.Log.LogInfo("[Teto Debug] Spawned registered item '" + foundName + "' in front of the host. Pick it up and left-click to test its music.");
            }
            catch (Exception ex)
            {
                if (!_reportedSpawnFailure)
                {
                    _reportedSpawnFailure = true;
                    Plugin.Log.LogError("[Teto Debug] Test spawn failed: " + ex.GetBaseException());
                }
            }
        }

        private static object GetStaticOrInstance(Type type, object instance, string name)
        {
            if (type == null) return null;
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
            if (property != null) return property.GetValue(instance, null);
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance);
            return field?.GetValue(instance);
        }

        private static object GetMember(object instance, string name)
        {
            if (instance == null) return null;
            var type = instance.GetType();
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null) return property.GetValue(instance, null);
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return field?.GetValue(instance);
        }
    }
}
