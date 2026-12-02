using DeskRAG.Api.Ingestion;
using DeskRAG.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DeskRAG.Tests;

public sealed class EmbeddingBackfillGateTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task Backfill_waits_while_the_embeddings_endpoint_is_held_and_runs_once_released()
    {
        var backfill = factory.Services.GetRequiredService<EmbeddingBackfillService>();

        // Without a bundled server nothing holds the gate.
        Assert.True(backfill.WhenEndpointReadyAsync(Ct).IsCompleted);

        backfill.HoldUntilEndpointReady();
        var waiting = backfill.WhenEndpointReadyAsync(Ct);
        backfill.HoldUntilEndpointReady(); // holding twice keeps the same gate
        await Task.Delay(50, Ct);
        Assert.False(waiting.IsCompleted);

        backfill.ReleaseEndpointHold();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(backfill.WhenEndpointReadyAsync(Ct).IsCompleted);
    }
}
