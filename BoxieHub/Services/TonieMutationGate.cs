using System.Collections.Concurrent;

namespace BoxieHub.Services;

/// <summary>Serializes chapter-list changes made by this application on one host.</summary>
public static class TonieMutationGate
{
    private static readonly ConcurrentDictionary<(string Household, string Tonie), SemaphoreSlim> Gates = new();
    public static async Task<IDisposable> EnterAsync(string householdId, string tonieId, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd((householdId, tonieId), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
