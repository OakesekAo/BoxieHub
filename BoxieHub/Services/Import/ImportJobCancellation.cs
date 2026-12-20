using System.Collections.Concurrent;

namespace BoxieHub.Services.Import;

/// <summary>Connects user cancellation to downloads in this single-host worker.</summary>
public sealed class ImportJobCancellation
{
    private readonly ConcurrentDictionary<int, CancellationTokenSource> active = new();
    // One sequential worker owns imports; one save gate also bounds its memory.
    public SemaphoreSlim SavingGate { get; } = new(1, 1);
    public CancellationTokenSource Register(int id, CancellationToken stoppingToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        active[id] = source;
        return source;
    }
    public void Cancel(int id)
    {
        if (!active.TryGetValue(id, out var source)) return;
        try { source.Cancel(); } catch (ObjectDisposedException) { }
    }
    public void Remove(int id) => active.TryRemove(id, out _);
}
