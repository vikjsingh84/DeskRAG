using DeskRAG.Api.Ai;
using DeskRAG.Api.Data;

namespace DeskRAG.Api.Ingestion;

/// <summary>
/// Embeds chunks that were stored without a vector (the embeddings endpoint was down at ingestion time)
/// or with a vector from a different embedding model. Single-flight; driven by <see cref="EmbeddingBackfillWorker"/>.
/// </summary>
public sealed class EmbeddingBackfillService(ChunkRepository chunks, EmbeddingService embeddings, ILogger<EmbeddingBackfillService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>Asks the worker to run soon. Cheap and non-blocking; safe to call on every request.</summary>
    public void Signal()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); } catch (SemaphoreFullException) { }
        }
    }

    internal Task<bool> WaitForSignalAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

    private volatile TaskCompletionSource _endpointReady = CompletedGate();

    private static TaskCompletionSource CompletedGate()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SetResult();
        return gate;
    }

    /// <summary>Pauses the worker while the embeddings endpoint is still starting (for example the bundled server loading its model).</summary>
    public void HoldUntilEndpointReady()
    {
        if (_endpointReady.Task.IsCompleted)
            _endpointReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Lets the worker run again: the endpoint is up, or waiting for it longer is pointless.</summary>
    public void ReleaseEndpointHold()
    {
        _endpointReady.TrySetResult();
        Signal();
    }

    internal Task WhenEndpointReadyAsync(CancellationToken ct) => _endpointReady.Task.WaitAsync(ct);

    /// <returns>The number of chunks embedded.</returns>
    public async Task<int> EnsureEmbeddedAsync(CancellationToken ct)
    {
        var model = embeddings.ModelId;
        if (!await chunks.AnyNeedingEmbeddingAsync(model, ct)) return 0;

        await _gate.WaitAsync(ct);
        try
        {
            var total = 0;
            while (true)
            {
                var pending = await chunks.GetChunksNeedingEmbeddingAsync(model, 128, ct);
                if (pending.Count == 0) break;
                var vectors = await embeddings.EmbedDocumentsAsync(pending.Select(c => (EmbeddingService.ContextHeader(c.SourceType, c.DocTitle, c.PageOrTicketId), c.RawText)).ToList(), ct);
                await chunks.UpdateEmbeddingsAsync(pending.Select((c, i) => (c.Id, vectors[i])).ToList(), model, ct);
                total += pending.Count;
            }
            if (total > 0) logger.LogInformation("Backfilled embeddings for {Count} chunks using {Model}", total, model);
            return total;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// Keeps embeddings current in the background so no chat request ever waits on a re-embedding run.
/// Wakes when signalled (new upload, retrieval saw pending chunks) and otherwise checks periodically,
/// backing off while the embeddings endpoint is unavailable.
/// </summary>
public sealed class EmbeddingBackfillWorker(EmbeddingBackfillService backfill, ILogger<EmbeddingBackfillWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = TimeSpan.Zero;
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (wait > TimeSpan.Zero) await backfill.WaitForSignalAsync(wait, stoppingToken);
                await backfill.WhenEndpointReadyAsync(stoppingToken);
                await backfill.EnsureEmbeddedAsync(stoppingToken);
                if (warned) logger.LogInformation("Embeddings endpoint is reachable again; backfill resumed.");
                warned = false;
                wait = Idle;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (AiServiceException ex)
            {
                if (!warned) logger.LogWarning("Embedding backfill is waiting for the embeddings endpoint: {Error}", ex.Message);
                warned = true;
                wait = wait < Idle ? Idle : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, wait.Ticks * 2));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Embedding backfill failed");
                wait = Idle;
            }
        }
    }
}
