using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using MongoDB.Driver;
using Tharga.MongoDB.Internals;

namespace Tharga.MongoDB;

internal class CollectionPool : ICollectionPool
{
    private readonly ConcurrentDictionary<string, Entry> _collections = new();
    private readonly IdleEviction _eviction;
    private readonly IdleEviction.SweepGate _gate;

    public CollectionPool()
        : this(IdleEviction.Never)
    {
    }

    public CollectionPool(IdleEviction eviction)
    {
        _eviction = eviction;
        _gate = eviction.CreateGate();
    }

    public void AddCollection<TEntity>(string fullName, TEntity collection, Func<bool> release = null)
    {
        if (!_collections.TryAdd(fullName, new Entry(collection, release, _eviction.Now()))) throw new InvalidOperationException($"Cannot add collection '{fullName}' to the collection pool, it has already been added. This call should be protected and thread safe. Something is wrong in the Tharga.MongoDB package.");
    }

    /// <summary>
    /// Every operation looks its collection up here first, so this is where use is recorded and where idle dynamic
    /// collections are released (#184).
    /// </summary>
    public bool TryGetCollection<TEntity>(string fullName, out IMongoCollection<TEntity> collection)
    {
        collection = default;
        var found = _collections.TryGetValue(fullName, out var entry);
        if (found) collection = (IMongoCollection<TEntity>)entry.Collection;

        if (_eviction.Enabled)
        {
            if (found) Volatile.Write(ref entry.LastUsed, _eviction.Now());
            if (_gate.TryOpen()) Sweep();
        }

        return found;
    }

    public bool TryRemoveIdle(string fullName)
    {
        return _collections.TryGetValue(fullName, out var entry)
               && _eviction.IsIdle(Volatile.Read(ref entry.LastUsed))
               && _collections.TryRemove(new KeyValuePair<string, Entry>(fullName, entry));
    }

    /// <summary>
    /// Asks each idle dynamic collection to release its state. The release removes the entry itself, under the
    /// collection's fetch lock, and declines while a fetch holds it or while the collection has index failures.
    /// </summary>
    private void Sweep()
    {
        foreach (var item in _collections)
        {
            if (item.Value.Release != null && _eviction.IsIdle(Volatile.Read(ref item.Value.LastUsed)))
                item.Value.Release();
        }
    }

    private sealed class Entry
    {
        public Entry(object collection, Func<bool> release, long lastUsed)
        {
            Collection = collection;
            Release = release;
            LastUsed = lastUsed;
        }

        public object Collection { get; }
        public Func<bool> Release { get; }
        public long LastUsed;
    }
}
