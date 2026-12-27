using System;
using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Moq.AutoMock;
using Tharga.MongoDB.Configuration;
using Tharga.MongoDB.Internals;
using Tharga.MongoDB.Tests.Support;
using Xunit;

namespace Tharga.MongoDB.Tests.Eviction;

/// <summary>
/// #184: each cache drops a dynamic collection's state once it has been idle longer than the idle time, at the next
/// sweep (a later call, at most once a minute), and keeps everything else. No server needed.
/// </summary>
public class CollectionProviderCacheEvictionTests
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);
    private readonly ManualTimeProvider _clock = new();
    private readonly ConcurrentDictionary<string, int> _loads = new();

    private IReadOnlyRepositoryCollection Get(CollectionProviderCache sut, string name, bool withContext = true)
    {
        var context = withContext ? new DatabaseContext { DatabasePart = name } : null;
        return sut.GetCollection(context, _ =>
        {
            _loads.AddOrUpdate(name, 1, (_, n) => n + 1);
            return Mock.Of<IReadOnlyRepositoryCollection>();
        });
    }

    [Fact]
    public void DynamicEntry_IdleLongerThanTheIdleTime_IsLoadedAgain()
    {
        var sut = new CollectionProviderCache(new IdleEviction(IdleTime, _clock));
        var first = Get(sut, "a");

        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        Get(sut, "b");
        var second = Get(sut, "a");

        _loads["a"].Should().Be(2);
        second.Should().NotBeSameAs(first);
    }

    [Fact]
    public void DynamicEntry_UsedWithinTheIdleTime_IsKept()
    {
        var sut = new CollectionProviderCache(new IdleEviction(IdleTime, _clock));
        Get(sut, "a");

        _clock.Advance(TimeSpan.FromMinutes(6));
        Get(sut, "a");
        _clock.Advance(TimeSpan.FromMinutes(6));
        Get(sut, "b");
        Get(sut, "a");

        _loads["a"].Should().Be(1);
    }

    [Fact]
    public void EntryWithoutAContext_IsNeverDropped()
    {
        var sut = new CollectionProviderCache(new IdleEviction(IdleTime, _clock));
        Get(sut, "static", withContext: false);

        _clock.Advance(TimeSpan.FromDays(1));
        Get(sut, "b");
        Get(sut, "static", withContext: false);

        _loads["static"].Should().Be(1);
    }

    [Fact]
    public void EvictionOff_NothingIsDropped()
    {
        var sut = new CollectionProviderCache(new IdleEviction(null, _clock));
        Get(sut, "a");

        _clock.Advance(TimeSpan.FromDays(1));
        Get(sut, "b");
        Get(sut, "a");

        _loads["a"].Should().Be(1);
    }
}

public class CollectionPoolEvictionTests
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);
    private readonly ManualTimeProvider _clock = new();

    private static IMongoCollection<BsonDocument> Driver() => Mock.Of<IMongoCollection<BsonDocument>>();
    private static bool Has(CollectionPool sut, string name) => sut.TryGetCollection<BsonDocument>(name, out _);

    [Fact]
    public void IdleEntryWithARelease_IsReleasedAtTheNextSweep()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        var releases = 0;
        sut.AddCollection("a", Driver(), () => { releases++; return sut.TryRemoveIdle("a"); });
        Has(sut, "a");

        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        Has(sut, "b");

        releases.Should().Be(1);
        Has(sut, "a").Should().BeFalse();
    }

    [Fact]
    public void IdleEntryWithoutARelease_IsKept()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        sut.AddCollection("static", Driver());
        Has(sut, "static");

        _clock.Advance(TimeSpan.FromDays(1));
        Has(sut, "b");

        Has(sut, "static").Should().BeTrue();
    }

    [Fact]
    public void EntryUsedWithinTheIdleTime_IsNotReleased()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        var releases = 0;
        sut.AddCollection("a", Driver(), () => { releases++; return sut.TryRemoveIdle("a"); });
        Has(sut, "a");

        _clock.Advance(TimeSpan.FromMinutes(6));
        Has(sut, "a");
        _clock.Advance(TimeSpan.FromMinutes(6));
        Has(sut, "b");

        releases.Should().Be(0);
        Has(sut, "a").Should().BeTrue();
    }

    [Fact]
    public void ReleaseThatDeclines_KeepsTheEntry_AndIsAskedAgainAtTheNextSweep()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        var releases = 0;
        sut.AddCollection("a", Driver(), () => { releases++; return false; });
        Has(sut, "b");

        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        Has(sut, "b");
        _clock.Advance(TimeSpan.FromMinutes(2));
        Has(sut, "b");

        releases.Should().Be(2);
        Has(sut, "a").Should().BeTrue();
    }

    [Fact]
    public void TryRemoveIdle_RemovesOnlyAnIdleEntry()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        sut.AddCollection("a", Driver(), () => false);

        var fresh = sut.TryRemoveIdle("a");
        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        var idle = sut.TryRemoveIdle("a");

        fresh.Should().BeFalse();
        idle.Should().BeTrue();
        Has(sut, "a").Should().BeFalse();
    }

    [Fact]
    public void AddingTheSameCollectionTwice_StillThrows()
    {
        var sut = new CollectionPool(new IdleEviction(IdleTime, _clock));
        sut.AddCollection("a", Driver(), () => false);

        var act = () => sut.AddCollection("a", Driver(), () => false);

        act.Should().Throw<InvalidOperationException>();
    }
}

public class RepositoryConfigurationCacheEvictionTests
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);
    private static readonly MongoUrl Url = new("mongodb://localhost:27017/Db");
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public void IdleUrlAndConfiguration_AreDroppedAtTheNextSweep()
    {
        var sut = new RepositoryConfigurationCache(new IdleEviction(IdleTime, _clock));
        sut.AddDatabaseUrl("a", Url);
        sut.AddConfiguration("a", new MongoDbConfig());
        sut.TryGetDatabaseUrl("a", out _);
        sut.TryGetConfiguration("a", out _);

        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        sut.TryGetDatabaseUrl("b", out _);
        sut.TryGetConfiguration("b", out _);

        sut.TryGetDatabaseUrl("a", out _).Should().BeFalse();
        sut.TryGetConfiguration("a", out _).Should().BeFalse();
    }

    [Fact]
    public void UrlAndConfigurationUsedWithinTheIdleTime_AreKept()
    {
        var sut = new RepositoryConfigurationCache(new IdleEviction(IdleTime, _clock));
        sut.AddDatabaseUrl("a", Url);
        sut.AddConfiguration("a", new MongoDbConfig());
        sut.TryGetDatabaseUrl("a", out _);
        sut.TryGetConfiguration("a", out _);

        _clock.Advance(TimeSpan.FromMinutes(6));
        sut.TryGetDatabaseUrl("a", out _);
        sut.TryGetConfiguration("a", out _);
        _clock.Advance(TimeSpan.FromMinutes(6));
        sut.TryGetDatabaseUrl("b", out _);
        sut.TryGetConfiguration("b", out _);

        sut.TryGetDatabaseUrl("a", out _).Should().BeTrue();
        sut.TryGetConfiguration("a", out _).Should().BeTrue();
    }

    [Fact]
    public void EvictionOff_KeepsEverything()
    {
        var sut = new RepositoryConfigurationCache(new IdleEviction(null, _clock));
        sut.AddDatabaseUrl("a", Url);
        sut.TryGetDatabaseUrl("a", out _);

        _clock.Advance(TimeSpan.FromDays(1));
        sut.TryGetDatabaseUrl("b", out _);

        sut.TryGetDatabaseUrl("a", out _).Should().BeTrue();
    }
}

public class MongoDbServiceFactoryEvictionTests
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);
    private readonly ManualTimeProvider _clock = new();
    private readonly MongoDbServiceFactory _sut;

    public MongoDbServiceFactoryEvictionTests()
    {
        var mocker = new AutoMocker(MockBehavior.Strict);

        var configurationLoader = new Mock<IRepositoryConfigurationLoader>(MockBehavior.Strict);
        configurationLoader
            .Setup(x => x.GetConfiguration(It.IsAny<Func<DatabaseContext>>()))
            .Returns((Func<DatabaseContext> contextLoader) => Configuration(contextLoader()));
        mocker.Use(configurationLoader.Object);

        var client = new MongoClient("mongodb://localhost:27017");
        var clientProvider = new Mock<IMongoDbClientProvider>(MockBehavior.Strict);
        clientProvider.Setup(x => x.GetClient(It.IsAny<MongoUrl>())).Returns(client);
        mocker.Use(clientProvider);

        mocker.Use((IExecuteLimiter)new ExecuteLimiter(Mock.Of<IOptions<ExecuteLimiterOptions>>(x => x.Value == new ExecuteLimiterOptions()), null));
        mocker.Use(new Mock<ICollectionPool>(MockBehavior.Loose));
        mocker.Use(new Mock<IInitiationLibrary>(MockBehavior.Loose));

        _sut = mocker.CreateInstance<MongoDbServiceFactory>();
    }

    private static IRepositoryConfigurationInternal Configuration(DatabaseContext context)
    {
        var databaseName = string.IsNullOrEmpty(context?.DatabasePart) ? "Tharga_Evict" : $"Tharga_Evict_{context.DatabasePart}";
        var configuration = new Mock<IRepositoryConfigurationInternal>(MockBehavior.Strict);
        configuration.Setup(x => x.GetDatabaseUrl()).Returns(new MongoUrl($"mongodb://localhost:27017/{databaseName}"));
        configuration.Setup(x => x.GetDatabaseContext()).Returns(context);
        configuration.Setup(x => x.GetConfigurationName()).Returns("Default");
        return configuration.Object;
    }

    private IMongoDbService Get(string part) => _sut.GetMongoDbService(() => new DatabaseContext { DatabasePart = part });

    [Fact]
    public void ServiceForAPartDatabase_IdleLongerThanTheIdleTime_IsCreatedAgain()
    {
        _sut.Eviction = new IdleEviction(IdleTime, _clock);
        var first = Get("a");

        _clock.Advance(IdleTime + TimeSpan.FromMinutes(1));
        Get("b");
        var second = Get("a");

        second.Should().NotBeSameAs(first);
    }

    [Fact]
    public void ServiceUsedWithinTheIdleTime_IsKept()
    {
        _sut.Eviction = new IdleEviction(IdleTime, _clock);
        var first = Get("a");

        _clock.Advance(TimeSpan.FromMinutes(6));
        Get("a");
        _clock.Advance(TimeSpan.FromMinutes(6));
        Get("b");
        var second = Get("a");

        second.Should().BeSameAs(first);
    }

    [Fact]
    public void ServiceWithoutAPart_IsKept()
    {
        _sut.Eviction = new IdleEviction(IdleTime, _clock);
        var first = Get(null);

        _clock.Advance(TimeSpan.FromDays(1));
        Get("b");
        var second = Get(null);

        second.Should().BeSameAs(first);
    }

    [Fact]
    public void EvictionOff_ServiceIsKept()
    {
        var first = Get("a");

        _clock.Advance(TimeSpan.FromDays(1));
        Get("b");
        var second = Get("a");

        second.Should().BeSameAs(first);
    }
}
