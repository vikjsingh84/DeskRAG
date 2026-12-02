using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Rag;
using DeskRAG.Api.Seed;
using DeskRAG.Tests.Infrastructure;

namespace DeskRAG.Tests;

public sealed class PipelineTests
{
    [Fact]
    public void Seed_manual_sections_render_as_plain_text()
    {
        var reset = Assert.Single(SeedContent.Manual.Sections, s => s.Heading == "5. Factory Reset");
        var text = SeedContent.ToText(reset);

        Assert.Contains("Reset button", text);
        Assert.Contains("10 seconds", text);
        Assert.Matches(@"(?m)^1\. ", text);
        Assert.Equal(SeedContent.Manual.Sections.Count, SeedContent.Manual.Sections.Select(SeedContent.ToText).Count(t => t.Length > 0));
    }

    [Fact]
    public void Chunker_overlaps_and_offsets_map_back_to_source()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"Paragraph {i} explains a router setting in some detail. It has two sentences."));
        var chunks = TextChunker.Chunk(text, chunkSize: 300, overlap: 60);

        Assert.True(chunks.Count > 3);
        Assert.All(chunks, c => Assert.Equal(c.Text, text[c.Start..c.End]));
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 300));
        for (var i = 1; i < chunks.Count; i++) Assert.True(chunks[i].Start < chunks[i - 1].End, "consecutive chunks should overlap");
    }

    [Theory]
    [InlineData("Hold both buttons [1, 2] then wait [3].", 3, "Hold both buttons [1][2] then wait [3].", new[] { 1, 2, 3 })]
    [InlineData("Step one [1]. Invented [7].", 2, "Step one [1]. Invented .", new[] { 1 })]
    [InlineData("<think>reasoning here</think>Answer [2].", 2, "Answer [2].", new[] { 2 })]
    public void Answer_parser_normalises_and_strips_invalid_citations(string raw, int sources, string expected, int[] cited)
    {
        var parsed = AnswerParser.Parse(raw, sources);
        Assert.Equal(expected, parsed.Text);
        Assert.Equal(cited, parsed.CitedNumbers.ToArray());
        Assert.False(parsed.Declined);
    }

    [Fact]
    public void Answer_parser_detects_partial_answers()
    {
        var parsed = AnswerParser.Parse(
            "The warranty lasts 2 years from the date of purchase and registration adds a third year [1].\nINSUFFICIENT_CONTEXT: lightning damage is not covered by the sources.", 2);

        Assert.True(parsed.Partial);
        Assert.DoesNotContain("INSUFFICIENT_CONTEXT", parsed.Text);
        Assert.Contains("Not covered by the knowledge base: lightning damage", parsed.Text);
    }

    [Fact]
    public void Identifier_extraction_finds_ticket_ids_and_error_codes()
    {
        Assert.Equal(["TK-4092", "E-217"], RetrievalService.ExtractIdentifiers("Is TK-4092 related to E-217 on the X1 with Wi-Fi 7?"));
    }

    [Fact]
    public void Fake_embedder_is_deterministic_and_separates_topics()
    {
        var a = FakeEmbeddingGenerator.Embed("factory reset button firmware");
        var b = FakeEmbeddingGenerator.Embed("factory reset button firmware");
        var c = FakeEmbeddingGenerator.Embed("vegetarian lasagna recipe");
        Assert.Equal(a, b);
        Assert.True(System.Numerics.Tensors.TensorPrimitives.CosineSimilarity(a, c) < 0.1f);
    }
}

public sealed class EmbeddingsOfflineFactory : DeskRagFactory
{
    public EmbeddingsOfflineFactory() => Embeddings = new FakeEmbeddingGenerator(available: false);
}

public sealed class DeferredEmbeddingTests(EmbeddingsOfflineFactory factory) : IClassFixture<EmbeddingsOfflineFactory>
{
    [Fact]
    public async Task Seeding_survives_offline_embeddings_and_backfills_on_first_query()
    {
        var client = factory.ClientFor(AccessRoles.Public);
        var pending = await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM chunks WHERE embedding IS NULL");
        Assert.True(pending > 0, "chunks should be stored without vectors while embeddings are offline");

        var offline = await client.AskAsync("factory reset button");
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, offline.StatusCode);

        factory.Embeddings.Available = true;
        // Retrieval never waits for the backfill: it answers from what is indexed and wakes the background worker.
        await (await client.AskAsync("factory reset button")).ReadAsync<ChatAnswer>();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM chunks WHERE embedding IS NULL") > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(100, Ct);
        Assert.Equal(0L, await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM chunks WHERE embedding IS NULL"));

        factory.Frontier.Enqueue("Hold the reset button for 10 seconds [1].");
        var answer = await (await client.AskAsync("factory reset button")).ReadAsync<ChatAnswer>();
        Assert.NotEmpty(answer.Citations);
    }
}
