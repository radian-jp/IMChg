namespace IMChg.Imaging;

/// <summary>
/// 大きい画像を同時に展開してメモリを使い切らないよう、合計が上限を超える間は待たせる
/// </summary>
internal sealed class MemoryGate(long limit)
{
    private readonly object _lock = new();
    private long _used;

    public static MemoryGate CreateDefault()
        => new(Math.Max(1L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2));

    /// <summary>上限より大きいものも、ほかに使っているものがなければ通す</summary>
    public void Enter(long bytes, CancellationToken token)
    {
        lock (_lock)
        {
            while (_used > 0 && _used + bytes > limit)
            {
                token.ThrowIfCancellationRequested();
                Monitor.Wait(_lock, 200);
            }
            _used += bytes;
        }
    }

    public void Exit(long bytes)
    {
        lock (_lock)
        {
            _used -= bytes;
            Monitor.PulseAll(_lock);
        }
    }
}
