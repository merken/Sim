using System.Collections.Concurrent;

namespace Sim.Api.Auth;

public interface IFakeAuthProvidersStore
{
    Task<IReadOnlyList<FakeAuthProvider>> GetAll(CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the first provider (oldest first) that matches type, optional tenant, and optional client id.
    /// Matching is case-insensitive.
    /// </summary>
    Task<FakeAuthProvider?> Find(
        string? tenant,
        string? clientId,
        AuthProviderType providerType,
        CancellationToken cancellationToken = default
    );

    /// <summary>Finds all providers of one type, optionally limited to one tenant.</summary>
    Task<IReadOnlyList<FakeAuthProvider>> FindAll(
        string? tenant,
        AuthProviderType providerType,
        CancellationToken cancellationToken = default
    );

    Task<FakeAuthProvider?> TryGet(Guid id, CancellationToken cancellationToken = default);

    Task<Guid> Add(FakeAuthProvider provider, CancellationToken cancellationToken = default);

    Task Delete(Guid id, CancellationToken cancellationToken = default);

    Task DeleteAll(CancellationToken cancellationToken = default);

    int Count { get; }
}

public class FakeAuthProvidersStore : IFakeAuthProvidersStore
{
    private readonly ConcurrentDictionary<Guid, FakeAuthProvider> _providers = new();

    public int Count => _providers.Count;

    public Task<IReadOnlyList<FakeAuthProvider>> GetAll(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult<IReadOnlyList<FakeAuthProvider>>(Array.Empty<FakeAuthProvider>());

        IReadOnlyList<FakeAuthProvider> result = _providers.Values.OrderBy(p => p.Added).ToList();
        return Task.FromResult(result);
    }

    public Task<FakeAuthProvider?> Find(
        string? tenant,
        string? clientId,
        AuthProviderType providerType,
        CancellationToken cancellationToken = default
    )
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult<FakeAuthProvider?>(null);

        FakeAuthProvider? result = Query(tenant, clientId, providerType).FirstOrDefault();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<FakeAuthProvider>> FindAll(
        string? tenant,
        AuthProviderType providerType,
        CancellationToken cancellationToken = default
    )
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult<IReadOnlyList<FakeAuthProvider>>(Array.Empty<FakeAuthProvider>());

        IReadOnlyList<FakeAuthProvider> result = _providers
            .Values.Where(p => p.ProviderType == providerType)
            .Where(p => tenant is null || string.Equals(p.Tenant, tenant, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Added)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<FakeAuthProvider?> TryGet(Guid id, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult<FakeAuthProvider?>(null);

        FakeAuthProvider? result = _providers.TryGetValue(id, out var provider) ? provider : null;
        return Task.FromResult(result);
    }

    public async Task<Guid> Add(FakeAuthProvider provider, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Guid.Empty;

        _providers.TryAdd(provider.Id, provider);
        await Task.CompletedTask;
        return provider.Id;
    }

    public async Task Delete(Guid id, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        _providers.TryRemove(id, out _);
        await Task.CompletedTask;
    }

    public async Task DeleteAll(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        _providers.Clear();
        await Task.CompletedTask;
    }

    private IEnumerable<FakeAuthProvider> Query(string? tenant, string? clientId, AuthProviderType providerType) =>
        _providers.Values
            .Where(p => p.ProviderType == providerType)
            .Where(p => tenant is null || string.Equals(p.Tenant, tenant, StringComparison.OrdinalIgnoreCase))
            .Where(p => clientId is null || string.Equals(p.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Added);
}
