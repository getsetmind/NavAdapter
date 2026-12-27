using System.Numerics;

namespace NavAdapter;

internal interface IMoves
{
    long Epoch { get; }
    ulong Current { get; }
    bool Ready(Travel mode);
    ulong Start(Vector3 destination, Travel mode, float tolerance);
    MoveStep Step(ulong id);
    void Pause(bool paused);
    void Release(ulong id);
}

// All transitions run on the framework thread. A preference change cannot transfer a live move.
internal sealed partial class SimpleMove(IMoves nav, Action<Exception> warn, IMount mount, Func<long> clock, Func<long> frameStamp)
{
    private sealed record Ticket(string? Owner, long Epoch, ulong Id, Travel Mode, bool Mount)
    {
        public long? ReadFrame;
        public MoveStep Snapshot;
        public long NextCheck;
        public long? WaitingSince;
        public long RetryAt;
        public int Attempts;
        public Vector3[]? Waypoints;
        public int Leg;
    }
    private Ticket? ticket;
    private Ticket? finished;
    public bool RetainHandlers => ticket != null || finished != null;
    public string Status => ticket is { } t ? $"Navex#{t.Id} ({t.Owner ?? "?"}, {t.Mode}, summons={t.Attempts})" : "-";
    public int Accepted { get; private set; }
    public int Fallbacks { get; private set; }
    public int Rejections { get; private set; }
    public string? LastFallback { get; private set; }
    public string? LastAccepted { get; private set; }
    public string? CurrentMove => ticket is { } t
        ? $"{t.Owner ?? "不明"}  →  Navex    {t.Mode}    #{t.Id}" : null;
    public string Activity => ticket switch
    {
        null => "待機中",
        { ReadFrame: null } => "受理済み",
        { Snapshot.State: 1 or 2 } => "経路を計算中",
        { Snapshot.State: 4 } => "一時停止中",
        { Snapshot.State: 3 } t => t.Snapshot.ActionLabel ?? "移動中",
        _ => "終了処理中"
    };

    public bool Start(string? caller, bool prefer, Vector3 destination, bool fly, float range,
        Func<bool> nativeBusy, Func<bool>? original, MoveOptions options = default, bool benchmark = false)
    {
        bool Reject(string reason)
        {
            if (original == null)
            {
                LastFallback = reason;
                Rejections++;
            }
            return false;
        }
        if (ticket != null) return Reject("別の移動が進行中です");
        if (original == null && (!Geometry.Valid(destination) || !Geometry.ValidRange(range)))
            return Reject("座標または距離が無効です");
        finished = null;
        bool Native()
        {
            if (original == null || !original()) return false;
            LastAccepted = $"{caller ?? "不明"}  →  vnavmesh";
            return true;
        }
        if (!prefer) return Native();
        if (nativeBusy()) return false;

        bool dispatched = false;
        string reason = "地図の準備中";
        try
        {
            // Move.To stops the previous Navex plan, so never submit over a busy executor.
            if (nav.Current != 0) return Reject("別の移動が進行中です");
            var mode = options.Resolve(fly);
            if (nav.Ready(mode))
            {
                long epoch = nav.Epoch;
                dispatched = true;
                ulong id = nav.Start(destination, mode, range > 0 || benchmark ? range : toleranceOverride ?? 0);
                if (id != 0)
                {
                    ticket = new(caller, epoch, id, mode, options.Mount && mode != Travel.Ground);
                    if (!MovementAllowed) PauseNewMove(ticket);
                    LastAccepted = CurrentMove;
                    Accepted++;
                    return true;
                }
                reason = "Navex が移動を受理できませんでした";
            }
        }
        catch (Exception ex)
        {
            warn(ex);
            // An exception during dispatch doesn't prove the command was rejected.
            if (dispatched) return Reject("Navex が移動を受理できませんでした");
            reason = "移動前の通信エラー";
        }
        if (original == null) return Reject(reason);
        LastFallback = reason;
        Fallbacks++;
        return Native();
    }

    public int InfoReads { get; private set; }
    public int InfoReuses { get; private set; }

    // GetInfo builds a new waypoint list. Reuse it for status and waypoint IPCs.
    // Callers still check the live epoch and plan ID before using this snapshot.
    private MoveStep ReadStep(Ticket t)
    {
        long frame = frameStamp();
        if (t.ReadFrame == frame)
        {
            InfoReuses++;
            return t.Snapshot;
        }
        InfoReads++;
        t.Snapshot = nav.Step(t.Id);
        t.ReadFrame = frame;
        return t.Snapshot;
    }

    public bool Observe(bool planning, Func<bool> original)
    {
        if (ticket is not { } t) return original();
        try
        {
            if (nav.Epoch != t.Epoch) return original();
            if (t.Waypoints is { } path) return !planning && RemainingStart(t, nav.Current) < path.Length;
            if (nav.Current != t.Id) return original();
            int state = ReadStep(t).State;
            // Ready is a transition, not an idle frame. Paused still owns the move.
            return (planning ? state is 1 or 2 : state is 3 or 4) || original();
        }
        catch (Exception ex)
        {
            warn(ex);
            return planning; // Never report arrival based on a failed read.
        }
    }

    public void Stop(string? caller, Action original)
    {
        if (ticket is not { } t)
        {
            if (finished is not { } previous || !string.Equals(previous.Owner, caller, StringComparison.OrdinalIgnoreCase))
                original();
            return;
        }
        if (!string.Equals(t.Owner, caller, StringComparison.OrdinalIgnoreCase)) return;
        Finish(t);
    }

    private void Finish(Ticket t)
    {
        // Plan.Release stops only the matching current plan, including a pending one.
        // Keep the ticket on IPC errors so a later stop can retry.
        if (nav.Epoch == t.Epoch) nav.Release(t.Id);
        ticket = null;
        finished = t; // CancelAll + Path.Stop may arrive back-to-back.
    }

    public void Tick()
    {
        finished = null;
        if (ticket is not { } t) return;
        try
        {
            if (nav.Epoch != t.Epoch) Finish(t);
            else if (nav.Current != t.Id) CompleteLeg(t);
            else if (t.Mount && MovementAllowed) CheckMount(t);
        }
        catch (Exception ex) { warn(ex); }
    }

    private void CheckMount(Ticket t)
    {
        long now = clock();
        if (now < t.NextCheck) return;
        // GetInfo copies the remaining waypoint list. Avoid polling it every frame.
        t.NextCheck = now + 250;
        if (mount.Mounted || ReadStep(t) is not { State: 3, NeedsFlight: true })
        {
            t.WaitingSince = null;
            t.Attempts = 0;
            return;
        }
        t.WaitingSince ??= now;
        if (now - t.WaitingSince >= 15000)
        {
            Finish(t);
            warn(new TimeoutException("Mount unavailable for 15s. Stopped this move."));
            return;
        }
        if (now < t.RetryAt || t.Attempts >= 3) return;
        t.RetryAt = now + 1000;
        if (mount.TrySummon())
        {
            t.Attempts++;
            t.RetryAt = now + 4000;
        }
    }

    public void Reset(bool cleanup)
    {
        try { if (cleanup && ticket is { } t) Finish(t); }
        catch (Exception ex) { warn(ex); }
        ticket = null;
        finished = null;
    }
}
