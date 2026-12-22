using System.Numerics;

namespace NavAdapter;

internal sealed partial class SimpleMove
{
    private float? toleranceOverride;
    public bool MovementAllowed { get; private set; } = true;
    public void ResetPathSettings()
    {
        MovementAllowed = true;
        toleranceOverride = null;
    }

    public float Tolerance
    {
        get => toleranceOverride ?? 0.25f;
        set
        {
            if (!Geometry.ValidRange(value)) throw new ArgumentOutOfRangeException(nameof(value));
            toleranceOverride = value;
        }
    }

    public void SetMovementAllowed(string? caller, bool allowed)
    {
        if (ticket is { } t)
        {
            if (!string.Equals(t.Owner, caller, StringComparison.OrdinalIgnoreCase) ||
                nav.Epoch != t.Epoch || nav.Current != t.Id) return;
            nav.Pause(!allowed);
            t.ReadFrame = null;
            t.WaitingSince = null;
        }
        MovementAllowed = allowed;
    }

    private void PauseNewMove(Ticket t)
    {
        try
        {
            if (nav.Epoch != t.Epoch || nav.Current != t.Id)
                throw new InvalidOperationException("Navex move changed before pause");
            nav.Pause(true);
        }
        catch
        {
            Finish(t);
            throw;
        }
    }

    // Path.MoveTo supplies a list, whereas Navex.Move.To accepts one destination.
    // Keep all the caller's targets, and submit the next only after confirmed arrival.
    public void Follow(string? caller, List<Vector3> waypoints, bool fly)
    {
        if (waypoints.Count == 0)
        {
            Stop(caller, static () => { });
            return;
        }
        var targets = waypoints.ToArray();
        if (!targets.All(Geometry.Valid)) throw new ArgumentException("Invalid waypoint");
        if (!Start(caller, true, targets[0], fly, Tolerance, static () => false, null))
            throw new InvalidOperationException("Navex could not start Path.MoveTo");
        ticket!.Waypoints = targets;
    }

    private void CompleteLeg(Ticket t)
    {
        var path = t.Waypoints;
        int next = t.Leg + 1;
        bool advance = path != null && next < path.Length && nav.Current == 0 &&
            nav.Step(t.Id).State == 5; // Arrived. Never resume after user input, failure or replacement.
        Finish(t);
        if (!advance || nav.Epoch != t.Epoch) return;
        if (Start(t.Owner, true, path![next], t.Mode == Travel.Flight, Tolerance, static () => false, null))
        {
            ticket!.Waypoints = path;
            ticket.Leg = next;
        }
    }

    private int RemainingStart(Ticket t, ulong current)
    {
        if (current == t.Id) return t.Leg;
        if (current == 0 && nav.Step(t.Id).State == 5) return t.Leg + 1;
        return t.Waypoints!.Length;
    }

    public int WaypointCount()
    {
        if (ticket is not { } t || nav.Epoch != t.Epoch) return 0;
        ulong current = nav.Current;
        if (t.Waypoints is { } path) return path.Length - RemainingStart(t, current);
        return current == t.Id ? ReadStep(t).Remaining?.Count ?? 0 : 0;
    }

    public List<Vector3> Waypoints()
    {
        if (ticket is not { } t || nav.Epoch != t.Epoch) return [];
        ulong current = nav.Current;
        if (t.Waypoints is { } path) return [.. path.AsSpan(RemainingStart(t, current))];
        return current == t.Id && ReadStep(t).Remaining is { } remaining ? [.. remaining] : [];
    }
}
