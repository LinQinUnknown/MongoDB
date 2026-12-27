# Plan: caches that grow with every database part (#184)

## Steps

- [x] 0. Confirm this plan with the user (the issue exists: #184); no code before this
- [x] 1. NuGet pass: `dotnet outdated`, expect only the known baseline (driver held for #158)
- [x] 2. Measure with a temporary probe, not committed: 1,000 parts with the part in the database name and 1,000
       with it in the collection name, one read each. Record the memory retained per part, the entries per cache,
       and the cost of resolving a collection with and without the cache
- [x] 3. Decision with the user on the numbers: idle eviction (tentative), LRU, no cache for parts, or document only.
       Settle the option name and default, which caches it covers, the version, and the final acceptance criteria
- [x] 4. Tests, red first, for the chosen behaviour, including concurrent first use of one part
- [x] 5. Implement
- [x] 6. Verify: full suite, CI set, build warnings, samples compile; repeat the step 2 measurement to show the
       memory coming back
- [x] 7. Docs: README multi-tenant / `DatabasePart` section, XML docs for any new option
- [~] 8. Close-out: archive to `done/dynamic-database-cache.md` with an Outcome, Done entry in `planned/README.md`,
       `git rm -r plan`, push and open the PR (after the user's go-ahead)

## Notes

- Step 0: plan written and confirmed 2026-12-27. Reading the code found four more caches that grow per part besides the two
  named in the issue: the database-URL cache, the collection pool, the static fetch-lock and fetch-size maps, and
  the initiation library. The monitor's lists are left out on purpose.
- Step 1: `dotnet outdated` shows the known baseline only.
- Step 2: probe (real `AddMongoDB` host, local MongoDB, net10.0 Release, one process per case, each run twice and
  agreeing). 1,000 parts, one `CountAsync` each on a collection that does not exist (nothing created on the server).
  Per part and collection type:
  - Part in the database name: 5.6 KB retained without the monitor, 8.9 KB with it.
  - Part in the collection name: 4.6 KB without the monitor, 7.8 KB with it. The monitor's lists add about 3.2 KB.
  - Entries: +1 per part in the provider cache, URL cache, collection pool, initiation library, fetch locks and
    fetch sizes; +1 in the service factory only when the part is in the database name.
  - Resolving a collection: cache hit about 1 us; a new instance 15-70 us and 1.7-2.6 KB. The first read of a new
    part takes 1.5-5 ms (server round trips), and that is what a part coming back after eviction pays again.
  The probe is kept outside the repository at `scratchpad/ProbeDynamicPartCacheTests.cs` for step 6; never commit it.
- Found while reading, not part of #184: `RepositoryCollectionBase.DatabasePart` returns
  `_databaseContext?.CollectionName` (since 2023), so a collection reading its own `DatabasePart` gets the collection
  name. The samples set `CollectionName` in the context instead, so they are not affected. Also relevant here: a
  per-tenant collection name can come without any `DatabasePart` (the sample's `{city}_Weather`), so "has a part" is
  not enough to tell a dynamic entry.
- Step 3: the user chose idle eviction with a one-hour default (2026-12-27). Design in feature.md under "Decision".
  Constraints found while designing: `AssureIndexAsync` throws without initiation state, so that state goes only
  together with the pool entry; the unique-index health check reads failures from it, so a collection with failures
  is kept; `ICollectionProviderCache` and `IInitiationLibrary` are public, so nothing is added to them.
- Step 4: tests in `Tharga.MongoDB.Tests/Eviction/` (37, net10.0), with `Support/ManualTimeProvider`.
  - `IdleEvictionTests` (10, no server): the default, bind and null cases, the idle check, the sweep interval and
    the gate.
  - `CacheEvictionTests.cs` (17, no server): the provider cache, collection pool, configuration/URL cache and
    service factory, each covering dropped, kept when used, kept without a context or part, and eviction off.
  - `DynamicCollectionEvictionTests` (8, Database, real host): every cache together, kept within the idle time, a
    part that comes back, an index failure kept, a collection without a context kept, eviction off, concurrent first
    use after eviction, and a fetch lock dropped while a caller waits.
  - Stubs: the option, `IdleEviction` (never idle, the gate never opens), constructor overloads, a
    `release`/`TryRemoveIdle` on the pool, `MongoDbServiceFactory.Eviction`, and the configuration cache behind
    methods. Wired in `AddMongoDB`.
  - Red: 16 of 37 failed, all for the expected reason. The lock-race test failed with the real bug ("Cannot add
    collection ... already been added"). The 21 that pass are the guards for what must not change.
- Step 5: implemented as designed.
  - `IdleEviction` with its `SweepGate`. Each cache keeps a last-used timestamp per entry: the provider cache, the
    configuration/URL cache, the service factory and the collection pool.
  - `DiskRepositoryCollectionBase`: `AcquireFetchLockAsync` (re-checks the lock is current) and `CreateRelease` /
    `Release`.
  - Green: 37 of 37, three repeats on net10.0, and net11.0.
  - Mutations: ignoring index failures, a release for collections without a context, every provider entry evictable,
    every service evictable, and not recording use in the pool each turn the matching guard red. Releasing while a
    fetch holds the lock is not caught; it is defence in depth behind the lock-currency check, and no test can reach
    it without that check.
- Step 7 (done ahead of step 6's results):
  - README: a "State kept per tenant" paragraph under the multi-tenant `ICollectionProvider` example, covering what is
    cached, the option and its default, what is kept, and the appsettings form.
  - XML docs on `DynamicCollectionIdleTime`. The docs site has no options page, and the API reference picks up the
    XML.
  - `MAJOR_MINOR` 2.26 -> 2.27 in `build.yml`.
- Step 6:
  - Release build: 0 warnings, samples included.
  - Full suite: 1110 per framework (1073 + 37), 1110 passed, 8 skipped. CI set: 664 per framework (635 + 29), all
    passed.
  - Probe repeated, with a test clock moved 61 minutes and then one new part used. Every cache went back below its
    starting count; the 5 warm-up parts went too.
    - Monitor off: 5.9 KB per part before, 0.5 KB after.
    - Monitor on: 9.1 KB before, 6.8 KB after eviction, and 4.7 KB once 1,200 more calls had rolled the monitor's
      last-1,000 call history. Those calls hold filter and explain delegates that capture the collection; the history
      is bounded.
    - The rest with the monitor on is its own per-collection lists (collection list, call counts). They grow per
      collection seen and are out of scope here, to be filed as their own issue. The 0.5 KB left without the
      monitor was not traced: no cache entry remains.
  - The probe is back in the scratchpad; it was never committed.
