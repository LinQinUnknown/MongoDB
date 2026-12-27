using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Tharga.MongoDB.Internals;

internal class CollectionProviderCache : ICollectionProviderCache
{
    private readonly ConcurrentDictionary<string, Entry> _cache = new();
    private readonly IdleEviction _eviction;
    private readonly IdleEviction.SweepGate _gate;

    public CollectionProviderCache()
        : this(IdleEviction.Never)
    {
    }

    internal CollectionProviderCache(IdleEviction eviction)
    {
        _eviction = eviction;
        _gate = eviction.CreateGate();
    }

    public TCollection GetCollection<TCollection>(DatabaseContext databaseContext, Func<DatabaseContext, TCollection> loader)
        where TCollection : IReadOnlyRepositoryCollection
    {
        var key = $"{typeof(TCollection).FullName}.{databaseContext?.CollectionName}.{databaseContext?.DatabasePart}.{databaseContext?.ConfigurationName?.Value}";

        //NOTE: One Lazy per key, so the loader runs once per key and concurrent callers wait for that one instance. A lock per key, not one for the whole cache, so a loader that resolves another collection cannot deadlock.
        var entry = _cache.GetOrAdd(key, _ => new Entry(new Lazy<object>(() => loader.Invoke(databaseContext), LazyThreadSafetyMode.ExecutionAndPublication), databaseContext != null, _eviction.Now()));

        if (_eviction.Enabled)
        {
            Volatile.Write(ref entry.LastUsed, _eviction.Now());
            if (_gate.TryOpen()) Sweep();
        }

        try
        {
            return (TCollection)entry.Value.Value;
        }
        catch
        {
            //NOTE: A failed load is not cached; the next call tries again.
            _cache.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            throw;
        }
    }

    /// <summary>
    /// Drops dynamic collections (built with a context) unused for the idle time (#184). A caller still holding one
    /// keeps using it; the next <see cref="GetCollection{TCollection}"/> builds a new one.
    /// </summary>
    private void Sweep()
    {
        foreach (var item in _cache)
        {
            if (item.Value.Evictable && _eviction.IsIdle(Volatile.Read(ref item.Value.LastUsed)))
                _cache.TryRemove(item);
        }
    }

    private sealed class Entry
    {
        public Entry(Lazy<object> value, bool evictable, long lastUsed)
        {
            Value = value;
            Evictable = evictable;
            LastUsed = lastUsed;
        }

        public Lazy<object> Value { get; }
        public bool Evictable { get; }
        public long LastUsed;
    }
}
