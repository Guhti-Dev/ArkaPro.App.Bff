using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Clients;

/// <summary>ArkaPro.App.Api POST api/organizations/{id}/select: marca a organização ativa (com o token do usuário).</summary>
public sealed class OrganizationClient
{
    public const string HttpClientName = "app-organizations";

    private readonly IHttpClientFactory _http;
    private readonly AppServiceOptions _options;
    private readonly ILogger<OrganizationClient> _logger;

    public OrganizationClient(IHttpClientFactory http, IOptions<AppServiceOptions> options, ILogger<OrganizationClient> logger)
    {
        _http    = http;
        _options = options.Value;
        _logger  = logger;
    }

    public async Task<ServiceResponse> SelectAsync(string accessToken, Guid organizationId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_options.BaseUrl.TrimEnd('/')}/api/organizations/{organizationId}/select");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using var response = await _http.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonNode? body = null;
            try { body = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text); } catch (JsonException) { }
            return new ServiceResponse((int)response.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "ArkaPro.App.Api indisponível ao trocar a organização.");
            return ServiceResponse.Unavailable("organizações");
        }
    }
}
