using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace LethalStability
{
    // Host-only diagnostic spawner for the Rika Furude custom enemy.
    // Uses the game's RoundManager spawn pipeline so Netcode initialization is preserved.
    internal static class RikaDebugSpawner
    {
        private static bool _reportedMissing;
        private static bool _reportedFailure;
        private static bool _alreadySpawned;
        private static bool _reportedDuplicate;

        internal static void TrySpawn(KeyboardShortcut shortcut)
        {
            if (!shortcut.IsDown()) return;
            if (_alreadySpawned)
            {
                if (!_reportedDuplicate)
                {
                    _reportedDuplicate = true;
                    Plugin.Log.LogWarning("[Rika Debug] One Rika test instance has already been spawned this session. Ignoring further F8 presses to prevent duplicate AI/RPC load.");
                }
                return;
            }

            try
            {
                var managerType = AccessTools.TypeByName("Unity.Netcode.NetworkManager");
                var manager = managerType?.GetProperty("Singleton", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                if (manager == null)
                {
                    Plugin.Log.LogWarning("[Rika Debug] NetworkManager is not ready.");
                    return;
                }

                bool isHost = (bool)(managerType.GetProperty("IsHost")?.GetValue(manager, null) ?? false);
                if (!isHost)
                {
                    Plugin.Log.LogWarning("[Rika Debug] F8 is host-only; ask the lobby host to use it.");
                    return;
                }

                var roundManagerType = AccessTools.TypeByName("RoundManager");
                var roundManager = roundManagerType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null)
                    ?? roundManagerType?.GetField("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (roundManager == null)
                {
                    Plugin.Log.LogWarning("[Rika Debug] RoundManager is not ready. Start a round first.");
                    return;
                }

                var enemyType = AccessTools.TypeByName("EnemyType");
                if (enemyType == null) throw new InvalidOperationException("EnemyType was not found.");

                var candidates = Resources.FindObjectsOfTypeAll(enemyType);
                object selected = null;
                string selectedName = null;
                foreach (var candidate in candidates)
                {
                    string name = candidate.name ?? "";
                    var prefab = enemyType.GetField("enemyPrefab", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(candidate) as GameObject;
                    string prefabName = prefab != null ? prefab.name : "";
                    if (name.IndexOf("rika", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        prefabName.IndexOf("rika", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (prefab == null) continue;
                        selected = candidate;
                        selectedName = name + (prefabName.Length > 0 ? " / " + prefabName : "");
                        break;
                    }
                }

                if (selected == null)
                {
                    if (!_reportedMissing)
                    {
                        _reportedMissing = true;
                        Plugin.Log.LogWarning("[Rika Debug] No loaded EnemyType with an Rika-named prefab was found. The Rika mod may not have registered its enemy asset yet.");
                    }
                    return;
                }

                var spawnMethod = roundManagerType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "SpawnEnemyGameObject" &&
                        m.GetParameters().Length == 4 &&
                        m.GetParameters()[0].ParameterType == typeof(Vector3) &&
                        m.GetParameters()[1].ParameterType == typeof(float) &&
                        m.GetParameters()[2].ParameterType == typeof(int) &&
                        m.GetParameters()[3].ParameterType == enemyType);
                if (spawnMethod == null)
                    throw new MissingMethodException("RoundManager.SpawnEnemyGameObject(Vector3, float, int, EnemyType) was not found.");

                var startType = AccessTools.TypeByName("StartOfRound");
                var start = startType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null)
                    ?? startType?.GetField("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var player = startType?.GetField("localPlayerController", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(start) as Component;
                if (player == null)
                    throw new InvalidOperationException("Local player controller is not available.");

                Vector3 position = player.transform.position + player.transform.forward * 5f;
                object spawned = spawnMethod.Invoke(roundManager, new object[] { position, player.transform.eulerAngles.y, -1, selected });
                if (spawned == null)
                    throw new InvalidOperationException("RoundManager returned no spawned enemy instance.");

                _alreadySpawned = true;
                Plugin.Log.LogInfo("[Rika Debug] Spawned one test instance through RoundManager for '" + selectedName + "'. Further F8 presses are disabled until the game restarts.");
            }
            catch (Exception ex)
            {
                if (!_reportedFailure)
                {
                    _reportedFailure = true;
                    Plugin.Log.LogError("[Rika Debug] Spawn failed: " + ex.GetBaseException());
                }
            }
        }
    }
}