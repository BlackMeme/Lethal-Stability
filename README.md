# Lethal Stability

An all-in-one, configurable compatibility and stability project for **Lethal Company v81**.

> Experimental compatibility build. The patches are based on the supplied logs and require in-game testing. No claim is made that every compatibility issue is resolved.

## Findings from the supplied logs

- **Ransom config registration:** the earlier invalid-config-character spam no longer appeared in the latest test.
- **Lethal Stability 0.2.0 Harmony startup:** the Roomba transpiler caused a patch-initialisation failure. Version 0.3.0 installs patches independently so one optional mod patch cannot abort installation of the others.
- **SCP-999 / SnowyLib:** repeated null-reference errors from `SnowyLib.EnemyAIExtensions.TargetClosestEnemy`.
- **Red Locust Bees:** repeated null-reference errors from `RedLocustBees.IsHiveMissing`.
- **TetoFumoMod:** repeated music start/stop messages and Unity null AudioClip warnings; not every null AudioClip warning is necessarily from Teto.
- **Vile Vending Machine:** interior/vent spawn behavior needs a targeted spawn-stage patch.
- **Koyuki:** two distinct mods are involved: `4902-Koyuki 1.3.3` (fish retexture/client-side scrap) and `jaymoh-KoyukiScrap 1.1.0` (separate scrap item).

The random pickup/hotbar failure and looping item-registration sound remain under investigation. No blanket inventory reset or global audio shutdown is used.

## Version 0.3.0 changes

- **Independent Harmony patch installation:** each compatibility patch is applied separately with its own exception handling. A failure in the Roomba patch no longer prevents SnowyLib or Sonic patches from being attempted.
- **Deferred optional-mod detection:** Roomba, SnowyLib and Sonic patches are installed on the first Unity Update, after the BepInEx plugin Awake loading chain has completed.
- **Ransom config sanitizer optimization:** checks for invalid characters before creating a stack trace, avoiding stack-trace overhead for normal config keys.
- **FPS overlay:** optional top-left overlay with FPS, average/max frame time, recent stutter count, managed heap estimate and GC collection counts.
- **Performance snapshots:** five-minute low-volume snapshots include FPS/frame-time and GC counters. No forced garbage collection is performed.

## Current compatibility switches

Settings are written to `BepInEx/config/com.blackmeme.lethalstability.cfg`.

- Ransom / Scopophobia invalid config-key sanitizer.
- LethalThings Roomba targeting API bridge (experimental).
- SnowyLib / SCP-999 null guard.
- Sonic False Ring despawned NetworkObject guard.
- Performance diagnostics.
- FPS overlay.
- Frame spike threshold.

LethalConfig is optional. Supported BepInEx ConfigEntries can be exposed by LethalConfig when installed.

## Known limitations / next work

1. The Roomba transpiler remains experimental. If its target IL is incompatible, only that patch should fail; other patches should still install.
2. SCP-999 and Red Locust Bees errors need root-cause guards, not just log suppression.
3. Add SCP-999 ship/interior/exterior transition control.
4. Prevent Vile Vending Machine interior spawns while preserving exterior spawns.
5. Investigate TetoFumoMod activation/audio handling.
6. Investigate Koyuki mesh/render behavior with each mod tested separately.
7. Random item pickup/hotbar lock and item-registration audio loop.
8. DevilDeal interaction issue after the user supplies the exact reproduction and logs.

## Koyuki test distinction

- `4902-Koyuki 1.3.3`: separate mod that replaces a percentage of fish with Koyuki.
- `jaymoh-KoyukiScrap 1.1.0`: separate mod that adds Koyuki as scrap and adds pickup/drop/use sounds.

For visual isolation, test with jaymoh's KoyukiScrap disabled first, then re-enable it and compare. Do not remove either mod permanently.

## Build and install

GitHub Actions builds `LethalStability.dll` as a release artifact. Install it in:

`BepInEx/plugins/LethalStability/`

Test in a copy of your profile first. Keep the compatibility switches available so each patch can be disabled independently if a modpack behaves worse.


## Version 0.4.0 development changes

- Added an optional, narrowly scoped Red Locust Bees guard for NullReferenceException instances whose stack trace identifies `IsHiveMissing` during `DoAIInterval`. This is exception containment to prevent repeated AI error spam; it does not yet prove or repair the underlying hive state.
- The FPS overlay now draws a cached one-second performance snapshot rather than formatting strings and querying managed memory on every GUI event.
- DevilDeal's reported interaction failure is tracked for a later pass: its `Dealer.HandleInteractionForPlayerServerRpc(Int32)` fails in Unity Netcode because a numeric key is absent from the spawned-object dictionary. This points to a network identity/state mismatch, not necessarily a broken E-key input binding. The patch is deferred until the higher-priority AI exception work is tested.
