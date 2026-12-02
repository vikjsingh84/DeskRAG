using System.ClientModel;
using System.Net.Sockets;
using DeskRAG.Api.Options;

namespace DeskRAG.Api.Ai;

/// <summary>An AI endpoint failed in a way the user can act on. Rendered as a 503/502 problem response.</summary>
public sealed class AiServiceException(
    string code, string title, string detail, string hint, string component, string endpoint, int statusCode, Exception? inner = null)
    : Exception(detail, inner)
{
    public string Code { get; } = code;
    public string Title { get; } = title;
    public string Hint { get; } = hint;
    /// <summary>"frontier", "private" or "embeddings".</summary>
    public string Component { get; } = component;
    public string Endpoint { get; } = endpoint;
    public int StatusCode { get; } = statusCode;
}

public static class AiErrorDescriber
{
    public const string Embeddings = "embeddings";

    public static AiServiceException NotConfigured(string component, AiEndpointOptions endpoint, string missing)
    {
        var section = SectionName(component);
        return new AiServiceException(
            $"{component}_not_configured",
            $"{Label(component)} is not configured",
            $"AiProviders:{section}:{missing} is empty.",
            $"Set it with: dotnet user-secrets set \"AiProviders:{section}:{missing}\" \"<value>\" (run inside backend/DeskRAG.Api), " +
            $"or the environment variable AiProviders__{section}__{missing}.",
            component, endpoint.BaseUrl, StatusCodes.Status503ServiceUnavailable);
    }

    public static AiServiceException Describe(Exception ex, string component, AiEndpointOptions endpoint)
    {
        var label = Label(component);
        var section = SectionName(component);
        var url = endpoint.BaseUrl;

        if (ex is ClientResultException cre && cre.Status > 0)
        {
            return cre.Status switch
            {
                401 or 403 => new(
                    $"{component}_unauthorized", $"{label} rejected the API key",
                    $"{url} returned HTTP {cre.Status}.",
                    $"Check AiProviders:{section}:ApiKey (user-secrets or environment variable AiProviders__{section}__ApiKey).",
                    component, url, StatusCodes.Status502BadGateway, ex),
                404 => new(
                    $"{component}_model_not_found", $"{label} could not find model '{endpoint.Model}'",
                    $"{url} returned HTTP 404.",
                    $"Make sure BaseUrl ends with /v1 and AiProviders:{section}:Model matches an id returned by `curl {url}/models`.",
                    component, url, StatusCodes.Status502BadGateway, ex),
                429 => new(
                    $"{component}_rate_limited", $"{label} is rate limiting requests",
                    $"{url} returned HTTP 429.", "Wait a moment and retry, or switch model mode.",
                    component, url, StatusCodes.Status503ServiceUnavailable, ex),
                _ => new(
                    $"{component}_request_failed", $"{label} rejected the request",
                    $"{url} returned HTTP {cre.Status}: {Truncate(cre.Message, 300)}",
                    component == ModelModes.Frontier || component == ModelModes.Private
                        ? $"If this is a reasoning model, set AiProviders:{section}:Temperature to null."
                        : "Check the embeddings model name and that the server exposes /v1/embeddings.",
                    component, url, StatusCodes.Status502BadGateway, ex),
            };
        }

        if (ex is TaskCanceledException or TimeoutException)
        {
            return new(
                $"{component}_timeout", $"{label} timed out",
                $"No response from {url} within {endpoint.TimeoutSeconds}s.",
                component == ModelModes.Private
                    ? "Local models can be slow on first load. Wait for the model to finish loading, or raise AiProviders:Private:TimeoutSeconds."
                    : $"Raise AiProviders:{section}:TimeoutSeconds or retry.",
                component, url, StatusCodes.Status504GatewayTimeout, ex);
        }

        if (IsConnectivityFailure(ex))
        {
            var hint = component switch
            {
                ModelModes.Private =>
                    $"Start your OpenAI-compatible server and check that `curl {url}/models` responds, " +
                    "or point AiProviders:Private:BaseUrl at a reachable endpoint. Or switch back to Frontier mode.",
                Embeddings =>
                    $"Start the embeddings server or point AiProviders:Embeddings:BaseUrl at a reachable /v1/embeddings endpoint (`curl {url}/models`).",
                _ => $"Check your network connection and AiProviders:{section}:BaseUrl.",
            };
            return new($"{component}_endpoint_unreachable", $"{label} is unreachable",
                $"Could not connect to {url}.", hint, component, url, StatusCodes.Status503ServiceUnavailable, ex);
        }

        return new($"{component}_error", $"{label} failed", Truncate(ex.Message, 300),
            "See the API logs for details.", component, url, StatusCodes.Status502BadGateway, ex);
    }

    private static bool IsConnectivityFailure(Exception ex)
    {
        for (var e = (Exception?)ex; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException or SocketException or IOException) return true;
            if (e is ClientResultException { Status: 0 }) return true;
        }
        return false;
    }

    public static string Label(string component) => component switch
    {
        ModelModes.Private => "Private (local) LLM endpoint",
        ModelModes.Frontier => "Frontier (cloud) LLM endpoint",
        _ => "Embeddings endpoint",
    };

    private static string SectionName(string component) => component switch
    {
        ModelModes.Private => "Private",
        ModelModes.Frontier => "Frontier",
        _ => "Embeddings",
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
