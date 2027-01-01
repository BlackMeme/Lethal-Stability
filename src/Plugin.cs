using BepInEx;
using BepInEx.Configuration;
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
        internal static ConfigEntry<bool> EnableDiagnostics;
        internal static ConfigEntry<bool> LogCompatibilityReport;
        internal static ConfigEntry<bool> EnableLongSessionMonitor;
        internal static ConfigEntry<int> LongSessionWarningMinutes;\n        internal static ConfigEntry<bool> EnableRansomConfigSanitizer;\n        internal static ConfigEntry<bool> EnableRoombaCompatibility;\n        internal static ConfigEntry<bool> EnableSnowyLibNullGuard;\n        internal static ConfigEntry<bool> EnableSonicRingRpcGuard;

        private readonly Stopwatch _uptime = Stopwatch.StartNew();
        private long _nextSnapshotSeconds = 300;
        private bool _warned;

        private void Awake()
        {
            Instance = this;
            EnableDiagnostics = Config.Bind("General", "Enable diagnostics", true,
                "Record low-volume diagnostic information to help identify compatibility and long-session issues.");
            LogCompatibilityReport = Config.Bind("Diagnostics", "Log compatibility report", true,
                "Report whether known methods and mod assemblies are present. This does not change other mods.");
            EnableLongSessionMonitor = Config.Bind("Diagnostics", "Monitor long sessions", true,
                "Log periodic managed-memory and session-duration snapshots. No forced garbage collection is performed.");
            LongSessionWarningMinutes = Config.Bind("Diagnostics", "Long session warning minutes", 90,
                new ConfigDescription("Warn once after this many minutes in a session.", new AcceptableValueRange<int>(15, 720)));

            Harmony = new Harmony(PluginGuid);
            try { Harmony.PatchAll(typeof(Plugin).Assembly); }
            catch (Exception ex) { Logger.LogError("Harmony patch initialisation failed: " + ex); }

            Logger.LogInfo(PluginName + " " + PluginVersion + " loaded.");
            Logger.LogInfo("[Compatibility] Ransom config sanitizer: " + EnableRansomConfigSanitizer.Value +
                "; Roomba API bridge: " + EnableRoombaCompatibility.Value +
                "; SnowyLib null guard: " + EnableSnowyLibNullGuard.Value);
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
