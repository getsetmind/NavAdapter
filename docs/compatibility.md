# Navigation compatibility

The 0.4 standalone tests used Dalamud API 15, Navex 1.0.1.0 and Lifestream 2.6.0.13. The reference vnavmesh development build was 1.2.3.3. All calls below use the `vnavmesh.` prefix.

| Group | Standalone calls |
| --- | --- |
| Nav | IsReady, BuildProgress, Reload, Rebuild, Pathfind, PathfindWithTolerance, PathfindCancelable, PathfindCancelAll, PathfindInProgress, PathfindNumQueued |
| Query.Mesh | NearestPoint, NearestPointReachable, PointOnFloor, FlagToPoint |
| SimpleMove | PathfindAndMoveTo, PathfindAndMoveCloseTo, PathfindInProgress |
| Path | MoveTo, Stop, IsRunning, NumWaypoints, ListWaypoints, GetMovementAllowed, SetMovementAllowed, GetTolerance, SetTolerance |

Use the framework thread for synchronous calls. Standalone path queries also accept requests from worker threads. Route failures fault the task. Canceled tasks stay canceled. Move acceptance does not guarantee arrival.

Path.MoveTo replans each segment. PointOnFloor approximates a floor using nearest-point searches and may differ on stacked terrain. Camera, bitmap export, auto-load, window and DTR settings are unavailable. Explicit plugin presence checks still see the real plugin list.

## Routing engines

With vnavmesh present, NavAdapter wraps 10 operations when needed. These are Nav.IsReady, the three Nav.Pathfind variants, Nav.PathfindCancelAll, the three SimpleMove operations, Path.IsRunning and Path.Stop. Other calls stay with their original provider. A plugin that receives waypoints and moves the character itself only changes its path source.

| Engine | Path query | Movement |
| --- | --- | --- |
| vnavmesh | Saved original handlers | Saved original SimpleMove |
| [Navex](https://github.com/AtmoOmen/Navex) | Plan.Create, GetInfo and Release | Move.To with a plan ID |
| [MappingTheRealm](https://github.com/PunishXIV/MappingTheRealm) (MTR) | CalculatePath or its own compatibility handler | MoveTo or local PathToArea, or its compatibility handler |
| [NavReborn](https://github.com/FFXIV-CombatReborn/NavReborn) | Pathfind.ComputeCancelable or ComputeInRange | Move.To or ToInRange |
| [Ariadne](https://github.com/ofnature/Ariadne) | Nav.Pathfind or PathfindWithTolerance | SimpleMove |

Ariadne needs its Mnemosyne service. Disable UseAetherytes before sending direct moves and disable PreferFlying for ground moves. NavAdapter rejects a direct move if these settings could change the requested trip. When the engine has no cancellation parameter, NavAdapter can cancel the caller's wait while the original computation finishes. NavReborn needs volume data for flight.

When vnavmesh is unloaded, MTR can provide the legacy calls with `/mtr vnavipc on`. Use `/navadapter mtr` and `/navadapter set DalamudMCP navex` for that combination. Disable Ariadne's EnableVnavCompat and VnavCompatTakeover when MTR is providing these calls. The adapter can also use Ariadne as the sole legacy provider. Avoid running another bridge that continually overwrites the same handlers.

When no engine owns the vnavmesh calls, `/navadapter standalone on` uses Navex for all 26 standalone operations and allows direct path and SimpleMove routing to loaded engines. Navex still handles waypoint lists, map geometry, pause and tolerance controls in this mode. With standalone disabled, an explicit NavReborn or Ariadne selection can supply only the ten core operations when vnavmesh and MTR are absent.

In normal routing, unavailable engines may fall back to the current host. A move already accepted is never retried on another engine. [Benchmarks](benchmark.md) always request a specific engine and skip fallback. They compare engine calls and exclude the extra retry, landing and travel policies of replacement bridges.

## Commands

Select a default with `/navadapter <engine>` or override one caller with `/navadapter set <InternalName> <engine>`. Supported values are `vnavmesh`, `navex`, `mtr`, `navreborn` and `ariadne`.

- `/navadapter` opens the routing panel. Use `/navadapter diagnostics` for counts and timings.
- `/navadapter standalone on` enables compatibility when only Navex is loaded.
- `/navadapter set <InternalName> navex [auto|ground|flight|hybrid] [mount]` sets a caller preference. Mode and auto-mount apply only to SimpleMove. Ground mode excludes auto-mount.
- `/navadapter set <InternalName> default` removes the override.
- `/navadapter off` clears overrides and disables standalone mode. Existing moves retain stop handling while draining.

## Validation

The 0.4 standalone live tests covered ground travel, cancellation, waypoint pause and resume, Lifestream Navmesh to point and map building between New and Old Gridania. Flight and underwater travel have only been tested with both engines loaded.

The 0.5 routing and benchmark checks use simulated engine endpoints with isolated Dalamud channels. Live checks of the five-engine setup are pending.
