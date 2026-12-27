using System.Numerics;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

internal interface IMtr
{
    bool Ready(bool? fly);
    bool Busy { get; }
    bool Moving { get; }
    Task<Vector3[]> Calculate(Request request, CancellationToken token);
    Task Start(Vector3 destination, bool fly, float range);
    void Stop();
}

internal sealed class InactiveMtr : IMtr
{
    internal static readonly InactiveMtr Instance = new();
    private InactiveMtr() { }
    public bool Ready(bool? fly) => false;
    public bool Busy => false;
    public bool Moving => false;
    public Task<Vector3[]> Calculate(Request request, CancellationToken token) => throw new InvalidOperationException("MTR unavailable");
    public Task Start(Vector3 destination, bool fly, float range) => throw new InvalidOperationException("MTR unavailable");
    public void Stop() { }
}

internal sealed class MtrQueries(IMtr mtr, Action<Exception> warn)
{
    private sealed record Job(Task<Vector3[]> Task, CancellationTokenSource Cancel, Request Request,
        Func<Route> Original, TaskCompletionSource<List<Vector3>> Completion);

    private readonly List<Job> jobs = [];
    public int Count => jobs.Count;
    public int Successes { get; private set; }
    public int Fallbacks { get; private set; }

    public Route Start(Request request, CancellationToken token, Func<Route> original)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<List<Vector3>>(token);
        CancellationTokenSource? linked = null;
        try
        {
            if (mtr.Ready(request.Fly))
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                linked.CancelAfter(TimeSpan.FromSeconds(30));
                var task = mtr.Calculate(request, linked.Token);
                var completion = new TaskCompletionSource<List<Vector3>>(TaskCreationOptions.RunContinuationsAsynchronously);
                jobs.Add(new(task, linked, request, original, completion));
                return completion.Task;
            }
        }
        catch (Exception ex) { linked?.Dispose(); warn(ex); }
        Fallbacks++;
        return original();
    }

    // Only the framework thread may call the original delegate. No continuations
    // are allowed to dispatch a fresh request after a provider unloads.
    public void Tick()
    {
        for (int i = jobs.Count - 1; i >= 0; i--)
        {
            var job = jobs[i];
            if (!job.Task.IsCompleted && !job.Cancel.IsCancellationRequested) continue;
            jobs.RemoveAt(i);
            using var cancel = job.Cancel;
            if (cancel.IsCancellationRequested || job.Task.IsCanceled)
            {
                ObserveFailure(job.Task);
                job.Completion.TrySetCanceled();
                continue;
            }
            if (job.Task.IsFaulted)
            {
                warn(job.Task.Exception!.GetBaseException());
                job.Completion.TrySetException(job.Task.Exception.InnerExceptions);
                continue;
            }
            var points = job.Task.Result;
            // CalculatePath has no radius parameter. An exact route also satisfies
            // the tolerance; otherwise preserve the original range-aware search.
            if (points is { Length: > 0 } && points.All(p => float.IsFinite(p.X) &&
                float.IsFinite(p.Y) && float.IsFinite(p.Z)) && (job.Request.Range == 0 ||
                Vector3.Distance(points[^1], job.Request.To) <= job.Request.Range))
            {
                Successes++;
                job.Completion.TrySetResult([.. points]);
            }
            else
            {
                Fallbacks++;
                _ = Forward(job);
            }
        }
    }

    private static async Task Forward(Job job)
    {
        try { job.Completion.TrySetResult(await job.Original().ConfigureAwait(false)); }
        catch (OperationCanceledException) { job.Completion.TrySetCanceled(); }
        catch (Exception ex) { job.Completion.TrySetException(ex); }
    }

    internal static void ObserveFailure(Task task) =>
        _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    public void Reset()
    {
        foreach (var job in jobs)
        {
            try { job.Cancel.Cancel(); }
            catch (Exception ex) { warn(ex); }
            job.Cancel.Dispose();
            job.Completion.TrySetCanceled();
            ObserveFailure(job.Task);
        }
        jobs.Clear();
    }
}
