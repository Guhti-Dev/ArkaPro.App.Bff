using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Clients;

/// <summary>ArkaPro.Customer.Api GET api/session: usuário, plano e unidades (o que ia junto do token no login).</summary>
public sealed class AppSessionClient
{
    public const string HttpClientName = "app-session";

    private readonly IHttpClientFactory _http;
    private readonly CustomerServiceOptions _options;
    private readonly ILogger<AppSessionClient> _logger;

    public AppSessionClient(IHttpClientFactory http, IOptions<CustomerServiceOptions> options, ILogger<AppSessionClient> logger)
    {
        _http    = http;
        _options = options.Value;
        _logger  = logger;
    }

    public async Task<ServiceResponse> GetSessionAsync(string accessToken, string? operationalUnitId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_options.BaseUrl.TrimEnd('/')}/api/session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (!string.IsNullOrWhiteSpace(operationalUnitId)) request.Headers.TryAddWithoutValidation("X-Operational-Unit-Id", operationalUnitId);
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
            _logger.LogError(ex, "ArkaPro.Customer.Api indisponível ao montar a sessão.");
            return ServiceResponse.Unavailable("aplicação");
        }
    }
}
