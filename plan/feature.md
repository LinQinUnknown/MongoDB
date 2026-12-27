# Feature: caches that grow with every database part (GitHub #184)

Branch: `feature/dynamic-database-cache`, from `origin/master` (`9d49a88`). Version: decided at step 3. A new public
option is additive (minor bump, 2.26 -> 2.27); internal changes only would be a patch.

## Goal

A host that uses `DatabasePart` (per tenant, per customer, per day) keeps something in memory for every part it has
ever used, for the life of the process. The issue names two caches; reading the code finds more, all keyed by
part, database or collection, and none ever evicted:

| Cache | Keyed by | Holds |
|---|---|---|
| `MongoDbServiceFactory._databaseDbServices` (the issue) | database URL | `MongoDbService` (an `IMongoDatabase`, refs to shared services) |
| `CollectionProviderCache` (the issue) | collection type, name, part, configuration | the collection instance |
| `RepositoryConfigurationInternal` database-URL cache | environment, configuration, collection, part | `MongoUrl` |
| `CollectionPool` | full collection name | the driver's `IMongoCollection<T>` |
| `DiskRepositoryCollectionBase._fetchLocks`, `_autoFetchSizeCache` (static) | full collection name | a `SemaphoreSlim`, an int |
| `InitiationLibrary` | server, database, collection | initiation and index state |

The `MongoClient` is shared per server, so no connection pool grows per part. A part can land in the database name
(a new database per part) or only in the collection name (the sample's `Stockholm_Weather`). The second shape grows
every cache except the service factory's.

Fix it with a real decision on what to cache for parts, not by restoring the old hard-coded `useCache` flag.

## Scope

1. **Measure first.** Use a temporary probe, not committed, against the local MongoDB. Use 1,000 parts in each of
   the two shapes, with one read each through `ICollectionProvider`. A read of a collection that does not exist
   creates nothing on the server under the default `CreateOnAdd`, so nothing needs cleaning up. Report:
   - the memory retained per part (full GC before and after);
   - the entries each cache gained;
   - the time to resolve a collection, with and without the cache.
2. **Decide with the user, using the numbers.** The options:
   - **Idle eviction for part entries (tentative recommendation).** Entries made for a context with a
     `DatabasePart` are dropped once unused for an idle time. One option sets the idle time, with a sensible
     default; `null` turns eviction off. Entries without a part stay cached forever, since those are a fixed set.
     It covers every cache in the table, so memory actually comes back. Points to get right:
     - Evicting the pool entry and fetch lock must not let two fetches race into `CollectionPool.AddCollection`,
       which throws on a duplicate.
     - Evicting the initiation state means a part's indexes are assured again on its next use after idling. That
       is one extra round trip per collection, and it also picks up an index dropped by hand.
     - A caller still holding an evicted collection instance keeps working, but gets a fresh instance next time.
   - **Bounded count (LRU).** The same coverage, but capped by number of entries instead of time. Easier to reason
     about memory, but the right cap depends on the host, and a busy host evicts parts that are still in use.
   - **No cache for parts.** A new collection instance on every `GetCollection`. Nothing grows from the collection
     provider, but every request pays for construction, and the pool, lock and initiation entries still grow
     unless they are changed too.
   - **Document only.** If the measured cost is small enough, say so in the README with the numbers, and add
     nothing.
3. Implement the chosen option, tests first.

## Decision (step 3, 2026-12-27): idle eviction

Measured per part and collection type: 5.6 KB retained with the part in the database name, 4.6 KB with it in the
collection name, plus 3.2 KB in the monitor's lists (see plan notes). Chosen: idle eviction, default one hour.

- **Option** `DatabaseOptions.DynamicCollectionIdleTime` (`TimeSpan?`, default one hour). `null` or zero keeps
  everything for the life of the process, as now. It binds from `MongoDB:DynamicCollectionIdleTime` like the other
  options. This is additive, so it releases as 2.27.0 (`MAJOR_MINOR` 2.26 -> 2.27).
- **Dynamic** means a collection built with a `DatabaseContext`, that is, resolved through `ICollectionProvider` with a
  context. This covers both shapes, including a per-tenant collection name with no `DatabasePart`. Collections
  without a context are never evicted.
- **One clock** (`Internals/IdleEviction`, a singleton holding the idle time and a `TimeProvider`). Each cache sweeps
  on the calling thread at most once per sweep interval (the idle time, capped at one minute). There is no background
  thread: sweeps happen while the host is in use.
- **Per cache:**
  - **Collection provider cache:** an entry is touched on every `GetCollection` and dropped when it is dynamic and
    idle. A caller holding the old instance keeps working with it.
  - **Per collection, as one unit:** the pool entry, fetch lock, fetch size and initiation state. Touched on every
    operation (the pool lookup at the start of `FetchCollectionAsync`) and dropped when dynamic and idle.
    - The drop happens under the collection's fetch lock, taken without waiting, and is skipped if a fetch holds it.
    - A collection with recorded index failures is kept, so the unique-index health check keeps reporting it.
    - `FetchCollectionAsync` checks, after taking its lock, that the lock is still the current one. So a lock evicted
      while a caller waited for it cannot let two fetches into the critical section at once. Today that would make
      the second `AddCollection` throw.
  - **Service factory:** the service for a database named from a `DatabasePart` is dropped when idle.
  - **Database-URL cache:** any idle entry is dropped; it is rebuilt on demand without a server call.
- A part that comes back after eviction pays its first read again: one round trip to check the collection, its
  indexes assured again, and the startup clean if that is configured. That is the same work as after a restart.
- Public interfaces (`ICollectionProviderCache`, `IInitiationLibrary`) get no new members. The new code is internal,
  on the concrete classes.

## Out of scope

- The monitor's own lists (collections seen, call counts). Listing every collection the process has used is their
  purpose, and they already have their own reset. They are measured for information only.
- The `MongoClient` cache (one per server and credentials, not per part).

## Acceptance criteria

- With the default, a dynamic collection unused for longer than the idle time loses its entry in every cache in the
  table once any later call sweeps. The entry counts go back to the baseline, and the step 2 probe shows the memory
  coming back.
- A dynamic collection used within the idle time keeps everything. A collection without a context is never evicted.
  With the option `null`, nothing is evicted.
- A collection that comes back after eviction works, and is initiated again exactly once, including under
  concurrent first use. A fetch lock evicted while a caller waited on it never lets two fetches add the same
  collection.
- A collection with a recorded index failure is not evicted.
- README: the multi-tenant section says what is cached per collection and for how long, with the option. XML docs on
  the option.
- Full suite and CI set green; build 0 warnings.
