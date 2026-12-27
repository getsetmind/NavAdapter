using System.Globalization;
using System.Numerics;

namespace NavAdapter;

// Every backend is sampled on the framework thread, including engines returning
// Tasks. Navex exposes only a polling API. Do not compare worker completion times
// for four engines with frame-observed completion times for the fifth.
internal interface IProbe
{
    bool Poll(out IReadOnlyList<Vector3>? points);
    void Finish(bool providerAlive);
}

internal sealed class TaskProbe<T>(Task<T> task, CancellationTokenSource source) : IProbe
    where T : IReadOnlyList<Vector3>
{
    public bool Poll(out IReadOnlyList<Vector3>? points)
    {
        if (!task.IsCompleted) { points = null; return false; }
        points = task.GetAwaiter().GetResult();
        return true;
    }

    public void Finish(bool providerAlive)
    {
        try
        {
            if (!task.IsCompleted) source.Cancel();
        }
        finally
        {
            source.Dispose();
            if (!task.IsCompletedSuccessfully) MtrQueries.ObserveFailure(task);
        }
    }
}

internal sealed class PlanProbe : IProbe
{
    private readonly IPlans plans;
    private readonly long epoch;
    private readonly ulong id;
    private bool done;

    public PlanProbe(IPlans plans, Request request)
    {
        this.plans = plans;
        epoch = plans.Epoch;
        id = plans.Create(request);
        if (id == 0) throw new InvalidOperationException("Navex refused the benchmark plan.");
    }

    public bool Poll(out IReadOnlyList<Vector3>? points)
    {
        if (epoch != plans.Epoch) throw new OperationCanceledException();
        var result = plans.Read(id);
        points = null;
        if (result.State == 1) return false;
        done = true;
        if (result.State != 2 || result.Status is not (1 or 2))
            throw new InvalidDataException("Navex did not return a complete plan.");
        points = result.Points;
        return true;
    }

    public void Finish(bool providerAlive)
    {
        if (!providerAlive || epoch != plans.Epoch) return;
        try { if (!done) plans.Cancel(id); }
        finally { if (epoch == plans.Epoch) plans.Release(id); }
    }
}

internal interface IBenchHost
{
    uint Zone { get; }
    Vector3? Position { get; }
    bool Available(Engine engine);
    bool Ready(Engine engine, bool fly);
    IProbe Query(Engine engine, Request request);
    bool Move(Engine engine, Request request);
    (bool Planning, bool Running) Motion();
    void StopMove(Engine engine);
}

internal enum BenchKind { Paths, WaitingForZone, Ready, Move }
internal sealed record Sample(Engine Engine, int Round, string Outcome, double? Ms = null, int? Frames = null,
    double? Length = null, int? Points = null, float? Error = null, int? Stalls = null, float? StartError = null);

internal sealed class Benchmark(IBenchHost host, Func<double> nowMs, Action<Benchmark> completed, Action<Exception> warn)
{
    internal static readonly Engine[] Engines = Enum.GetValues<Engine>();
    public const float GoalRadius = 1f;
    public const float StartRadius = 0.5f;
    private readonly List<Sample> rows = [], trials = [];
    private Guid run;
    private float startError;
    private IProbe? probe;
    private Engine engine;
    private double started, lastProgress;
    private int frames, round, index, stalls, rounds;
    private Vector3 previous, anchor;
    private double travelled;
    private bool stalled;
    public uint Zone { get; private set; }
    public Request Route { get; private set; }
    public BenchKind Kind { get; private set; }
    public bool Active { get; private set; }
    public bool CanMove { get; private set; }
    public string Result { get; private set; } = "no benchmark";
    public IReadOnlyList<Sample> Rows => rows;
    public string Status => !Active ? Result : Kind switch
    {
        BenchKind.Paths => $"path round {round}/{rounds} (0=warmup), {rows.Count} samples",
        BenchKind.Move => $"moving with {engine}, {travelled:F1}y, stalls={stalls}",
        BenchKind.WaitingForZone => "waiting for next zone",
        _ => $"ready {rows.Count}/{Engines.Length}"
    };

    public static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
    public static bool TryParse(string[] args, Vector3? position, out Request request, out int count)
    {
        request = default;
        count = 5;
        if (args.Length is not (4 or 5 or 7 or 8) || args[0] is not ("ground" or "flight")) return false;
        if (args.Length is 5 or 8 && (!int.TryParse(args[^1], NumberStyles.None, CultureInfo.InvariantCulture, out count)
            || count is < 1 or > 50)) return false;
        bool explicitFrom = args.Length >= 7;
        Span<float> values = stackalloc float[6];
        for (int i = 0; i < (explicitFrom ? 6 : 3); i++)
            if (!float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !float.IsFinite(values[i]) || Math.Abs(values[i]) > 100000) return false;
        var from = explicitFrom ? new Vector3(values[..3]) : position;
        var to = new Vector3(explicitFrom ? values[3..] : values[..3]);
        if (from is not { } start || !Finite(start) || Vector3.Distance(start, to) < 0.01f) return false;
        request = new(start, to, args[0] == "flight", 0);
        return true;
    }

    private void Begin(BenchKind kind)
    {
        if (Active || host.Zone == 0) throw new InvalidOperationException("Busy or not in a zone");
        Zone = host.Zone;
        Active = true;
        Kind = kind;
        if (kind != BenchKind.Move)
        {
            trials.Clear();
            run = Guid.NewGuid();
        }
        rows.Clear();
        round = index = frames = stalls = 0;
        started = nowMs();
    }

    public void Paths(Request request, int count)
    {
        Begin(BenchKind.Paths);
        CanMove = false;
        Route = request;
        rounds = count;
    }

    public void WatchReady(bool fly)
    {
        Begin(BenchKind.WaitingForZone);
        CanMove = false;
        Route = new(default, default, fly, 0);
    }

    public bool Drive(Engine selected)
    {
        if (Active || !CanMove || Zone != host.Zone || host.Position is not { } pos ||
            !Finite(pos) || Vector3.Distance(pos, Route.From) > StartRadius ||
            !host.Available(selected) || !host.Ready(selected, Route.Fly)) return false;
        double dispatch = nowMs();
        if (!host.Move(selected, Route)) return false;
        Begin(BenchKind.Move);
        started = dispatch;
        round = 1 + trials.Count(t => t.Engine == selected);
        startError = Vector3.Distance(pos, Route.From);
        engine = selected;
        previous = anchor = pos;
        travelled = 0;
        stalled = false;
        lastProgress = started;
        return true;
    }

    public void Tick()
    {
        if (!Active) return;
        try
        {
            if (Kind == BenchKind.WaitingForZone)
            {
                if (host.Zone == 0 || host.Zone == Zone) return;
                Zone = host.Zone;
                started = nowMs();
                Kind = BenchKind.Ready;
            }
            if (Zone != host.Zone) { Cancel("zone_changed"); return; }
            if (Kind == BenchKind.Ready) TickReady();
            else if (Kind == BenchKind.Move) TickMove();
            else TickPaths();
        }
        catch (Exception e)
        {
            warn(e);
            if (Active) Cancel("error");
        }
    }

    private void TickReady()
    {
        var elapsed = nowMs() - started;
        foreach (var e in Engines)
        {
            if (rows.Exists(s => s.Engine == e)) continue;
            try
            {
                if (!host.Available(e)) rows.Add(new(e, 1, "missing"));
                else if (host.Ready(e, Route.Fly)) rows.Add(new(e, 1, "ready", elapsed, frames));
                else if (elapsed >= 120000) rows.Add(new(e, 1, "timeout", elapsed, frames));
            }
            catch (Exception ex) { warn(ex); rows.Add(new(e, 1, "error")); }
        }
        frames++;
        if (rows.Count == Engines.Length) Complete("done");
    }

    private void TickPaths()
    {
        try
        {
            if (probe == null)
            {
                // Warm up once, then rotate the first engine by one position per round.
                engine = Engines[(index + round) % Engines.Length];
                frames = 0;
                started = nowMs();
                if (!host.Available(engine)) { Record("missing"); return; }
                if (!host.Ready(engine, Route.Fly)) { Record("not_ready"); return; }
                started = nowMs();
                probe = host.Query(engine, Route);
            }
            else frames++;
            bool returned = probe.Poll(out var points);
            var elapsed = nowMs() - started;
            if (elapsed >= 30000) { Record("timeout", elapsed); return; }
            if (!returned) return;
            if (points is not { Count: > 0 }) { Record("empty", elapsed); return; }
            var prev = Route.From;
            double length = 0;
            foreach (var p in points)
            {
                if (!Finite(p)) { Record("invalid", elapsed); return; }
                length += Vector3.Distance(prev, p);
                prev = p;
            }
            float error = Vector3.Distance(prev, Route.To);
            if (!double.IsFinite(length) || !float.IsFinite(error)) { Record("invalid", elapsed); return; }
            Record(error <= GoalRadius ? "ok" : "short", elapsed, length, points.Count, error);
        }
        catch (OperationCanceledException) { Record("canceled", nowMs() - started); }
        catch (InvalidDataException) { Record("incomplete", nowMs() - started); }
        catch (Exception ex) { warn(ex); Record("error", nowMs() - started); }
    }

    private void Record(string outcome, double? ms = null, double? length = null, int? points = null, float? error = null)
    {
        Release(true);
        rows.Add(new(engine, round, outcome, ms, frames, length, points, error));
        if (++index < Engines.Length) return;
        index = 0;
        if (++round > rounds) { CanMove = true; Complete("done"); }
    }

    private void TickMove()
    {
        if (host.Position is not { } pos || !Finite(pos)) { Cancel("no_player"); return; }
        frames++;
        var now = nowMs();
        travelled += Vector3.Distance(previous, pos);
        previous = pos;
        var state = host.Motion();
        if (!state.Planning && !state.Running)
        {
            var error = Vector3.Distance(pos, Route.To);
            rows.Add(new(engine, round, error <= GoalRadius ? "arrived" : "short",
                now - started, frames, travelled, null, error, stalls, startError));
            Complete("done");
            return;
        }
        if (!state.Running || Vector3.Distance(pos, anchor) >= 0.5f)
        {
            anchor = pos;
            lastProgress = now;
            stalled = false;
        }
        else if (!stalled && now - lastProgress >= 3000)
        {
            stalled = true;
            stalls++;
        }
        if (now - started >= 180000) Cancel("timeout");
    }

    private void Release(bool providerAlive)
    {
        var owned = probe;
        probe = null;
        try { owned?.Finish(providerAlive); } catch (Exception ex) { warn(ex); }
    }

    public void Cancel(string reason, Func<Engine, bool>? providerAlive = null)
    {
        if (!Active) return;
        bool alive = providerAlive?.Invoke(engine) ?? true;
        if (Kind == BenchKind.Move)
        {
            if (alive) try { host.StopMove(engine); } catch (Exception ex) { warn(ex); }
            rows.Add(new(engine, round, reason, nowMs() - started, frames, travelled, null, null, stalls, startError));
        }
        if (probe != null)
        {
            Release(alive);
            rows.Add(new(engine, round, reason, nowMs() - started, frames));
        }
        Complete(reason);
    }

    private void Complete(string result)
    {
        Active = false;
        if (Kind == BenchKind.Move) trials.AddRange(rows);
        Result = $"{Kind} {result}, zone={Zone}, {(Route.Fly ? "flight" : "ground")}";
        try { completed(this); } catch (Exception ex) { warn(ex); }
    }

    internal static double Percentile(IEnumerable<double> samples, double p)
    {
        double[] sorted = samples.Order().ToArray();
        return sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
    }

    public IEnumerable<string> Summary()
    {
        yield return Status;
        if (Active) yield break;
        var samples = Kind == BenchKind.Move ? trials : rows;
        foreach (var group in samples.Where(s => s.Round > 0).GroupBy(s => s.Engine).OrderBy(g => g.Key))
        {
            if (Kind == BenchKind.Move)
            {
                var last = group.Last();
                int arrivals = group.Count(s => s.Outcome == "arrived");
                yield return $"{group.Key} arrived={arrivals}/{group.Count()} stalls={group.Sum(s => s.Stalls)} " +
                    $"last={last.Outcome} {last.Ms:F1}ms distance={last.Length:F2}y" +
                    (last.Error is { } error ? $" end={error:F2}y" : "");
                continue;
            }
            if (Kind != BenchKind.Paths)
            {
                var s = group.First();
                yield return $"{s.Engine} {s.Outcome}" + (s.Ms is { } ms ? $" {ms:F1}ms" : "");
                continue;
            }
            var accepted = group.Where(s => s.Outcome == "ok").ToArray();
            string failed = string.Join(" ", group.Where(s => s.Outcome != "ok").GroupBy(s => s.Outcome)
                .Select(g => $"{g.Key}={g.Count()}"));
            string stats = "";
            if (accepted.Length > 0)
            {
                var times = accepted.Select(s => s.Ms!.Value);
                stats = $" p50={Percentile(times, 0.5):F2}ms p95={Percentile(times, 0.95):F2}ms mean={accepted.Average(s => s.Length):F2}y";
            }
            yield return $"{group.Key} {accepted.Length}/{group.Count()}{stats} {failed}".TrimEnd();
        }
    }

    public IEnumerable<string> Csv()
    {
        yield return "kind,zone,mode,from_x,from_y,from_z,to_x,to_y,to_z,engine,round,outcome,ms,frames,length_y,waypoints,end_error_y,stalls,start_error_y,run_id";
        var r = Route;
        var prefix = FormattableString.Invariant($"{Kind},{Zone},{(r.Fly ? "flight" : "ground")},{r.From.X:R},{r.From.Y:R},{r.From.Z:R},{r.To.X:R},{r.To.Y:R},{r.To.Z:R}");
        foreach (var s in rows)
            yield return FormattableString.Invariant($"{prefix},{s.Engine},{s.Round},{s.Outcome},{s.Ms:F4},{s.Frames},{s.Length:F4},{s.Points},{s.Error:F4},{s.Stalls},{s.StartError:F4},{run:N}");
    }
}
