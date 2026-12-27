using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Disk;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests.Eviction;

/// <summary>
/// #184 end to end, on the local MongoDB through a real <c>AddMongoDB</c> host: a dynamic collection (one per
/// <see cref="DatabaseContext.DatabasePart"/>) that is idle for longer than
/// <see cref="DatabaseOptions.DynamicCollectionIdleTime"/> loses its state in every cache, and comes back working.
/// </summary>
[Collection("Sequential")]
public class DynamicCollectionEvictionTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PastIdle = TimeSpan.FromMinutes(61);

    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly ManualTimeProvider _clock = new();
    private IHost _host;

    private string Prefix => $"Tharga_Evict_{_tag}";
    private string Part(string name) => $"{_tag}{name}";

    public record EvictEntity : EntityBase
    {
        public string Data { get; init; }
    }

    public class PartCollection : DiskRepositoryCollectionBase<EvictEntity>
    {
        public static readonly ConcurrentDictionary<string, int> Initiations = new();
        public static Func<Task> InitGate;

        public PartCollection(IMongoDbServiceFactory mongoDbServiceFactory, ILogger<PartCollection> logger, DatabaseContext databaseContext)
            : base(mongoDbServiceFactory, logger, databaseContext)
        {
        }

        protected override async Task InitAsync(IMongoCollection<EvictEntity> collection)
        {
            Initiations.AddOrUpdate(DatabaseName, 1, (_, n) => n + 1);
            var gate = InitGate;
            if (gate != null) await gate();
            await base.InitAsync(collection);
        }
    }

    private IServiceProvider Start(bool evictionOff = false)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.AddMongoDB(o =>
        {
            o.AutoRegisterRepositories = false;
            o.AutoRegisterCollections = false;
            o.Monitor.Enabled = false;
            if (evictionOff) o.DynamicCollectionIdleTime = null;
            o.ConnectionStringLoader = (_, _) => Task.FromResult<ConnectionString>($"mongodb://localhost:27017/{Prefix}{{part}}");
        });
        _host = builder.Build();
        _host.UseMongoDB(o => { o.WaitToComplete = true; });
        return _host.Services;
    }

    private static PartCollection Collection(IServiceProvider sp, string part)
    {
        return sp.GetRequiredService<ICollectionProvider>().GetCollection<PartCollection, EvictEntity, ObjectId>(part == null ? null : new DatabaseContext { DatabasePart = part });
    }

    private static Task Use(IServiceProvider sp, string part) => Collection(sp, part).CountAsync(x => true);

    /// <summary>Entries whose key contains <paramref name="marker"/>, per cache.</summary>
    private static Dictionary<string, int> State(IServiceProvider sp, string marker)
    {
        var fetchType = typeof(DiskRepositoryCollectionBase<EvictEntity, ObjectId>);
        return new Dictionary<string, int>
        {
            ["provider cache"] = Keys(sp.GetRequiredService<ICollectionProviderCache>(), "_cache", marker),
            ["database URLs"] = Keys(sp.GetRequiredService<RepositoryConfigurationCache>(), "_databaseUrls", marker),
            ["service factory"] = Keys(sp.GetRequiredService<IMongoDbServiceFactory>(), "_databaseDbServices", marker),
            ["collection pool"] = Keys(sp.GetRequiredService<ICollectionPool>(), "_collections", marker),
            ["initiation"] = Keys(sp.GetRequiredService<IInitiationLibrary>(), "_initiated", marker),
            ["fetch locks"] = Keys(null, "_fetchLocks", marker, fetchType),
            ["fetch sizes"] = Keys(null, "_autoFetchSizeCache", marker, fetchType),
        };
    }

    private static int Keys(object owner, string field, string marker, Type staticType = null)
    {
        var type = staticType ?? owner.GetType();
        var flags = BindingFlags.NonPublic | (staticType == null ? BindingFlags.Instance : BindingFlags.Static);
        var dictionary = (IDictionary)type.GetField(field, flags)!.GetValue(owner);
        return dictionary!.Keys.Cast<string>().Count(x => x.Contains(marker));
    }

    private static ConcurrentDictionary<string, SemaphoreSlim> FetchLocks()
    {
        return (ConcurrentDictionary<string, SemaphoreSlim>)typeof(DiskRepositoryCollectionBase<EvictEntity, ObjectId>).GetField("_fetchLocks", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task IdlePart_LosesItsStateInEveryCache_WhenAnotherPartIsUsed()
    {
        var sp = Start();
        await Use(sp, Part("a"));
        var before = State(sp, Part("a"));

        _clock.Advance(PastIdle);
        await Use(sp, Part("b"));

        before.Should().AllSatisfy(x => x.Value.Should().BeGreaterThan(0, $"{x.Key} should hold the part before it idles"));
        State(sp, Part("a")).Should().AllSatisfy(x => x.Value.Should().Be(0, $"{x.Key} should have dropped the idle part"));
        State(sp, Part("b")).Should().AllSatisfy(x => x.Value.Should().BeGreaterThan(0, $"{x.Key} should hold the part in use"));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task PartUsedWithinTheIdleTime_KeepsItsCollectionState()
    {
        var sp = Start();
        await Use(sp, Part("a"));

        _clock.Advance(TimeSpan.FromMinutes(40));
        await Use(sp, Part("a"));
        _clock.Advance(TimeSpan.FromMinutes(40));
        await Use(sp, Part("b"));

        // The database URL and service are looked up only when a collection is built, so after 80 minutes they may
        // go; the collection holds its own service. Its per-collection state must stay.
        var state = State(sp, Part("a"));
        foreach (var cache in new[] { "provider cache", "collection pool", "initiation", "fetch locks", "fetch sizes" })
            state[cache].Should().BeGreaterThan(0, $"{cache} should keep a part used within the idle time");
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task PartThatComesBack_WorksAndIsInitiatedAgain()
    {
        var sp = Start();
        var collection = Collection(sp, Part("a"));
        await collection.AddAsync(new EvictEntity { Data = "kept in the database" });
        var databaseName = collection.DatabaseName;

        _clock.Advance(PastIdle);
        await Use(sp, Part("b"));
        var items = await Collection(sp, Part("a")).GetAsync(x => true).ToArrayAsync();

        items.Should().ContainSingle().Which.Data.Should().Be("kept in the database");
        PartCollection.Initiations[databaseName].Should().Be(2);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task CollectionWithAnIndexFailure_IsKept()
    {
        var sp = Start();
        await Use(sp, Part("a"));
        var library = sp.GetRequiredService<IInitiationLibrary>();
        var info = ((IDictionary)library.GetType().GetField("_initiated", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(library))!
            .Values.Cast<InitiationInfo>().Single(x => x.DatabaseName.Contains(Part("a")));
        library.AddFailedInitiateIndex(info.ServerName, info.DatabaseName, info.CollectionName, IndexFailOperation.Create, "IX_Test", "test failure");

        _clock.Advance(PastIdle);
        await Use(sp, Part("b"));

        var state = State(sp, Part("a"));
        state["collection pool"].Should().Be(1);
        state["initiation"].Should().Be(1);
        library.GetFailedIndices(info.ServerName, info.DatabaseName, info.CollectionName).Should().ContainSingle();
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task CollectionWithoutAContext_IsNeverDropped()
    {
        var sp = Start();
        var first = Collection(sp, null);
        await first.CountAsync(x => true);
        var marker = $"{Prefix}.";
        var before = State(sp, marker);

        _clock.Advance(PastIdle);
        await Use(sp, Part("b"));

        Collection(sp, null).Should().BeSameAs(first);
        var after = State(sp, marker);
        foreach (var cache in new[] { "collection pool", "initiation", "fetch locks", "fetch sizes" })
            after[cache].Should().Be(before[cache], $"{cache} should keep a collection built without a context").And.BeGreaterThan(0);
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task EvictionOff_KeepsEverything()
    {
        var sp = Start(evictionOff: true);
        await Use(sp, Part("a"));

        _clock.Advance(TimeSpan.FromDays(1));
        await Use(sp, Part("b"));

        State(sp, Part("a")).Should().AllSatisfy(x => x.Value.Should().BeGreaterThan(0, $"{x.Key} should keep everything with eviction off"));
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task ConcurrentFirstUseAfterEviction_InitiatesOnce()
    {
        var sp = Start();
        await Use(sp, Part("a"));
        var databaseName = Collection(sp, Part("a")).DatabaseName;

        for (var round = 1; round <= 3; round++)
        {
            _clock.Advance(PastIdle);
            await Use(sp, Part($"other{round}"));

            await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => Use(sp, Part("a"))))).WaitAsync(Timeout);

            PartCollection.Initiations[databaseName].Should().Be(1 + round);
        }
    }

    [Fact]
    [Trait("Category", "Database")]
    public async Task FetchLockDroppedWhileACallerWaits_DoesNotLetTwoFetchesAddTheCollection()
    {
        var sp = Start();
        var collection = Collection(sp, Part("race"));
        var fullName = $"{collection.ConfigurationName ?? Constants.DefaultConfigurationName}.{collection.DatabaseName}.{collection.CollectionName}";
        var locks = FetchLocks();
        var dropped = locks.GetOrAdd(fullName, _ => new SemaphoreSlim(1, 1));
        await dropped.WaitAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PartCollection.InitGate = async () =>
        {
            entered.TrySetResult();
            await proceed.Task;
        };

        try
        {
            // A fetch waits on the lock, which is then dropped, as a sweep does; a second fetch takes a new lock and
            // starts initiating.
            var waiting = Task.Run(() => collection.CountAsync(x => true));
            await Task.Delay(300);
            locks.TryRemove(new KeyValuePair<string, SemaphoreSlim>(fullName, dropped)).Should().BeTrue();
            var initiating = Task.Run(() => collection.CountAsync(x => true));
            await entered.Task.WaitAsync(Timeout);

            dropped.Release();
            await Task.WhenAny(waiting, Task.Delay(500));
            proceed.TrySetResult();
            var act = () => Task.WhenAll(waiting, initiating).WaitAsync(Timeout);

            await act.Should().NotThrowAsync("a caller woken on a dropped lock must take the current one");
            PartCollection.Initiations[collection.DatabaseName].Should().Be(1);
        }
        finally
        {
            PartCollection.InitGate = null;
            proceed.TrySetResult();
        }
    }

    public void Dispose()
    {
        _host?.Dispose();
        var client = new MongoClient("mongodb://localhost:27017");
        foreach (var name in client.ListDatabaseNames().ToList().Where(x => x.StartsWith(Prefix)))
            client.DropDatabase(name);
    }
}
