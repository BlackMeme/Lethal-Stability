# Lethal Stability

An all-in-one, configurable compatibility and stability project for **Lethal Company v81**.

> Experimental compatibility build. The patches below are based on the supplied log and source inspection. They still require in-game multiplayer testing; no claim is made that the random pickup or looping-audio issues are fixed yet.

## Findings from the supplied log

- **Ransom config registration:** 37,427 invalid-config-character exceptions from `MyMonsterMod.RansomConfig.TryRegisterMoonDifficulties`.
- **LethalThings Roomba:** 16,202 missing-method exceptions for the obsolete `EnemyAI.TargetClosestPlayer(float,bool,float)` overload, originating in `RoombaAI`.
- **SCP-999 / SnowyLib:** 15,367 null-reference exceptions beginning in `SnowyLib.EnemyAIExtensions.TargetClosestEnemy`.
- **Sonic False Ring:** RPC failures caused by a NetworkObject ID missing from the spawned-object lookup.

The random pickup/hotbar failure and looping item-registration sound were reported separately and were not established by the supplied log. Their causes are not yet known, so this version does not forcibly reset inventories or stop arbitrary audio sources.

## Current experimental patches

Each patch has its own BepInEx configuration switch:

- **Ransom / Scopophobia config sanitizer:** replaces invalid config-key characters only when the BepInEx config definition is being created from the affected registration methods.
- **LethalThings Roomba API bridge:** rewrites the obsolete Roomba targeting call and forwards it to the current `TargetClosestPlayer` overload through a small reflection bridge.
- **SnowyLib / SCP-999 null guard:** suppresses only `NullReferenceException` thrown from `TargetClosestEnemy` when the stack belongs to SCP-999. SCP-999 retries on its next AI interval; other exceptions remain visible.
- **Sonic False Ring network guard:** prevents activation if the ring's NetworkObject is already despawned. This is a defensive check; it may not cover every stale-network-object race.

## Diagnostics

- Read-only compatibility scan for the affected mods and methods.
- Five-minute long-session snapshots and managed-heap estimate.
- No forced garbage collection, blanket audio stopping, or automatic inventory reset.

## Configuration

Settings are written to `BepInEx/config/com.blackmeme.lethalstability.cfg`.

LethalConfig 1.1.0 and newer automatically detects supported BepInEx ConfigEntries, so these boolean options should appear in its menu when LethalConfig is installed. LethalConfig is optional; it is not a hard dependency.

## Still under investigation

1. Random item pickup failure and hotbar/scroll lock after attempted recovery.
2. Item registration sound that can loop indefinitely after an item is returned to the ship.
3. Sonic RPC races not covered by the despawn-state check.
4. Mesh/render compatibility with Lethal Sponge and HD Lethal Company (intentionally deferred).

The pickup and audio fixes need targeted runtime diagnostics before enabling any automatic recovery. The mesh work remains deferred until the stability baseline is tested.

## Build and install

GitHub Actions builds `LethalStability.dll` as a release artifact. Install it in:

`BepInEx/plugins/LethalStability/`

Test in a copy of your profile first. Keep the compatibility switches available so each patch can be disabled independently if a modpack behaves worse.
