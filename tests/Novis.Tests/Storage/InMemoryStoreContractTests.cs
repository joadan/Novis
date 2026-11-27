using Novis.Storage.Contracts;
using Novis.Storage.InMemory;

namespace Novis.Tests.Storage;

public sealed class InMemoryJobStoreTests : JobStoreContract
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => InMemoryStores.Create(time);
}

public sealed class InMemoryJobEventStoreTests : JobEventStoreContract
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => InMemoryStores.Create(time);
}

public sealed class InMemoryJobHistoryStoreTests : JobHistoryStoreContract
{
    protected override ValueTask<StoreSet> CreateStoresAsync(TimeProvider time) => InMemoryStores.Create(time);
}

internal static class InMemoryStores
{
    public static ValueTask<StoreSet> Create(TimeProvider time)
    {
        InMemoryJobStore store = new(time);
        return ValueTask.FromResult(new StoreSet(store, store.Events, new InMemoryJobHistoryStore()));
    }
}
