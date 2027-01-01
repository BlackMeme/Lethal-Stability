# Lethal Stability

An all-in-one, configurable compatibility and stability project for **Lethal Company v81**.

> Early development. This first commit establishes the BepInEx plugin, safe diagnostics, and CI build. It does **not** claim that the reported gameplay bugs are fixed yet.

## Why this project exists

The supplied log contained several high-volume errors:

- **Ransom config registration:** 37,427 invalid-config-character exceptions from `MyMonsterMod.RansomConfig.TryRegisterMoonDifficulties`.
- **LethalThings Roomba:** 16,202 missing-method exceptions for `EnemyAI.TargetClosestPlayer(single,bool,single)`, originating in `RoombaAI.Update`.
- **SCP-999 / SnowyLib:** 15,367 null-reference exceptions beginning in `SnowyLib.EnemyAIExtensions.TargetClosestEnemy`.
- **Sonic False Ring:** network RPC failures with a missing NetworkObjectId in the spawned-object lookup.

The random pickup failure and looping item-registration sound were reported separately and were not established by this log. They need runtime instrumentation and reproduction before a safe patch can be selected.

## Current implementation

- BepInEx 5 plugin entry point.
- Harmony initialisation with guarded error reporting.
- Read-only compatibility scan for the mods and methods implicated by the log.
- Low-frequency long-session monitor (five-minute snapshots).
- Managed-heap estimate and one-time configurable long-session warning.
- No forced garbage collection, blanket audio stopping, broad exception swallowing, or destructive item/network changes.

## Planned modules

1. Ransom invalid config-key compatibility guard.
2. LethalThings Roomba API compatibility.
3. SnowyLib / SCP-999 null-safe targeting.
4. Sonic ring network-object/RPC validation.
5. Pickup-state recovery with multiplayer-safe checks.
6. Item registration audio loop detection and targeted cleanup.
7. Mesh/render compatibility profiles for Lethal Sponge and HD Lethal Company.

Each module will have its own config switch. Mesh fixes are intentionally deferred until the stability baseline is in place.

## Build

The GitHub Actions workflow builds the plugin against the BepInEx 5 API. Copy the resulting `LethalStability.dll` into:

`BepInEx/plugins/LethalStability/`

This early build does not bundle third-party mods or game assemblies.
