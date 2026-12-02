using System.Net;
using System.Net.Http.Json;
using DeskRAG.Api.Data;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;

namespace DeskRAG.Tests;

public sealed class HandoffTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task Out_of_scope_question_below_threshold_bypasses_llm_and_requires_handoff()
    {
        var client = factory.ClientFor(AccessRoles.Public);
        var callsBefore = factory.Frontier.CallCount + factory.Private.CallCount;

        var answer = await (await client.AskAsync("How do I cook a vegetarian lasagna?")).ReadAsync<ChatAnswer>();

        Assert.True(answer.RequiresHandoff);
        Assert.Equal(HandoffReasons.NoRelevantSources, answer.HandoffReason);
        Assert.Empty(answer.Citations);
        Assert.Equal(callsBefore, factory.Frontier.CallCount + factory.Private.CallCount);
    }

    [Fact]
    public async Task Model_decline_token_becomes_handoff_without_citations()
    {
        factory.Frontier.Enqueue("INSUFFICIENT_CONTEXT");
        var client = factory.ClientFor(AccessRoles.Public);
        var callsBefore = factory.Frontier.CallCount;

        var answer = await (await client.AskAsync("Does the AeroHub router warranty cover lightning strikes at my cabin?")).ReadAsync<ChatAnswer>();

        Assert.Equal(callsBefore + 1, factory.Frontier.CallCount);
        Assert.True(answer.RequiresHandoff);
        Assert.Equal(HandoffReasons.ModelDeclined, answer.HandoffReason);
        Assert.Equal(RagChatService.DeclineMessage, answer.Answer);
        Assert.DoesNotContain(answer.Citations, c => c.Cited);
    }

    [Fact]
    public async Task Uncited_answer_is_flagged_for_handoff()
    {
        factory.Frontier.Enqueue("Just restart it, that usually works.");
        var client = factory.ClientFor(AccessRoles.Public);

        var answer = await (await client.AskAsync("factory reset router button")).ReadAsync<ChatAnswer>();

        Assert.True(answer.RequiresHandoff);
        Assert.Equal(HandoffReasons.UncitedAnswer, answer.HandoffReason);
    }

    [Fact]
    public async Task Escalation_is_persisted_with_ticket_id()
    {
        var client = factory.ClientFor(AccessRoles.SupportAgent);
        var response = await client.PostAsJsonAsync("/api/escalations", new
        {
            question = "How do I cook a vegetarian lasagna?",
            reason = HandoffReasons.NoRelevantSources,
        }, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var escalation = await response.ReadAsync<Escalation>();
        Assert.StartsWith("ESC-", escalation.TicketId);
        Assert.Equal(AccessRoles.SupportAgent, escalation.Role);

        var stored = await factory.QueryScalarAsync<string>(
            "SELECT question FROM support_escalations WHERE ticket_id = $t", ("$t", escalation.TicketId));
        Assert.Equal("How do I cook a vegetarian lasagna?", stored);
    }

    [Fact]
    public async Task Escalation_requires_a_question()
    {
        var response = await factory.ClientFor(AccessRoles.Public).PostAsJsonAsync("/api/escalations", new { question = " " }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
