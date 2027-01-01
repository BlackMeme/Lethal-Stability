using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;

namespace LethalStability
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.blackmeme.lethalstability";
        public const string PluginName = "Lethal Stability";
        public const string PluginVersion = "0.1.0";

        internal static Plugin Instance;
        internal static Harmony Harmony;
        internal static ConfigEntry<bool> EnableDiagnostics;
        internal static ConfigEntry<bool> LogCompatibilityReport;
        internal static ConfigEntry<bool> EnableLongSessionMonitor;
        internal static ConfigEntry<int> LongSessionWarningMinutes;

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
            try
            {
                Harmony.PatchAll(typeof(Plugin).Assembly);
            }
            catch (Exception ex)
            {
                Logger.LogError("Harmony patch initialisation failed: " + ex);
            }

            Logger.LogInfo(PluginName + " " + PluginVersion + " loaded.");
            if (LogCompatibilityReport.Value)
                CompatibilityReport.Write(Logger);
            if (EnableDiagnostics.Value && EnableLongSessionMonitor.Value)
                SessionMonitor.Start(Logger, LongSessionWarningMinutes.Value);
        }

        private void OnDestroy()
        {
            try { Harmony?.UnpatchSelf(); }
            catch (Exception ex) { Logger.LogWarning("Unpatch cleanup failed: " + ex.Message); }
            SessionMonitor.Stop();
            if (Instance == this) Instance = null;
        }
    }
}
