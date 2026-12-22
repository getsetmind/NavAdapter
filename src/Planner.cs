using System.Numerics;

namespace NavAdapter;

internal readonly record struct Request(Vector3 From, Vector3 To, bool Fly, float Range);
internal readonly record struct Result(int State, int Status, List<Vector3> Points);
internal interface IPlans
{
    long Epoch { get; }
    bool Ready(bool fly);
    ulong Create(Request request);
    Result Read(ulong id);
    void Cancel(ulong id);
    void Release(ulong id);
}

// Owned by the framework thread. No polling tasks survive plugin disposal.
internal sealed class Planner(IPlans plans, Action<Exception> warn)
{
    private sealed record Job(ulong Id, long Epoch, long Started, CancellationToken Token,
        Func<Task<List<Vector3>>>? Fallback, TaskCompletionSource<List<Vector3>> Completion);

    private readonly List<Job> jobs = [];
    public int Count => jobs.Count;
    public int Successes { get; private set; }
    public int Fallbacks { get; private set; }
    public int Failures { get; private set; }
    public string? LastFallback { get; private set; }
    public long? LastElapsedMs { get; private set; }

    public Task<List<Vector3>> Start(Request request, CancellationToken token,
        Func<Task<List<Vector3>>>? fallback)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<List<Vector3>>(token);
        if (fallback == null && (!Geometry.Valid(request.From) || !Geometry.Valid(request.To) ||
                                  !Geometry.ValidRange(request.Range)))
            return Task.FromException<List<Vector3>>(Failure("座標または距離が無効です"));
        string reason = "地図の準備中";
        try
        {
            if (plans.Ready(request.Fly))
            {
                var epoch = plans.Epoch;
                long started = Environment.TickCount64;
                var id = plans.Create(request);
                if (id != 0)
                {
                    var completion = new TaskCompletionSource<List<Vector3>>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    jobs.Add(new(id, epoch, started, token, fallback, completion));
                    return completion.Task;
                }
                reason = "Navex が経路計算を受理できませんでした";
            }
        }
        catch (Exception ex) { warn(ex); reason = "計算開始時の通信エラー"; }
        if (fallback == null) return Task.FromException<List<Vector3>>(Failure(reason));
        LastFallback = reason;
        Fallbacks++;
        return fallback();
    }

    public void Tick()
    {
        for (int i = jobs.Count - 1; i >= 0; i--)
        {
            var j = jobs[i];
            bool same = false, abort = true;
            List<Vector3>? points = null;
            try
            {
                same = plans.Epoch == j.Epoch;
                if (same && !j.Token.IsCancellationRequested && Environment.TickCount64 - j.Started < 30000)
                {
                    var result = plans.Read(j.Id);
                    if (result.State == 1) continue; // Planning
                    abort = false;
                    if (result.State == 2 && result.Status is 1 or 2 && result.Points is { Count: > 0 }
                        && result.Points.All(Geometry.Valid))
                        points = [.. result.Points];
                }
            }
            catch (Exception ex)
            {
                warn(ex);
                // An invalid epoch must not allow either an old fallback or ID reuse.
                if (same) Cleanup(j, true);
                same = false;
            }
            jobs.RemoveAt(i);
            if (same) Cleanup(j, abort);
            if (!same || j.Token.IsCancellationRequested) j.Completion.TrySetCanceled();
            else if (points != null)
            {
                LastElapsedMs = Environment.TickCount64 - j.Started;
                Successes++;
                j.Completion.TrySetResult(points);
            }
            else
            {
                LastFallback = abort ? "30秒でタイムアウト" : "経路が不完全、または座標が無効";
                if (j.Fallback == null) j.Completion.TrySetException(Failure(LastFallback));
                else
                {
                    Fallbacks++;
                    _ = Forward(j, j.Fallback);
                }
            }
        }
    }

    private InvalidOperationException Failure(string reason)
    {
        LastFallback = reason;
        Failures++;
        return new InvalidOperationException($"NavAdapter: {reason}");
    }

    private static async Task Forward(Job j, Func<Task<List<Vector3>>> fallback)
    {
        try { j.Completion.TrySetResult(await fallback().ConfigureAwait(false)); }
        catch (OperationCanceledException) { j.Completion.TrySetCanceled(); }
        catch (Exception ex) { j.Completion.TrySetException(ex); }
    }

    private void Cleanup(Job j, bool abort)
    {
        try { if (abort && plans.Epoch == j.Epoch) plans.Cancel(j.Id); }
        catch (Exception ex) { warn(ex); }
        try { if (plans.Epoch == j.Epoch) plans.Release(j.Id); }
        catch (Exception ex) { warn(ex); }
    }

    public void Reset(bool cleanup)
    {
        foreach (var j in jobs)
        {
            if (cleanup) Cleanup(j, true);
            j.Completion.TrySetCanceled();
        }
        jobs.Clear();
    }
}
