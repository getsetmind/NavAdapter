using System.Numerics;

namespace NavAdapter;

// Navex exposes nearest-point and connectivity queries, not a polygon iterator.
internal sealed class Geometry(Func<Vector3,Vector3,Vector3?> nearest,
    Func<Vector3,Vector3,bool> connected, Func<Vector3?> player)
{
    public static bool Valid(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
    public static bool ValidRange(float value) => float.IsFinite(value) && value >= 0;

    public Vector3? Nearest(Vector3 p, float xz, float y, bool reachable)
    {
        if (!Valid(p) || !ValidRange(xz) || !ValidRange(y)) return null;
        if (nearest(p, new(xz, y, xz)) is not { } point || !Valid(point)) return null;
        return !reachable || (player() is { } start && connected(start, point)) ? point : null;
    }

    public Vector3? Floor(Vector3 p, bool allowUnreachable, float xz)
    {
        if (!Valid(p) || !ValidRange(xz)) return null;
        // The usual case takes one query. If a ceiling was closer, constrain
        // subsequent searches to progressively deeper slabs below the given Y.
        var candidate = Nearest(p, xz, 2048, false);
        if (candidate == null) return null;
        if (Below(candidate.Value)) return candidate;
        for (float depth = 1; depth <= 1024; depth *= 4)
        {
            var value = Nearest(p - Vector3.UnitY * depth, xz, depth, false);
            if (value is { } floor && Below(floor)) return floor;
        }
        return null;

        bool Below(Vector3 value) =>
            value.Y <= p.Y && value.Y >= p.Y - 2048 &&
            MathF.Abs(p.X - value.X) <= xz && MathF.Abs(p.Z - value.Z) <= xz &&
            (allowUnreachable || (player() is { } start && connected(start, value)));
    }
}
