using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using System.Diagnostics;

namespace LethalStability
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.blackmeme.lethalstability";
        public const string PluginName = "Lethal Stability";
        public const string PluginVersion = "0.2.0";

        internal static Plugin Instance;
        internal static Harmony Harmony;
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> EnableDiagnostics;
        internal static ConfigEntry<bool> LogCompatibilityReport;
        internal static ConfigEntry<bool> EnableLongSessionMonitor;
        internal static ConfigEntry<int> LongSessionWarningMinutes;
        internal static ConfigEntry<bool> EnableRansomConfigSanitizer;
        internal static ConfigEntry<bool> EnableRoombaCompatibility;
        internal static ConfigEntry<bool> EnableSnowyLibNullGuard;
        internal static ConfigEntry<bool> EnableSonicRingRpcGuard;

        private readonly Stopwatch _uptime = Stopwatch.StartNew();
        private long _nextSnapshotSeconds = 300;
        private bool _warned;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            EnableDiagnostics = Config.Bind("General", "Enable diagnostics", true,
                "Record low-volume diagnostic information to help identify compatibility and long-session issues.");
            LogCompatibilityReport = Config.Bind("Diagnostics", "Log compatibility report", true,
                "Report whether known methods and mod assemblies are present. This does not change other mods.");
            EnableLongSessionMonitor = Config.Bind("Diagnostics", "Monitor long sessions", true,
                "Log periodic managed-memory and session-duration snapshots. No forced garbage collection is performed.");
            LongSessionWarningMinutes = Config.Bind("Diagnostics", "Long session warning minutes", 90,
                new ConfigDescription("Warn once after this many minutes in a session.", new AcceptableValueRange<int>(15, 720)));

            EnableRansomConfigSanitizer = Config.Bind("Compatibility", "Fix invalid Ransom / Scopophobia config keys", true,
                "Replaces invalid BepInEx config-key characters only when called by the affected config registration methods.");
            EnableRoombaCompatibility = Config.Bind("Compatibility", "Fix LethalThings Roomba targeting API", true,
                "Bridges the obsolete TargetClosestPlayer call used by the affected LethalThings Roomba build.");
            EnableSnowyLibNullGuard = Config.Bind("Compatibility", "Guard SnowyLib enemy targeting null errors", true,
                "Suppresses only NullReferenceException from SnowyLib.TargetClosestEnemy when called by SCP-999.");
            EnableSonicRingRpcGuard = Config.Bind("Compatibility", "Guard Sonic ring RPC on despawned items", true,
                "Prevents Sonic False Ring activation from sending a server RPC when its NetworkObject is no longer spawned.");

            PatchSettings.RansomConfigSanitizer = EnableRansomConfigSanitizer;
            PatchSettings.RoombaApiCompatibility = EnableRoombaCompatibility;
            PatchSettings.SnowyLibNullGuard = EnableSnowyLibNullGuard;
            PatchSettings.SonicRingRpcGuard = EnableSonicRingRpcGuard;

            Harmony = new Harmony(PluginGuid);
            try { Harmony.PatchAll(typeof(Plugin).Assembly); }
            catch (Exception ex) { Logger.LogError("Harmony patch initialisation failed: " + ex); }

            Logger.LogInfo(PluginName + " " + PluginVersion + " loaded.");
            Logger.LogInfo("[Compatibility] Ransom config sanitizer: " + EnableRansomConfigSanitizer.Value +
                "; Roomba API bridge: " + EnableRoombaCompatibility.Value +
                "; SnowyLib null guard: " + EnableSnowyLibNullGuard.Value +
                "; Sonic RPC guard: " + EnableSonicRingRpcGuard.Value);

            if (EnableDiagnostics.Value && LogCompatibilityReport.Value)
                CompatibilityReport.Write(Logger);
        }

        private void Update()
        {
            if (!EnableDiagnostics.Value || !EnableLongSessionMonitor.Value) return;
            var seconds = _uptime.Elapsed.TotalSeconds;
            if (seconds < _nextSnapshotSeconds) return;

            _nextSnapshotSeconds += 300;
            var managedMb = GC.GetTotalMemory(false) / (1024f * 1024f);
            Logger.LogInfo(string.Format("[Session] Uptime {0:F0} min; managed heap estimate {1:F1} MiB.",
                seconds / 60.0, managedMb));

            if (!_warned && seconds >= LongSessionWarningMinutes.Value * 60.0)
            {
                _warned = true;
                Logger.LogWarning("[Session] Long-session threshold reached. Snapshot only; no automatic cleanup was run.");
            }
        }

        private void OnDestroy()
        {
            try { Harmony?.UnpatchSelf(); }
            catch (Exception ex) { Logger.LogWarning("Unpatch cleanup failed: " + ex.Message); }
            if (Instance == this) Instance = null;
        }
    }
}
