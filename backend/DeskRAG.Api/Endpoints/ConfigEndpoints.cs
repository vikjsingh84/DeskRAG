using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Endpoints;

public sealed record StarterQuestionDto(string Text, string Tag);

public sealed record AppConfigResponse(string ProductName, IReadOnlyList<StarterQuestionDto> StarterQuestions);

public static class ConfigEndpoints
{
    public static RouteGroupBuilder MapConfigEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/config", GetConfig).WithSummary("What this deployment supports: product name and starter questions.");
        return api;
    }

    private static AppConfigResponse GetConfig(IOptions<AssistantOptions> options)
    {
        var o = options.Value;
        var name = string.IsNullOrWhiteSpace(o.ProductName) ? "this product" : o.ProductName.Trim();
        var starters = o.StarterQuestions
            .Where(q => !string.IsNullOrWhiteSpace(q.Text))
            .Select(q => new StarterQuestionDto(q.Text.Trim(), string.IsNullOrWhiteSpace(q.Tag) ? "Knowledge base" : q.Tag.Trim()))
            .Take(8)
            .ToList();
        return new AppConfigResponse(name, starters);
    }
}
