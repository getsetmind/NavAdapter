namespace NavAdapter;

// Framework thread only. Never cache ownership, cancellation or failed reads.
internal sealed class FrameFlag(Func<long> frameStamp, Func<bool> read)
{
    private long? last;
    private bool value;

    public void Invalidate() => last = null;

    public bool Get()
    {
        long stamp = frameStamp();
        if (last == stamp) return value;
        value = read();
        last = stamp;
        return value;
    }
}
