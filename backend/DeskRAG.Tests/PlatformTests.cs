using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DeskRAG.Api.Data;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;
using Microsoft.Extensions.AI;

namespace DeskRAG.Tests;

public sealed class AuthTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task Invalid_bearer_token_is_rejected_as_expired_session()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-real-token");

        var response = await client.AskAsync("How do I reset my router?");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("session_expired", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Demo_sign_in_returns_staff_identity()
    {
        var me = await (await factory.ClientFor(AccessRoles.SupportAgent).GetAsync("/api/auth/me", Ct)).ReadAsync<MeResponse>();
        Assert.True(me.IsAuthenticated);
        Assert.True(me.IsStaff);
        Assert.Equal(AccessRoles.SupportAgent, me.Role);
    }

    [Fact]
    public async Task Anonymous_caller_is_a_customer()
    {
        var me = await (await factory.CreateClient().GetAsync("/api/auth/me", Ct)).ReadAsync<MeResponse>();
        Assert.False(me.IsAuthenticated);
        Assert.Equal(AccessRoles.Public, me.Role);
    }

    [Fact]
    public async Task Unknown_demo_role_is_rejected()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/demo", new { role = "superuser" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Public_health_hides_infrastructure_details()
    {
        var body = await factory.CreateClient().GetStringAsync("/api/health", Ct);
        Assert.DoesNotContain("\"host\"", body);
        Assert.DoesNotContain("fake-frontier-model", body);
        Assert.DoesNotContain("database", body);

        var staff = await factory.ClientFor(AccessRoles.HrAdmin).GetStringAsync("/api/health", Ct);
        Assert.Contains("fake-frontier-model", staff);
        Assert.Contains("pendingReview", staff);
    }
}

public sealed class StreamingTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    private static async Task<List<JsonElement>> ReadEventsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        return body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    }

    private static string? TypeOf(JsonElement e) => e.GetProperty("type").GetString();

    [Fact]
    public async Task Stream_sends_meta_then_deltas_then_final_answer()
    {
        factory.Frontier.Enqueue("Hold the WPS and Reset buttons for 15 seconds while powering on [1].");
        var response = await factory.CreateClient().PostAsJsonAsync("/api/chat/stream",
            new { question = "How do I factory reset the router?" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        var events = await ReadEventsAsync(response);

        Assert.Equal("meta", TypeOf(events[0]));
        // The meta event carries only what the UI shows: no model, endpoint or score details.
        Assert.Equal(["conversationId", "sources"], events[0].GetProperty("meta").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("done", TypeOf(events[^1]));
        Assert.True(events.Count(e => TypeOf(e) == "delta") > 1, "the answer should arrive in several fragments");

        var streamed = string.Concat(events.Where(e => TypeOf(e) == "delta").Select(e => e.GetProperty("text").GetString()));
        Assert.Contains("15 seconds", streamed);
        var answer = events[^1].GetProperty("answer");
        Assert.False(answer.GetProperty("requiresHandoff").GetBoolean());
        Assert.Equal(events[0].GetProperty("meta").GetProperty("conversationId").GetString(), answer.GetProperty("conversationId").GetString());
    }

    [Fact]
    public async Task Decline_token_never_reaches_the_stream()
    {
        factory.Frontier.Enqueue("INSUFFICIENT_CONTEXT");
        var response = await factory.CreateClient().PostAsJsonAsync("/api/chat/stream",
            new { question = "Does the router warranty cover lightning strikes at my cabin?" }, Ct);

        var events = await ReadEventsAsync(response);
        Assert.DoesNotContain(events, e => e.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && t.GetString()!.Contains("INSUFF"));
        Assert.True(events[^1].GetProperty("answer").GetProperty("requiresHandoff").GetBoolean());
    }

    [Fact]
    public async Task Invalid_stream_request_is_a_normal_problem_response()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/chat/stream", new { question = "" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("Hold the button [1].", "Hold the button [1].")]
    [InlineData("<think>plan</think>Hold the button [1].", "Hold the button [1].")]
    [InlineData("<think>still thinking", "")]
    [InlineData("Hold the button [1].\nINSUFF", "Hold the button [1].\n")]
    [InlineData("Hold the button [1].\nINSUFFICIENT_CONTEXT: the price", "Hold the button [1].")]
    [InlineData("Hold the button <thi", "Hold the button ")]
    public void Streaming_view_hides_reasoning_and_decline_token(string raw, string expected) =>
        Assert.Equal(expected, GroundedPrompt.StreamingView(raw));
}

public sealed class ConversationTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task History_is_kept_server_side_and_bound_to_the_caller()
    {
        var customer = factory.CreateClient();
        factory.Frontier.Enqueue("Hold the WPS and Reset buttons for 15 seconds [1].");
        var first = await (await customer.AskAsync("How do I factory reset the router?")).ReadAsync<ChatAnswer>();

        factory.Frontier.Enqueue("It takes about 3 minutes to restart [1].");
        var second = await (await customer.AskAsync("How long does a factory reset take?", conversationId: first.ConversationId)).ReadAsync<ChatAnswer>();
        Assert.Equal(first.ConversationId, second.ConversationId);
        Assert.Contains(factory.Frontier.LastMessages!, m => m.Role == ChatRole.Assistant && m.Text.Contains("15 seconds"));

        // Someone else presenting the same id gets a fresh conversation, never the customer's history.
        var agent = factory.ClientFor(AccessRoles.SupportAgent);
        factory.Frontier.Enqueue("It takes about 3 minutes to restart [1].");
        var other = await (await agent.AskAsync("How long does a factory reset take?", conversationId: first.ConversationId)).ReadAsync<ChatAnswer>();

        Assert.NotEqual(first.ConversationId, other.ConversationId);
        Assert.DoesNotContain(factory.Frontier.LastMessages!, m => m.Role == ChatRole.Assistant);
    }
}

public sealed class LowRateLimitFactory : DeskRagFactory
{
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraSettings => [new("RateLimits:ChatPerMinute", "2")];
}

public sealed class RateLimitTests(LowRateLimitFactory factory) : IClassFixture<LowRateLimitFactory>
{
    [Fact]
    public async Task Chat_is_rate_limited_with_retry_after()
    {
        var client = factory.CreateClient();
        HttpResponseMessage last = null!;
        for (var i = 0; i < 3; i++) last = await client.AskAsync("How do I cook a vegetarian lasagna?");

        Assert.Equal(HttpStatusCode.TooManyRequests, last.StatusCode);
        Assert.NotNull(last.Headers.RetryAfter);
        Assert.Contains("rate_limited", await last.Content.ReadAsStringAsync(Ct));
    }
}

public sealed class MigrationTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task All_migrations_are_recorded_once()
    {
        var client = factory.CreateClient();
        Assert.Equal((long)DatabaseInitializer.LatestVersion, await factory.QueryScalarAsync<long>("SELECT MAX(version) FROM schema_migrations"));
        Assert.Equal((long)DatabaseInitializer.Migrations.Count, await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM schema_migrations"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health/ready", Ct)).StatusCode);
    }
}

public sealed class ReviewWorkflowTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task Escalation_contacts_are_masked_for_agents_and_erasable_by_admins()
    {
        var created = await factory.CreateClient().PostAsJsonAsync("/api/escalations",
            new { question = "My router keeps rebooting", contactEmail = "pat@example.com" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticket = (await created.ReadAsync<JsonElement>()).GetProperty("ticketId").GetString();

        var asAgent = await factory.ClientFor(AccessRoles.SupportAgent).GetStringAsync("/api/escalations", Ct);
        Assert.DoesNotContain("pat@example.com", asAgent);
        Assert.Contains("p***@example.com", asAgent);

        var admin = factory.ClientFor(AccessRoles.HrAdmin);
        Assert.Contains("pat@example.com", await admin.GetStringAsync("/api/escalations", Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/escalations/{ticket}", Ct)).StatusCode);
        Assert.DoesNotContain("pat@example.com", await admin.GetStringAsync("/api/escalations", Ct));
        Assert.Contains("escalation.delete", await admin.GetStringAsync("/api/audit", Ct));
    }

    [Fact]
    public async Task Customers_cannot_list_escalations_or_read_the_audit_trail()
    {
        var customer = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/escalations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/audit", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(AccessRoles.SupportAgent).GetAsync("/api/audit", Ct)).StatusCode);
    }
}

public sealed class RoutingTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    [Fact]
    public async Task Unknown_api_route_is_a_json_404()
    {
        var response = await factory.CreateClient().GetAsync("/api/does-not-exist", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
