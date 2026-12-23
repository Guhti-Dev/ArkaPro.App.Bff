using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Clients;

/// <summary>Resposta de outro serviço: status e corpo JSON (null se vazio ou não for JSON).</summary>
public sealed record ServiceResponse(int Status, JsonNode? Body)
{
    public bool Ok => Status is >= 200 and < 300;

    public static ServiceResponse Unavailable(string service) => new(503, new JsonObject
    {
        ["type"]   = "service_unavailable",
        ["title"]  = $"Serviço de {service} indisponível. Tente de novo em instantes.",
        ["status"] = 503,
    });
}

/// <summary>Sessão emitida pelo Auth (SessionTokens de lá).</summary>
public sealed record AuthSession(
    string AccessToken,
    DateTime AccessExpiresAt,
    string RefreshToken,
    DateTime RefreshExpiresAt,
    Guid SessionId,
    AuthAccount Account,
    Guid? BusinessId);

public sealed record AuthAccount(Guid Id, string Name, string Email);

/// <summary>ArkaPro.Auth.Api, rotas internal/auth (X-Api-Key do BFF; IP e navegador do usuário repassados).</summary>
public sealed class AuthClient
{
    public const string HttpClientName = "auth";

    private readonly IHttpClientFactory _http;
    private readonly AuthServiceOptions _options;
    private readonly ILogger<AuthClient> _logger;

    public AuthClient(IHttpClientFactory http, IOptions<AuthServiceOptions> options, ILogger<AuthClient> logger)
    {
        _http    = http;
        _options = options.Value;
        _logger  = logger;
    }

    public Task<ServiceResponse> PostAsync(string path, JsonNode? body, HttpContext? user, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, path, body, user, ct);

    public async Task<ServiceResponse> SendAsync(HttpMethod method, string path, JsonNode? body, HttpContext? user, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{_options.BaseUrl.TrimEnd('/')}/{path.TrimStart('/')}");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        request.Headers.Add("X-Api-Key", _options.ApiKey);
        if (user is not null)
        {
            var ip = user.Connection.RemoteIpAddress?.ToString();
            if (!string.IsNullOrEmpty(ip)) request.Headers.Add("X-Client-Ip", ip);
            var agent = user.Request.Headers.UserAgent.ToString();
            if (!string.IsNullOrEmpty(agent)) request.Headers.TryAddWithoutValidation("X-Client-Agent", agent);
        }

        try
        {
            using var response = await _http.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && text.Contains("Chave de acesso inválida", StringComparison.Ordinal))
                _logger.LogError("Auth recusou a chave do BFF (Auth__ApiKey diferente do Clients do Auth).");
            return new ServiceResponse((int)response.StatusCode, Parse(text));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Auth indisponível em {Path}.", path);
            return ServiceResponse.Unavailable("autenticação");
        }
    }

    public static AuthSession? ReadSession(JsonNode? node) =>
        node is null ? null : node.Deserialize<AuthSession>(JsonSerializerOptions.Web);

    private static JsonNode? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }
}
