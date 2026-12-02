using System.Net;
using System.Text.Json;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace DeskRAG.Tests;

public sealed class ModelModeTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    private const string GroundedQuestion = "Factory reset button unresponsive after firmware v3.4";

    [Fact]
    public void Resolver_returns_the_keyed_client_for_each_mode()
    {
        var resolver = factory.Services.GetRequiredService<ChatClientResolver>();

        Assert.Same(factory.Frontier, resolver.Resolve(ModelModes.Frontier).Client);
        Assert.Same(factory.Private, resolver.Resolve(ModelModes.Private).Client);
        Assert.Same(factory.Private, factory.Services.GetRequiredKeyedService<IChatClient>("private"));
    }

    [Fact]
    public async Task Configured_chat_endpoint_answers_and_the_response_reveals_nothing_about_it()
    {
        var privateBefore = factory.Private.CallCount;
        var frontierBefore = factory.Frontier.CallCount;

        var response = await factory.ClientFor(AccessRoles.Public).AskAsync(GroundedQuestion);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(frontierBefore + 1, factory.Frontier.CallCount);
        Assert.Equal(privateBefore, factory.Private.CallCount);
        Assert.DoesNotContain("fake-frontier-model", body);
        Assert.DoesNotContain("frontier.test", body);
        using var json = JsonDocument.Parse(body);
        foreach (var hidden in new[] { "model", "retrieval", "mode" })
            Assert.False(json.RootElement.TryGetProperty(hidden, out _), $"answer should not include '{hidden}'");
        foreach (var citation in json.RootElement.GetProperty("citations").EnumerateArray())
        {
            Assert.False(citation.TryGetProperty("similarity", out _));
            Assert.False(citation.TryGetProperty("keywordMatch", out _));
        }
    }

    [Fact]
    public async Task Exact_ticket_id_is_found()
    {
        var answer = await (await factory.ClientFor(AccessRoles.Public).AskAsync("What did support do in TK-4092?")).ReadAsync<ChatAnswer>();

        var top = answer.Citations[0];
        Assert.Equal("TK-4092", top.PageOrTicketId);
        Assert.Equal(SourceTypes.ResolvedTicket, top.SourceType);
    }

    [Theory]
    [InlineData("private", "https://cloud.test/v1", "m", "key", ModelModes.Private)]
    [InlineData("", "https://cloud.test/v1", "m", "key", ModelModes.Frontier)]
    [InlineData("", "https://cloud.test/v1", "m", "", ModelModes.Private)]
    [InlineData("", "", "", "", ModelModes.Private)]
    [InlineData("nonsense", "https://cloud.test/v1", "m", "key", ModelModes.Frontier)]
    public void Active_mode_follows_chat_mode_then_frontier_configuration(string chatMode, string baseUrl, string model, string key, string expected)
    {
        var options = new AiProvidersOptions
        {
            ChatMode = chatMode,
            Frontier = new AiEndpointOptions { BaseUrl = baseUrl, Model = model, ApiKey = key },
        };
        Assert.Equal(expected, ModelModes.Active(options));
    }
}

/// <summary>Answers with the private endpoint, which is the real OpenAI-compatible client against a closed local port.</summary>
public sealed class UnreachablePrivateEndpointFactory : DeskRagFactory
{
    protected override bool UseFakePrivateClient => false;
    protected override string ChatMode => ModelModes.Private;

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraSettings =>
    [
        new("AiProviders:Private:BaseUrl", "http://127.0.0.1:9/v1"),
        new("AiProviders:Private:MaxRetries", "0"),
        new("AiProviders:Private:TimeoutSeconds", "10"),
    ];
}

public sealed class UnreachablePrivateEndpointTests(UnreachablePrivateEndpointFactory factory) : IClassFixture<UnreachablePrivateEndpointFactory>
{
    [Fact]
    public async Task Unreachable_chat_endpoint_returns_a_generic_problem_instead_of_crashing()
    {
        var client = factory.ClientFor(AccessRoles.Public);
        var response = await client.AskAsync("Factory reset button unresponsive after firmware v3.4");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal("assistant_unavailable", problem.RootElement.GetProperty("code").GetString());
        Assert.False(problem.RootElement.TryGetProperty("hint", out _));
        Assert.False(problem.RootElement.TryGetProperty("endpoint", out _));
        Assert.DoesNotContain("127.0.0.1", body);

        // The app keeps serving requests afterwards.
        var health = await client.GetAsync("/api/health", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }
}
