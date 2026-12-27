using System.Numerics;

namespace NavAdapter;

// One active SimpleMove across all engines. Keep the original caller:
// MappingTheRealm sees all direct requests as coming from NavAdapter.
internal sealed class MovementRouter(SimpleMove navex, IMtr mtr, Func<bool> externalNavex,
    Func<bool> finding, Func<bool> running, Action bridgeStop, Action<Exception> warn,
    IReadOnlyDictionary<Engine, IDirect>? direct = null)
{
    // The bridge returns bool and exposes progress separately. Direct MTR returns
    // a task that lasts through planning, moving and cancellation.
    private sealed record Move(string? Caller, Task? Route, Engine Engine, IDirect? Client = null);
    private Move? move;
    private bool consumedStop;
    public bool RetainHandlers => move != null || consumedStop || navex.RetainHandlers;
    public int MtrAccepted { get; private set; }
    public int MtrFallbacks { get; private set; }
    public int DirectAccepted { get; private set; }
    public int DirectFallbacks { get; private set; }
    public string? OtherMove => move is { } m ? $"{m.Engine} ({m.Caller ?? "?"})" : null;
    public string Status => OtherMove ?? navex.Status;
    public bool NativeBusy => finding() || running();
    public bool Busy(Backends backends)
    {
        if (RetainHandlers || NativeBusy || (backends.Mtr && mtr.Busy) ||
            (backends.Navex && externalNavex())) return true;
        if (direct != null)
            foreach (var client in direct.Values)
                if (backends.Loaded(client.Name) && (client.Planning || client.Running)) return true;
        return false;
    }

    public bool Start(Backends backends, Engine selected, string? caller, Vector3 dest,
        bool fly, float range, MoveOptions options, Func<bool>? original, bool strict = false)
    {
        if (move != null || !float.IsFinite(range) || range < 0 ||
            !float.IsFinite(dest.X) || !float.IsFinite(dest.Y) || !float.IsFinite(dest.Z)) return false;
        consumedStop = false;
        bool NativeStart()
        {
            if (strict && selected != Engine.Vnavmesh) return false;
            var accepted = original?.Invoke() == true;
            if (accepted && backends.Bridge)
            {
                move = new(caller, null, backends.Native);
                if (backends.Native == Engine.Mtr) MtrAccepted++;
                else DirectAccepted++;
            }
            return accepted;
        }

        try
        {
            // Check all executors before issuing any command, including a fallback.
            if (Busy(backends)) return false;
            if (selected == Engine.Navex)
                return navex.Start(caller, true, dest, fly, range, () => false, strict || original == null ? null : NativeStart, options, strict);
            if (selected == backends.Native && (!strict || selected == Engine.Vnavmesh)) return NativeStart();
            if (selected is Engine.NavReborn or Engine.Ariadne)
            {
                if (direct == null || !direct.TryGetValue(selected, out var engine)) return false;
                if (!engine.Ready(fly))
                {
                    DirectFallbacks++;
                    return NativeStart();
                }
                if (!engine.Start(dest, fly, range)) return false;
                move = new(caller, null, selected, engine);
                DirectAccepted++;
                return true;
            }
            if (!mtr.Ready(fly))
            {
                MtrFallbacks++;
                return NativeStart();
            }
            Task route = mtr.Start(dest, fly, range);
            if (route.IsCanceled || route.IsFaulted)
            {
                if (route.Exception != null) warn(route.Exception.GetBaseException());
                return false;
            }
            move = new(caller, route, Engine.Mtr);
            MtrAccepted++;
            return true;
        }
        catch (Exception ex)
        {
            // A failed dispatch does not prove that no movement was started.
            warn(ex);
            return false;
        }
    }

    public bool Observe(bool planning)
    {
        var original = planning ? finding : running;
        if (move?.Client is { } engine)
        {
            try { return (planning ? engine.Planning : engine.Running) || original(); }
            catch (Exception ex) { warn(ex); return planning; }
        }
        if (move?.Route is not { IsCompleted: false }) return navex.Observe(planning, original);
        // Waiting for a mesh, scheduling and stopping must never look like arrival.
        try { return planning != mtr.Moving || original(); }
        catch (Exception ex) { warn(ex); return planning; }
    }

    public void Stop(string? caller, Action original)
    {
        if (move is not { } current)
        {
            if (!consumedStop) navex.Stop(caller, original);
            return;
        }
        if (!string.Equals(caller, current.Caller, StringComparison.OrdinalIgnoreCase) || consumedStop) return;
        if (current.Client is { } engine)
        {
            if (engine.Planning || engine.Running) engine.Stop();
        }
        else if (current.Route == null) bridgeStop();
        else if (!current.Route.IsCompleted) mtr.Stop();
        consumedStop = true; // A caller can issue CancelAll and Stop in the same frame.
    }

    public void Tick()
    {
        consumedStop = false;
        if (move is not { } current) return;
        try
        {
            if (current.Client is { } engine)
            {
                if (!engine.Planning && !engine.Running) move = null;
            }
            else if (current.Route == null)
            {
                if (!finding() && !running()) move = null;
            }
            else if (current.Route.IsCompleted)
            {
                move = null;
                if (current.Route.Exception != null) warn(current.Route.Exception.GetBaseException());
            }
        }
        catch (Exception ex) { warn(ex); }
    }

    public void Reset(bool sameMtr, bool sameReborn = true, bool sameAriadne = true)
    {
        if (move is { } current)
        {
            bool valid = current.Engine switch
            {
                Engine.NavReborn => sameReborn,
                Engine.Ariadne => sameAriadne,
                _ => sameMtr
            };
            try { if (valid) Stop(current.Caller, () => { }); }
            catch (Exception ex) { warn(ex); }
            if (current.Route != null) MtrQueries.ObserveFailure(current.Route);
        }
        move = null;
        consumedStop = false;
    }
}
