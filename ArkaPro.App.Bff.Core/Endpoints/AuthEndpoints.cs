using System.Text.Json;
using System.Text.Json.Nodes;
using ArkaPro.App.Bff.Core.Clients;
using ArkaPro.App.Bff.Core.Security;
using ArkaPro.App.Bff.Core.Session;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ArkaPro.App.Bff.Core.Endpoints;

/// <summary>
/// Entrada e saída. Os caminhos são os que o front já usava no arkapro-api; a diferença é que
/// os tokens ficam no cookie e a resposta traz só usuário, empresa e unidades (de GET api/session).
/// </summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapBffAuth(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/login", (HttpContext ctx, AuthClient auth, SessionManager sessions, AppSessionClient appClient) =>
            SignInAsync(ctx, "internal/auth/login", auth, sessions, appClient));

        app.MapPost("/api/users/register", (HttpContext ctx, AuthClient auth, SessionManager sessions, AppSessionClient appClient) =>
            SignInAsync(ctx, "internal/auth/register", auth, sessions, appClient));

        app.MapPost("/api/auth/google/register", (HttpContext ctx, AuthClient auth, SessionManager sessions, AppSessionClient appClient) =>
            SignInAsync(ctx, "internal/auth/google/register", auth, sessions, appClient));

        app.MapPost("/api/auth/google/link", (HttpContext ctx, AuthClient auth, SessionManager sessions, AppSessionClient appClient) =>
            SignInAsync(ctx, "internal/auth/google/link", auth, sessions, appClient));

        // Conta Google já vinculada entra; senão o front recebe NeedsRegistration/NeedsLink
        app.MapPost("/api/auth/google", async (HttpContext ctx, AuthClient auth, SessionManager sessions, AppSessionClient appClient) =>
        {
            var body = await ReadBodyAsync(ctx);
            if (body is null) return BadJson();
            var response = await auth.PostAsync("internal/auth/google", body, ctx, ctx.RequestAborted);
            if (!response.Ok) return Relay(response);

            var result = response.Body!.AsObject();
            var issued = AuthClient.ReadSession(result["session"]);
            result.Remove("session");
            if (issued is null)
            {
                result["login"] = null;
                return Results.Json(result);
            }
            var (view, error) = await OpenAsync(ctx, issued, auth, sessions, appClient);
            if (error is not null) return error;
            result["login"] = view;
            return Results.Json(result);
        });

        app.MapPost("/api/auth/forgot-password", async (HttpContext ctx, AuthClient auth) =>
        {
            var body = await ReadBodyAsync(ctx);
            if (body is null) return BadJson();
            return Relay(await auth.PostAsync("internal/auth/forgot-password", body, ctx, ctx.RequestAborted));
        });

        app.MapPost("/api/auth/reset-password", async (HttpContext ctx, AuthClient auth) =>
        {
            var body = await ReadBodyAsync(ctx);
            if (body is null) return BadJson();
            return Relay(await auth.PostAsync("internal/auth/reset-password", body, ctx, ctx.RequestAborted));
        });

        app.MapPost("/api/auth/logout", async (HttpContext ctx, AuthClient auth, SessionManager sessions) =>
        {
            var current = sessions.Current(ctx);
            sessions.End(ctx);
            if (current is not null)
                await auth.PostAsync("internal/auth/logout", new JsonObject { ["refreshToken"] = current.RefreshToken }, ctx, ctx.RequestAborted);
            return Results.NoContent();
        });

        // Abertura do app: restaura a sessão do cookie (401 = ir para o login)
        app.MapGet("/api/auth/session", async (HttpContext ctx, SessionManager sessions, AppSessionClient appClient) =>
        {
            var (state, session) = await sessions.GetAsync(ctx);
            if (state == SessionState.Unavailable) return Relay(ServiceResponse.Unavailable("autenticação"));
            if (session is null) return Unauthorized();

            var response = await appClient.GetSessionAsync(session.AccessToken, ctx.Request.Headers["X-Operational-Unit-Id"], ctx.RequestAborted);
            if (response.Status == StatusCodes.Status401Unauthorized)
            {
                sessions.End(ctx);
                return Unauthorized();
            }
            return Relay(response);
        });

        // Troca a organização ativa: o App.Api confere que o usuário faz parte e grava no Auth como
        // principal; a sessão é renovada na hora e a resposta é a sessão nova (como no login).
        app.MapPost("/api/auth/organization", async (HttpContext ctx, SessionManager sessions, OrganizationClient organizations, AppSessionClient appClient) =>
        {
            var body = await ReadBodyAsync(ctx);
            if (body?["organizationId"]?.GetValue<string>() is not { } raw || !Guid.TryParse(raw, out var organizationId))
                return Results.Json(new { type = "validation_error", title = "Informe a organização.", status = 400 }, statusCode: 400);

            var (state, session) = await sessions.GetAsync(ctx);
            if (state == SessionState.Unavailable) return Relay(ServiceResponse.Unavailable("autenticação"));
            if (session is null) return Unauthorized();

            var selected = await organizations.SelectAsync(session.AccessToken, organizationId, ctx.RequestAborted);
            if (!selected.Ok) return Relay(selected);

            var (renewed, next) = await sessions.RenewAsync(ctx);
            if (renewed == SessionState.Unavailable) return Relay(ServiceResponse.Unavailable("autenticação"));
            if (next is null) return Unauthorized();
            return Relay(await appClient.GetSessionAsync(next.AccessToken, null, ctx.RequestAborted));
        });

        // Renova a sessão agora (ex.: a organização ativa foi excluída): o token novo sai com a
        // principal que sobrou, ou sem nenhuma. Responde a sessão nova, como no login.
        app.MapPost("/api/auth/session/renew", async (HttpContext ctx, SessionManager sessions, AppSessionClient appClient) =>
        {
            var (renewed, next) = await sessions.RenewAsync(ctx);
            if (renewed == SessionState.Unavailable) return Relay(ServiceResponse.Unavailable("autenticação"));
            if (next is null) return Unauthorized();
            return Relay(await appClient.GetSessionAsync(next.AccessToken, null, ctx.RequestAborted));
        });

        app.MapGet("/api/auth/csrf", (HttpContext ctx, CsrfProtection csrf) =>
            Results.Json(new { csrfToken = csrf.EnsureToken(ctx) }));

        return app;
    }

    /// <summary>Pede a sessão ao Auth, grava o cookie e responde com os dados do app.</summary>
    private static async Task<IResult> SignInAsync(HttpContext ctx, string authPath, AuthClient auth, SessionManager sessions, AppSessionClient appClient)
    {
        var body = await ReadBodyAsync(ctx);
        if (body is null) return BadJson();
        var response = await auth.PostAsync(authPath, body, ctx, ctx.RequestAborted);
        if (!response.Ok) return Relay(response);

        var issued = AuthClient.ReadSession(response.Body);
        if (issued is null) return Relay(ServiceResponse.Unavailable("autenticação"));
        var (view, error) = await OpenAsync(ctx, issued, auth, sessions, appClient);
        return error ?? Results.Json(view);
    }

    /// <summary>
    /// Sessão nova → cookie + GET api/session no app. Se o app não responder, a sessão recém-aberta
    /// é encerrada (não fica cookie meio-válido) e o erro volta para o front.
    /// </summary>
    private static async Task<(JsonNode? View, IResult? Error)> OpenAsync(HttpContext ctx, AuthSession issued, AuthClient auth, SessionManager sessions, AppSessionClient appClient)
    {
        var app = await appClient.GetSessionAsync(issued.AccessToken, null, ctx.RequestAborted);
        if (!app.Ok || app.Body is null)
        {
            await auth.PostAsync("internal/auth/logout", new JsonObject { ["refreshToken"] = issued.RefreshToken }, ctx, CancellationToken.None);
            return (null, Relay(app.Ok ? ServiceResponse.Unavailable("aplicação") : app));
        }
        sessions.Start(ctx, issued);
        return (app.Body, null);
    }

    private static async Task<JsonNode?> ReadBodyAsync(HttpContext ctx)
    {
        try
        {
            return await JsonNode.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted) is JsonObject obj ? obj : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Devolve ao front o status e o corpo do serviço (mesmo envelope type/title/status).</summary>
    public static IResult Relay(ServiceResponse response) =>
        response.Body is null ? Results.StatusCode(response.Status) : Results.Json(response.Body, statusCode: response.Status);

    private static IResult Unauthorized() =>
        Results.Json(new { type = "unauthorized", title = "Sessão expirada. Faça login novamente.", status = 401 }, statusCode: 401);

    private static IResult BadJson() =>
        Results.Json(new { type = "bad_request", title = "Corpo da requisição inválido.", status = 400 }, statusCode: 400);
}
