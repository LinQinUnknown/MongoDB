using MongoDB.Driver;

namespace Tharga.MongoDB;

internal interface ICollectionPool
{
    /// <param name="fullName">Configuration, database and collection name.</param>
    /// <param name="collection">The driver's collection.</param>
    /// <param name="release">
    /// For a dynamic collection, drops its state when it has been idle (#184): called by a sweep, it removes the entry
    /// with <see cref="TryRemoveIdle"/> and returns whether it did. <c>null</c> for a collection that is never dropped.
    /// </param>
    void AddCollection<TEntity>(string fullName, TEntity collection, System.Func<bool> release = null);

    /// <summary>Removes the entry only if it is still idle, so an entry used since the sweep began is kept.</summary>
    bool TryRemoveIdle(string fullName);
    bool TryGetCollection<TEntity>(string fullName, out IMongoCollection<TEntity> collection);
}