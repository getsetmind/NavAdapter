using System.Numerics;
using Route = System.Threading.Tasks.Task<System.Collections.Generic.List<System.Numerics.Vector3>>;

namespace NavAdapter;

internal interface IDirect
{
    Engine Name { get; }
    bool Ready(bool? fly);
    bool Planning { get; }
    bool Running { get; }
    Route Calculate(Request request, CancellationToken token);
    bool Start(Vector3 dest, bool fly, float range);
    void Stop();
}

// Ariadne does not accept a token on its native interface. Stop waiting locally,
// observe eventual faults and never start a replacement route after cancellation.
internal sealed class DirectQueries(Action<Exception> warn)
{
    private sealed record Job(string? Caller, CancellationTokenSource Source, Route Raw,
        TaskCompletionSource<List<Vector3>> Completion);
    private readonly List<Job> jobs = [];
    public int Count => jobs.Count;
    public int Fallbacks { get; private set; }
    public int Successes { get; private set; }

    public Route Start(IDirect engine, string? caller, Request request, CancellationToken token, Func<Route> original)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<List<Vector3>>(token);
        if (!engine.Ready(request.Fly))
        {
            Fallbacks++;
            return original();
        }
        var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var raw = engine.Calculate(request, source.Token);
            var job = new Job(caller, source, raw, new(TaskCreationOptions.RunContinuationsAsynchronously));
            jobs.Add(job);
            job.Source.Token.Register(static state =>
                ((TaskCompletionSource<List<Vector3>>)state!).TrySetCanceled(), job.Completion);
            return job.Completion.Task;
        }
        catch (Exception e)
        {
            source.Dispose();
            return Task.FromException<List<Vector3>>(e);
        }
    }

    public void Tick()
    {
        for (int i = jobs.Count - 1; i >= 0; i--)
        {
            var job = jobs[i];
            if (!job.Source.IsCancellationRequested && !job.Raw.IsCompleted) continue;
            jobs.RemoveAt(i);
            using var source = job.Source;
            if (source.IsCancellationRequested || job.Raw.IsCanceled)
            {
                job.Completion.TrySetCanceled();
                MtrQueries.ObserveFailure(job.Raw);
            }
            else if (job.Raw.IsFaulted) job.Completion.TrySetException(job.Raw.Exception!.InnerExceptions);
            else if (job.Raw.Result is not { } points || !points.All(p => float.IsFinite(p.X) &&
                float.IsFinite(p.Y) && float.IsFinite(p.Z)))
                job.Completion.TrySetException(new InvalidDataException("Invalid navigation path"));
            else if (job.Completion.TrySetResult(points) && points.Count > 0) Successes++;
        }
    }

    public bool Cancel(string? caller, bool all = false)
    {
        bool found = false;
        foreach (var job in jobs)
        {
            if (!all && !string.Equals(caller, job.Caller, StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            try { job.Source.Cancel(); } catch (Exception ex) { warn(ex); }
        }
        if (all) Tick();
        return found;
    }
}
