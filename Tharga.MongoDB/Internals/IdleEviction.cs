using System;
using System.Threading;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// The idle time after which cached state for a dynamic collection (one built with a <see cref="DatabaseContext"/>)
/// is dropped, and the clock the caches measure it with (#184). One instance per service provider, from
/// <see cref="Configuration.DatabaseOptions.DynamicCollectionIdleTime"/>.
/// </summary>
internal sealed class IdleEviction
{
    private static readonly TimeSpan MaxSweepInterval = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _time;
    private readonly long _sweepIntervalTicks;

    public IdleEviction(TimeSpan? idleTime, TimeProvider timeProvider = null)
    {
        IdleTime = idleTime > TimeSpan.Zero ? idleTime : null;
        _time = timeProvider ?? TimeProvider.System;
        _sweepIntervalTicks = (long)(SweepInterval.TotalSeconds * _time.TimestampFrequency);
    }

    /// <summary>Keeps everything: the behaviour before #184, and the default for caches built without one.</summary>
    public static IdleEviction Never { get; } = new(null);

    public TimeSpan? IdleTime { get; }
    public bool Enabled => IdleTime != null;

    /// <summary>How often one cache sweeps: the idle time, at most one minute.</summary>
    public TimeSpan SweepInterval => IdleTime is { } idle && idle < MaxSweepInterval ? idle : MaxSweepInterval;

    public long Now() => _time.GetTimestamp();

    public bool IsIdle(long lastUsed) => IdleTime is { } idle && _time.GetElapsedTime(lastUsed) > idle;

    public SweepGate CreateGate() => new(this);

    /// <summary>Opens at most once per <see cref="SweepInterval"/>, so a cache sweeps on the calling thread without a timer.</summary>
    internal sealed class SweepGate
    {
        private const long NotStarted = long.MinValue;
        private readonly IdleEviction _owner;
        private long _next = NotStarted;

        public SweepGate(IdleEviction owner)
        {
            _owner = owner;
        }

        /// <summary>
        /// True for exactly one caller once the interval has passed. The first call only starts the interval, so a
        /// cache that was just created does not sweep.
        /// </summary>
        public bool TryOpen()
        {
            if (!_owner.Enabled) return false;

            var now = _owner.Now();
            var next = Interlocked.Read(ref _next);
            if (next == NotStarted)
            {
                Interlocked.CompareExchange(ref _next, now + _owner._sweepIntervalTicks, NotStarted);
                return false;
            }

            if (now < next) return false;
            return Interlocked.CompareExchange(ref _next, now + _owner._sweepIntervalTicks, next) == next;
        }
    }
}
