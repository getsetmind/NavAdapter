# Navigation compatibility

Tested with Dalamud API 15, Navex 1.0.1.0 and Lifestream 2.6.0.13. The reference vnavmesh development build was 1.2.3.3. All calls below use the `vnavmesh.` prefix.

| Group | Standalone calls |
| --- | --- |
| Nav | IsReady, BuildProgress, Reload, Rebuild, Pathfind, PathfindWithTolerance, PathfindCancelable, PathfindCancelAll, PathfindInProgress, PathfindNumQueued |
| Query.Mesh | NearestPoint, NearestPointReachable, PointOnFloor, FlagToPoint |
| SimpleMove | PathfindAndMoveTo, PathfindAndMoveCloseTo, PathfindInProgress |
| Path | MoveTo, Stop, IsRunning, NumWaypoints, ListWaypoints, GetMovementAllowed, SetMovementAllowed, GetTolerance, SetTolerance |

Use the framework thread for synchronous calls. Standalone path queries also accept requests from worker threads. Route failures fault the task. Canceled tasks stay canceled. Move acceptance does not guarantee arrival.

Path.MoveTo replans each segment. PointOnFloor approximates a floor using nearest-point searches and may differ on stacked terrain. Camera, bitmap export, auto-load, window and DTR settings are unavailable. Explicit plugin presence checks still see the real plugin list.

In dual mode the adapter wraps three path queries, three SimpleMove calls, Path.IsRunning, Path.Stop and Nav.PathfindCancelAll. The remaining calls use vnavmesh. A rejected Navex request can fall back to vnavmesh. Once a move has been accepted, it is never retried with another engine.

## Commands

- `/navadapter` opens the routing panel. Use `/navadapter diagnostics` for counts and timings.
- `/navadapter standalone on` enables compatibility when only Navex is loaded.
- `/navadapter set <InternalName> navex [auto|ground|flight|hybrid] [mount]` sets a caller preference. Mode and auto-mount apply only to SimpleMove. Ground mode excludes auto-mount.
- `/navadapter set <InternalName> default` removes the override.
- `/navadapter off` clears overrides and disables standalone mode. Existing moves retain stop handling while draining.

## Validation

Standalone live tests covered ground travel, cancellation, waypoint pause and resume, Lifestream Navmesh to point and map building between New and Old Gridania. Flight and underwater travel have only been tested with both engines loaded.
