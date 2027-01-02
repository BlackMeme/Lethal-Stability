using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using System.Diagnostics;
using UnityEngine;

namespace LethalStability
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.blackmeme.lethalstability";
        public const string PluginName = "Lethal Stability";
        public const string PluginVersion = "0.6.3";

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
        internal static ConfigEntry<bool> EnableRedLocustNullGuard;
        internal static ConfigEntry<bool> EnablePerformanceDiagnostics;
        internal static ConfigEntry<bool> ShowFpsOverlay;
        internal static ConfigEntry<int> FrameSpikeThresholdMs;
        internal static ConfigEntry<KeyboardShortcut> SpawnRikaDebugShortcut;
        internal static ConfigEntry<KeyboardShortcut> ToggleFpsOverlayShortcut;

        private readonly Stopwatch _uptime = Stopwatch.StartNew();
        private long _nextSnapshotSeconds = 300;
        private bool _warned;
        private bool _optionalPatchesAttempted;
        private float _sampleElapsed;
        private float _sampleFrameTimeTotal;
        private float _sampleFrameTimeMax;
        private int _sampleFrames;
        private int _sampleSpikes;
        private float _fps;
        private float _frameTimeMs;
        private float _maxFrameTimeMs;
        private int _spikesLastSample;
        private int _gc0;
        private int _gc1;
        private int _gc2;
        private string _overlayText = "LETHAL STABILITY\nCollecting performance data...";
        private GUIStyle _overlayStyle;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            EnableDiagnostics = Config.Bind("General", "Enable diagnostics", true,
                "Record low-volume diagnostic information to help identify compatibility and long-session issues.");
            LogCompatibilityReport = Config.Bind("Diagnostics", "Log compatibility report", true,
                "Report whether known methods and mod assemblies are present.");
            EnableLongSessionMonitor = Config.Bind("Diagnostics", "Monitor long sessions", true,
                "Log periodic managed-memory and session-duration snapshots. No forced garbage collection is performed.");
            LongSessionWarningMinutes = Config.Bind("Diagnostics", "Long session warning minutes", 90,
                new ConfigDescription("Warn once after this many minutes in a session.", new AcceptableValueRange<int>(15, 720)));

            EnableRansomConfigSanitizer = Config.Bind("Compatibility", "Fix invalid Ransom / Scopophobia config keys", true,
                "Replaces invalid BepInEx config-key characters only when called by the affected config registration methods.");
            EnableRoombaCompatibility = Config.Bind("Compatibility", "Fix LethalThings Roomba targeting API", false,
                "Experimental bridge for the obsolete TargetClosestPlayer call used by the affected LethalThings Roomba build.");
            EnableSnowyLibNullGuard = Config.Bind("Compatibility", "Guard SnowyLib enemy targeting null errors", true,
                "Suppresses only NullReferenceException from SnowyLib.TargetClosestEnemy when called by SCP-999.");
            EnableSonicRingRpcGuard = Config.Bind("Compatibility", "Guard Sonic ring RPC on despawned items", true,
                "Prevents Sonic False Ring activation from sending a server RPC when its NetworkObject is no longer spawned.");
            EnableRedLocustNullGuard = Config.Bind("Compatibility", "Guard Red Locust Bees hive null errors", true,
                "Contains only NullReferenceException instances originating from RedLocustBees.IsHiveMissing during its AI interval.");

            EnablePerformanceDiagnostics = Config.Bind("Performance", "Enable performance diagnostics", true,
                "Collect low-overhead frame-time, stutter, managed-memory and GC counters.");
            ShowFpsOverlay = Config.Bind("Performance", "Show FPS overlay", false,
                "Display a small FPS and performance overlay in the top-left corner. Disable to hide it.");
            var overlayDefaultMigration = Config.Bind("Performance", "Hidden by default migration", false,
                "Internal one-time migration so older configurations start with the overlay hidden.");
            if (!overlayDefaultMigration.Value)
            {
                ShowFpsOverlay.Value = false;
                overlayDefaultMigration.Value = true;
                Config.Save();
            }
            ToggleFpsOverlayShortcut = Config.Bind("Performance", "Toggle FPS overlay shortcut",
                new KeyboardShortcut(KeyCode.F9),
                "Press this key in-game to show or hide the performance overlay. The setting is saved.");
            FrameSpikeThresholdMs = Config.Bind("Performance", "Frame spike threshold (ms)", 50,
                new ConfigDescription("Count frames slower than this threshold as stutters.", new AcceptableValueRange<int>(16, 250)));
            SpawnRikaDebugShortcut = Config.Bind("Debug", "Spawn Rika test enemy", new KeyboardShortcut(KeyCode.F8),
                "Host-only diagnostic key. Attempts to spawn the registered Rika Furude enemy prefab near the host.");

            PatchSettings.RansomConfigSanitizer = EnableRansomConfigSanitizer;
            PatchSettings.RoombaApiCompatibility = EnableRoombaCompatibility;
            PatchSettings.SnowyLibNullGuard = EnableSnowyLibNullGuard;
            PatchSettings.SonicRingRpcGuard = EnableSonicRingRpcGuard;

            Harmony = new Harmony(PluginGuid);

            // Install the config constructor guard immediately; Ransom may register its
            // invalid keys during its own Awake. Keep it isolated from optional mod patches.
            InstallPatch(typeof(InvalidConfigDefinitionPatch), "Ransom config sanitizer");

            Logger.LogInfo(PluginName + " " + PluginVersion + " loaded.");
            Logger.LogInfo("[Compatibility] Optional mod patches will be installed after plugin loading, independently.");
            Logger.LogInfo("[Performance] Diagnostics: " + EnablePerformanceDiagnostics.Value +
                "; FPS overlay: " + ShowFpsOverlay.Value +
                "; frame spike threshold: " + FrameSpikeThresholdMs.Value + " ms.");

            if (EnableDiagnostics.Value && LogCompatibilityReport.Value)
                CompatibilityReport.Write(Logger);
        }

        private void Update()
        {
            if (SpawnRikaDebugShortcut != null)
                RikaDebugSpawner.TrySpawn(SpawnRikaDebugShortcut.Value);
            if (ToggleFpsOverlayShortcut != null && ToggleFpsOverlayShortcut.Value.IsDown())
            {
                ShowFpsOverlay.Value = !ShowFpsOverlay.Value;
                Config.Save();
                Logger.LogInfo("[Performance] FPS overlay " + (ShowFpsOverlay.Value ? "enabled" : "disabled") + ".");
            }
            // BepInEx loads plugins sequentially during startup. The first Update runs
            // after the plugin Awake chain, so optional dependencies can be detected.
            if (!_optionalPatchesAttempted)
            {
                _optionalPatchesAttempted = true;
                InstallPatch(typeof(RoombaTargetClosestPlayerPatch), "LethalThings Roomba API bridge");
                InstallPatch(typeof(SnowyLibTargetNullGuardPatch), "SnowyLib / SCP-999 null guard");
                InstallPatch(typeof(Scp999AiNullGuardPatch), "SCP-999 AI interval targeting guard");
                // Do not install the previous Sonic RPC guards: testing showed that
                // they did not repair the mod and could interfere with activation.
                InstallPatch(typeof(RikaFurudeTargetingCompatibilityPatch), "Rika Furude targeting API bridge");
                InstallPatch(typeof(RikaFurudeAnimationRpcGuardPatch), "Rika Furude animation RPC guard");
                InstallPatch(typeof(SonicFalseRingRpcBoundaryGuardPatch), "Sonic False Ring network-registration guard");
                InstallPatch(typeof(DevilDealEnsureDealerSpawnedPatch), "DevilDeal Dealer network-spawn repair");
                // The previous Dealer interaction guard could block valid interactions
                // without repairing the underlying RPC. Leave the mod's interaction untouched.
                PatchSettings.RedLocustNullGuard = EnableRedLocustNullGuard;
                InstallPatch(typeof(RedLocustBeesNullGuardPatch), "Red Locust Bees hive null guard");
            }

            if (EnableDiagnostics.Value && EnablePerformanceDiagnostics.Value)
                SamplePerformance();

            if (!EnableDiagnostics.Value || !EnableLongSessionMonitor.Value) return;
            var seconds = _uptime.Elapsed.TotalSeconds;
            if (seconds < _nextSnapshotSeconds) return;

            _nextSnapshotSeconds += 300;
            var managedMb = GC.GetTotalMemory(false) / (1024f * 1024f);
            Logger.LogInfo(string.Format("[Session] Uptime {0:F0} min; managed heap {1:F1} MiB; FPS {2:F1}; frame {3:F1} ms; max frame {4:F1} ms; stutters in last sample {5}; GC {6}/{7}/{8}.",
                seconds / 60.0, managedMb, _fps, _frameTimeMs, _maxFrameTimeMs, _spikesLastSample, _gc0, _gc1, _gc2));

            if (!_warned && seconds >= LongSessionWarningMinutes.Value * 60.0)
            {
                _warned = true;
                Logger.LogWarning("[Session] Long-session threshold reached. Snapshot only; no automatic cleanup was run.");
            }
        }

        private void ReportSonicModVersion()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var name = assembly.GetName();
                if (name.Name != "GottaGoLethal") continue;
                Logger.LogWarning("[Compatibility] Detected GottaGoLethal " + name.Version +
                    ". Your latest log shows 1.0.0; upstream changelog says 1.0.3 fixes the ring network-spawn issue. Update Jehlou-GottaGoLethal to 1.0.3 or newer.");
                return;
            }
        }

        private void InstallPatch(Type patchType, string label)
        {
            try
            {
                var patched = Harmony.CreateClassProcessor(patchType).Patch();
                int count = 0;
                if (patched != null)
                    foreach (var method in patched) count++;
                Logger.LogInfo("[Harmony] " + label + ": completed (" + count + " patch method(s)).");
            }
            catch (Exception ex)
            {
                Logger.LogError("[Harmony] " + label + " failed independently; other patches remain active. " + ex);
            }
        }

        private void SamplePerformance()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f || float.IsNaN(dt) || float.IsInfinity(dt)) return;

            float ms = dt * 1000f;
            _sampleFrameTimeTotal += ms;
            if (ms > _sampleFrameTimeMax) _sampleFrameTimeMax = ms;
            _sampleFrames++;
            if (ms >= FrameSpikeThresholdMs.Value) _sampleSpikes++;
            _sampleElapsed += dt;

            if (_sampleElapsed < 1f) return;
            _fps = _sampleFrames / _sampleElapsed;
            _frameTimeMs = _sampleFrames > 0 ? _sampleFrameTimeTotal / _sampleFrames : 0f;
            _maxFrameTimeMs = _sampleFrameTimeMax;
            _spikesLastSample = _sampleSpikes;
            _gc0 = GC.CollectionCount(0);
            _gc1 = GC.CollectionCount(1);
            _gc2 = GC.CollectionCount(2);
            float heap = GC.GetTotalMemory(false) / (1024f * 1024f);
            _overlayText = string.Format("LETHAL STABILITY\nFPS: {0:F0}   Frame: {1:F1} ms\nMax frame: {2:F1} ms   Stutters/s: {3}\nManaged heap: {4:F0} MiB\nGC: {5}/{6}/{7}",
                _fps, _frameTimeMs, _maxFrameTimeMs, _spikesLastSample, heap, _gc0, _gc1, _gc2);

            _sampleElapsed = 0f;
            _sampleFrameTimeTotal = 0f;
            _sampleFrameTimeMax = 0f;
            _sampleFrames = 0;
            _sampleSpikes = 0;
        }

        private void OnGUI()
        {
            if (!ShowFpsOverlay.Value || !EnableDiagnostics.Value || !EnablePerformanceDiagnostics.Value)
                return;
            if (_overlayStyle == null)
            {
                _overlayStyle = new GUIStyle(GUI.skin.box)
                {
                    alignment = TextAnchor.UpperLeft,
                    fontSize = 13,
                    richText = false,
                    padding = new RectOffset(9, 9, 6, 6)
                };
                _overlayStyle.normal.textColor = Color.white;
            }

            GUI.Box(new Rect(12f, 12f, 235f, 104f), _overlayText, _overlayStyle);
        }

        private void OnDestroy()
        {
            try { Harmony?.UnpatchSelf(); }
            catch (Exception ex) { Logger.LogWarning("Unpatch cleanup failed: " + ex.Message); }
            if (Instance == this) Instance = null;
        }
    }
}