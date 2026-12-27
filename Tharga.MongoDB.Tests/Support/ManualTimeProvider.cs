using System;
using System.Threading;

namespace Tharga.MongoDB.Tests.Support;

/// <summary>
/// A clock that moves only when told. It starts at the system clock's current values, so timestamps taken before a
/// test swaps it in still compare correctly with the ones taken after.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _timestamp = System.GetTimestamp();
    private long _utcTicks = System.GetUtcNow().UtcTicks;

    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    public void Advance(TimeSpan by)
    {
        Interlocked.Add(ref _timestamp, (long)(by.TotalSeconds * TimestampFrequency));
        Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
