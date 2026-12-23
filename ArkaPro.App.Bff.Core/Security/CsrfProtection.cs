using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Security;

/// <summary>
/// Proteção contra CSRF para as chamadas que mudam algo (POST/PUT/PATCH/DELETE):
/// <list type="number">
/// <item>Origin, quando o navegador manda, precisa ser um dos Bff__AllowedOrigins;</item>
/// <item>o header X-CSRF-Token precisa ser igual ao cookie arka_csrf (HttpOnly). O front pega o
/// valor no header X-CSRF-Token de qualquer resposta (exposto pelo CORS) ou em GET /api/auth/csrf.</item>
/// </list>
/// Outro site não lê nossas respostas (CORS) e não consegue montar o header. Os caminhos
/// anônimos (link público de orçamento) ficam de fora: lá não há sessão a proteger.
/// </summary>
public sealed class CsrfProtection
{
    public const string HeaderName = "X-CSRF-Token";

    private readonly BffOptions _options;
    private readonly HashSet<string> _origins;

    public CsrfProtection(IOptions<BffOptions> options)
    {
        _options = options.Value;
        _origins = _options.AllowedOrigins.Select(o => o.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public string CookieName => _options.SecureCookies ? "__Host-arka_csrf" : "arka_csrf";

    /// <summary>Token da visita (cria o cookie se ainda não existir) e devolve no header da resposta.</summary>
    public string EnsureToken(HttpContext context)
    {
        if (context.Items.TryGetValue(CookieName, out var cached) && cached is string existing) return existing;
        var token = context.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(token) || token.Length < 32)
        {
            token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            context.Response.Cookies.Append(CookieName, token, new CookieOptions
            {
                HttpOnly    = true,
                Secure      = _options.SecureCookies,
                SameSite    = SameSiteMode.Lax,
                Path        = "/",
                IsEssential = true,
                Expires     = DateTimeOffset.UtcNow.AddDays(30),
            });
        }
        context.Items[CookieName] = token;
        context.Response.Headers[HeaderName] = token;
        return token;
    }

    public bool IsAnonymousPath(PathString path) =>
        _options.AnonymousPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>null = pode seguir; senão, o motivo da recusa (403).</summary>
    public string? Check(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)) return null;
        if (IsAnonymousPath(request.Path)) return null;

        var origin = request.Headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin) && !_origins.Contains(origin.TrimEnd('/')))
            return "Origem não permitida.";

        var cookie = request.Cookies[CookieName];
        var header = request.Headers[HeaderName].ToString();
        if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(header)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(header)))
            return "Token CSRF ausente ou inválido. Recarregue a página.";
        return null;
    }
}
