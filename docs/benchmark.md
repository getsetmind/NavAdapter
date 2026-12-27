# Compare navigation engines

Enable the engines you want to compare. Stop other automatic movement before measuring. Keep the same area and movement mode. Use the original vnavmesh when measuring it. A bridge that replaces vnavmesh can otherwise make two names refer to the same engine. Leave Ariadne's `VnavCompatTakeover` off. Its `AutoSeed` option can populate the vnavmesh cache, so turn it off before comparing independent readiness times. NavAdapter never clears caches or changes other plugins' preferences.

Open **Compare** with `/navadapter bench ui`. The panel only requests paths or monitors readiness. Real movement always requires an explicit command.

## Compare paths without moving

1. At the destination, select **Mark goal** or run `/navadapter bench mark`.
2. Return to the start and choose **Ground** or **Flight**. The equivalent chat command for ten ground rounds is `/navadapter bench ground mark 10`.
3. See the results in the panel or with `/navadapter bench results`. Stop an active run with `/navadapter bench stop`.

For scripted runs use `/navadapter bench ground [fromX fromY fromZ] X Y Z [rounds]`. Replace `ground` with `flight` to request flying. Use world coordinates with Y as height. An omitted origin is captured once. The command defaults to five measured rounds and the panel starts at ten. Use 1 to 50 rounds. Multiples of five give each engine an equal number of turns in every position.

Each engine gets one warmup in round 0. The next round starts one engine later, and requests run one at a time. Every engine receives the same origin, destination and flight flag with no extra tolerance. The adapter skips its normal fallback and caller overrides. An unavailable engine stays in the file as `missing` or `not_ready`. A conflicting routed query, movement request, area transition or provider change interrupts the run.

Time starts at dispatch and ends when a frame observes the result. Times include IPC and waiting for frames, so keep the frame rate stable. Each request times out after 30 seconds. The endpoint must be within one yalm of the target in 3D. A path ending farther away is `short`. A valid path does not prove the character can follow it. Length includes the distance from the origin to the first point and stops at the returned endpoint. The summary shows the success count, total measured attempts, nearest-rank p50 and p95 times, and average path length. Only successful measured samples contribute to the time and distance statistics.

## Time readiness and real movement

Use `/navadapter bench ready ground` or `/navadapter bench ready flight` before entering a different area. Each engine has 120 seconds to report readiness after the first frame that sees the new territory. Cached meshes, network or service delays, and differences in readiness signals all affect this measurement. This does not isolate mesh construction time.

After a path comparison, `/navadapter bench move navreborn` moves the character once. Substitute `ariadne`, `mtr`, `navex` or `vnavmesh` for other trials. Return manually to within 0.5 yalms of the origin and match mount and movement speed before every trial. Use `/navadapter bench stop` to stop. A trial must end within one yalm to count as an arrival. While moving, the first three seconds without 0.5 yalms of displacement count as one stall until movement resumes. The time limit is 180 seconds. The summary includes aborted trials once the engine has accepted a move. Starting a new readiness or path comparison resets those counts.

Each run or movement trial writes a CSV file in the plugin configuration directory under `benchmarks`. Chat prints its location. The path run and its associated movement trials share a `run_id`. The file includes the territory, endpoints, engine, mode, round, outcome, elapsed milliseconds and observed frames. Fields ending in `_y` use yalms. A blank field indicates an unavailable metric. Keep in mind that the file contains in-game coordinates.
