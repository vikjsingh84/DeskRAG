using System.Net;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DeskRAG.Tests;

public sealed class RbacTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    private const string HrQuestion = "What is the employee purchase program discount on AeroHub hardware for employees?";

    private RetrievalService Retrieval => factory.Services.GetRequiredService<RetrievalService>();

    [Fact]
    public async Task Customer_scope_never_returns_support_agent_or_hr_admin_chunks()
    {
        _ = factory.CreateClient(); // starts the host (schema + seed)

        // Threshold disabled and topK huge: every chunk the SQL WHERE clause lets through is returned.
        var result = await Retrieval.RetrieveAsync(
            "RMA approval thresholds goodwill credit employee discount hardware replacement policy",
            AccessRoles.ScopeFor(AccessRoles.Public), Ct, topK: 10_000, minSimilarity: -1);

        var publicChunks = await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM chunks WHERE access_role = 'public'");
        Assert.NotEmpty(result.Passing);
        Assert.All(result.Passing, r => Assert.Equal(AccessRoles.Public, r.Chunk.AccessRole));
        Assert.Equal(publicChunks, result.CandidateCount);
    }

    [Fact]
    public async Task Support_agent_scope_includes_playbook_but_not_hr_policy()
    {
        _ = factory.CreateClient();
        var result = await Retrieval.RetrieveAsync("RMA approval thresholds", AccessRoles.ScopeFor(AccessRoles.SupportAgent),
            Ct, topK: 10_000, minSimilarity: -1);

        Assert.Contains(result.Passing, r => r.Chunk.AccessRole == AccessRoles.SupportAgent);
        Assert.DoesNotContain(result.Passing, r => r.Chunk.AccessRole == AccessRoles.HrAdmin);
    }

    [Fact]
    public async Task Hr_admin_scope_includes_every_tier()
    {
        _ = factory.CreateClient();
        var result = await Retrieval.RetrieveAsync("policy", AccessRoles.ScopeFor(AccessRoles.HrAdmin),
            Ct, topK: 10_000, minSimilarity: -1);

        var roles = result.Passing.Select(r => r.Chunk.AccessRole).Distinct().ToHashSet();
        Assert.Equal(AccessRoles.All.ToHashSet(), roles);
    }

    [Fact]
    public async Task Customer_chat_about_hr_policy_never_exposes_restricted_text_to_the_llm()
    {
        var customer = factory.ClientFor(AccessRoles.Public);
        var callsBefore = factory.Frontier.CallCount;
        var answer = await (await customer.AskAsync(HrQuestion)).ReadAsync<ChatAnswer>();

        Assert.All(answer.Citations, c => Assert.Equal(AccessRoles.Public, c.AccessRole));
        Assert.All(answer.NearMisses, c => Assert.Equal(AccessRoles.Public, c.AccessRole));
        // If public chunks passed the threshold the LLM was called; its prompt must not contain HR-only text.
        if (factory.Frontier.CallCount > callsBefore && factory.Frontier.LastSystemPrompt is { } prompt)
        {
            Assert.DoesNotContain("40% discount", prompt);
            Assert.DoesNotContain("Employee Purchase Program", prompt);
        }
    }

    [Fact]
    public async Task Hr_admin_chat_about_hr_policy_cites_the_hr_document()
    {
        factory.Frontier.Enqueue("Employees receive a 40% discount through the Employee Purchase Program [1].");
        var admin = factory.ClientFor(AccessRoles.HrAdmin);
        var answer = await (await admin.AskAsync(HrQuestion)).ReadAsync<ChatAnswer>();

        Assert.False(answer.RequiresHandoff);
        Assert.Equal(AccessRoles.HrAdmin, answer.Citations[0].AccessRole);
        Assert.Contains("Employee Purchase Program", factory.Frontier.LastSystemPrompt);
    }

    [Fact]
    public async Task Document_list_locks_and_redacts_out_of_scope_documents()
    {
        var customerList = await (await factory.ClientFor(AccessRoles.Public).GetAsync("/api/documents", Ct)).ReadAsync<DocumentListResponse>();
        var adminList = await (await factory.ClientFor(AccessRoles.HrAdmin).GetAsync("/api/documents", Ct)).ReadAsync<DocumentListResponse>();

        Assert.True(customerList.AccessibleCount < customerList.TotalCount);
        Assert.All(customerList.Documents.Where(d => d.AccessRole != AccessRoles.Public), d =>
        {
            Assert.True(d.Locked);
            Assert.Null(d.Title);
        });
        Assert.Equal(adminList.TotalCount, adminList.AccessibleCount);
        Assert.DoesNotContain(adminList.Documents, d => d.Locked);
    }

    [Fact]
    public async Task Chunk_context_endpoint_hides_restricted_chunks_from_customers()
    {
        _ = factory.CreateClient();
        var hrChunkId = await factory.QueryScalarAsync<long>("SELECT id FROM chunks WHERE access_role = 'hr_admin' LIMIT 1");

        var asCustomer = await factory.ClientFor(AccessRoles.Public).GetAsync($"/api/documents/chunks/{hrChunkId}/context", Ct);
        var asAdmin = await factory.ClientFor(AccessRoles.HrAdmin).GetAsync($"/api/documents/chunks/{hrChunkId}/context", Ct);

        Assert.Equal(HttpStatusCode.NotFound, asCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asAdmin.StatusCode);
    }

}
