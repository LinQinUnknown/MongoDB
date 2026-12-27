using System.Collections.Concurrent;
using System.Threading;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;

namespace Tharga.MongoDB.Internals;

/// <summary>
/// Resolved configurations and database URLs, one instance per service provider. It was static, keyed without the
/// connection string, so two service providers in one process shared URLs (#211).
/// <para>
/// Keys include the collection name and database part, so a host with dynamic collections adds entries for every
/// part it uses. Entries unused for the idle time are dropped (#184); both are rebuilt on demand from configuration,
/// without a server call.
/// </para>
/// </summary>
internal sealed class RepositoryConfigurationCache
{
    private readonly ConcurrentDictionary<string, Entry<MongoDbConfig>> _configurations = new();
    private readonly ConcurrentDictionary<string, Entry<MongoUrl>> _databaseUrls = new();
    private readonly IdleEviction _eviction;
    private readonly IdleEviction.SweepGate _configurationGate;
    private readonly IdleEviction.SweepGate _databaseUrlGate;

    public RepositoryConfigurationCache()
        : this(IdleEviction.Never)
    {
    }

    public RepositoryConfigurationCache(IdleEviction eviction)
    {
        _eviction = eviction;
        _configurationGate = eviction.CreateGate();
        _databaseUrlGate = eviction.CreateGate();
    }

    public bool TryGetConfiguration(string key, out MongoDbConfig configuration) => TryGet(_configurations, _configurationGate, key, out configuration);
    public void AddConfiguration(string key, MongoDbConfig configuration) => _configurations.TryAdd(key, new Entry<MongoDbConfig>(configuration, _eviction.Now()));
    public bool TryGetDatabaseUrl(string key, out MongoUrl url) => TryGet(_databaseUrls, _databaseUrlGate, key, out url);
    public void AddDatabaseUrl(string key, MongoUrl url) => _databaseUrls.TryAdd(key, new Entry<MongoUrl>(url, _eviction.Now()));

    private bool TryGet<T>(ConcurrentDictionary<string, Entry<T>> cache, IdleEviction.SweepGate gate, string key, out T value)
    {
        var found = cache.TryGetValue(key, out var entry);
        value = found ? entry.Value : default;

        if (_eviction.Enabled)
        {
            if (found) Volatile.Write(ref entry.LastUsed, _eviction.Now());
            if (gate.TryOpen())
            {
                foreach (var item in cache)
                {
                    if (_eviction.IsIdle(Volatile.Read(ref item.Value.LastUsed))) cache.TryRemove(item);
                }
            }
        }

        return found;
    }

    private sealed class Entry<T>
    {
        public Entry(T value, long lastUsed)
        {
            Value = value;
            LastUsed = lastUsed;
        }

        public T Value { get; }
        public long LastUsed;
    }
}
