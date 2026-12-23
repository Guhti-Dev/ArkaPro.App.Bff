using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Session;

/// <summary>O que o cookie guarda (cifrado): os tokens que o navegador nunca vê.</summary>
public sealed record SessionData(
    string AccessToken,
    DateTime AccessExpiresAt,
    string RefreshToken,
    DateTime RefreshExpiresAt,
    Guid SessionId,
    Guid AccountId);

/// <summary>
/// Cookie de sessão: HttpOnly, Secure, SameSite=Lax, conteúdo cifrado e assinado pelo ASP.NET
/// Data Protection. Vale até o refresh vencer (30 dias, renovado a cada uso).
/// </summary>
public sealed class SessionCookie
{
    private const string Purpose = "ArkaPro.App.Bff.Session.v1";

    private readonly IDataProtector _protector;
    private readonly BffOptions _options;

    public SessionCookie(IDataProtectionProvider provider, IOptions<BffOptions> options)
    {
        _protector = provider.CreateProtector(Purpose);
        _options   = options.Value;
    }

    public string Name => _options.SecureCookies ? "__Host-arka_session" : "arka_session";

    public SessionData? Read(HttpContext context)
    {
        if (context.Items.TryGetValue(typeof(SessionData), out var cached)) return cached as SessionData;
        var raw = context.Request.Cookies[Name];
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            return JsonSerializer.Deserialize<SessionData>(_protector.Unprotect(raw));
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException)
        {
            // Chave trocada ou cookie adulterado: é como não ter sessão
            return null;
        }
    }

    public void Write(HttpContext context, SessionData session)
    {
        context.Items[typeof(SessionData)] = session;
        context.Response.Cookies.Append(Name, _protector.Protect(JsonSerializer.Serialize(session)), Options(session.RefreshExpiresAt));
    }

    public void Clear(HttpContext context)
    {
        context.Items[typeof(SessionData)] = null;
        context.Response.Cookies.Delete(Name, Options(null));
    }

    private CookieOptions Options(DateTime? expires) => new()
    {
        HttpOnly    = true,
        Secure      = _options.SecureCookies,
        SameSite    = SameSiteMode.Lax,
        Path        = "/",
        IsEssential = true,
        Expires     = expires is null ? null : new DateTimeOffset(DateTime.SpecifyKind(expires.Value, DateTimeKind.Utc)),
    };
}
