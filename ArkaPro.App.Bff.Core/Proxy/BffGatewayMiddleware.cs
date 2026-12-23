using ArkaPro.App.Bff.Core.Security;
using ArkaPro.App.Bff.Core.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Proxy;

/// <summary>
/// Portão de toda chamada /api: bloqueia rotas internas, confere CSRF, garante o cookie de
/// CSRF e deixa a sessão (já renovada) pronta para o proxy anexar o token.
/// </summary>
public sealed class BffGatewayMiddleware
{
    public const string SessionItem = "arka.session";
    public const string OwnCookiesItem = "arka.own-cookies";

    private readonly RequestDelegate _next;
    private readonly BffOptions _options;

    public BffGatewayMiddleware(RequestDelegate next, IOptions<BffOptions> options)
    {
        _next    = next;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context, CsrfProtection csrf, SessionManager sessions)
    {
        var path = context.Request.Path;
        if (_options.BlockedPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (csrf.Check(context) is { } reason)
        {
            csrf.EnsureToken(context);
            await Results.Json(new { type = "csrf_failed", title = reason, status = 403 }, statusCode: 403).ExecuteAsync(context);
            return;
        }
        csrf.EnsureToken(context);

        // As rotas do próprio BFF (/api/auth/*, cadastro) cuidam da sessão sozinhas
        if (!IsBffRoute(path))
        {
            var (state, session) = await sessions.GetAsync(context);
            if (state == SessionState.Unavailable)
            {
                await Results.Json(new { type = "service_unavailable", title = "Serviço de autenticação indisponível. Tente de novo em instantes.", status = 503 },
                    statusCode: 503).ExecuteAsync(context);
                return;
            }
            context.Items[SessionItem] = session;
        }

        // Cookies do próprio BFF já gravados nesta resposta (o proxy só deixa passar estes)
        context.Items[OwnCookiesItem] = context.Response.Headers.SetCookie.Where(v => v is not null).Select(v => v!).ToArray();

        await _next(context);
    }

    private static bool IsBffRoute(PathString path) =>
        path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/api/users/register", StringComparison.OrdinalIgnoreCase);
}
