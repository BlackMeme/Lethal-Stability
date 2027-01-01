using BepInEx.Logging;
using System;
using System.Collections;
using UnityEngine;

namespace LethalStability
{
    internal sealed class SessionMonitor : MonoBehaviour
    {
        private static SessionMonitor _instance;
        private static ManualLogSource _log;
        private static float _startedAt;
        private static int _warningMinutes;
        private static bool _warned;

        internal static void Start(ManualLogSource log, int warningMinutes)
        {
            if (_instance != null) return;
            var host = new GameObject("LethalStability.SessionMonitor");
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<SessionMonitor>();
            _log = log;
            _startedAt = Time.realtimeSinceStartup;
            _warningMinutes = warningMinutes;
            _warned = false;
            _instance.StartCoroutine(_instance.Sample());
        }

        internal static void Stop()
        {
            if (_instance == null) return;
            Destroy(_instance.gameObject);
            _instance = null;
        }

        private IEnumerator Sample()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(300f);
                var minutes = (Time.realtimeSinceStartup - _startedAt) / 60f;
                var managedMb = GC.GetTotalMemory(false) / (1024f * 1024f);
                _log?.LogInfo(string.Format("[Session] Uptime {0:F0} min; managed heap estimate {1:F1} MiB.",
                    minutes, managedMb));

                if (!_warned && minutes >= _warningMinutes)
                {
                    _warned = true;
                    _log?.LogWarning("[Session] Long-session threshold reached. Snapshot only; no automatic cleanup was run.");
                }
            }
        }
    }
}
