using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ArkaPro.App.Bff.Core.Clients;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ArkaPro.App.Bff.Core.Session;

/// <summary>Resultado de pedir a sessão pronta para uso.</summary>
public enum SessionState
{
    /// <summary>Sem cookie (ou cookie inválido).</summary>
    None,
    /// <summary>Sessão válida; o token de acesso tem folga.</summary>
    Ready,
    /// <summary>O Auth recusou o refresh (revogado, reusado, vencido): o cookie foi apagado.</summary>
    Ended,
    /// <summary>Auth fora e o token de acesso já venceu: tente de novo (503).</summary>
    Unavailable,
}

/// <summary>
/// Entrega a sessão do cookie com o token de acesso válido, renovando no Auth quando falta
/// pouco para vencer. A renovação é uma só por refresh token, mesmo com várias chamadas ao
/// mesmo tempo; o resultado fica guardado 60 s para as chamadas que ainda chegarem com o
/// cookie antigo (outra aba), senão o Auth veria o refresh trocado de novo e derrubaria a sessão.
/// </summary>
public sealed class SessionManager
{
    private static readonly TimeSpan KeepResult = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, Lazy<Task<RefreshOutcome>>> _inflight = new();
    private readonly SessionCookie _cookie;
    private readonly AuthClient _auth;
    private readonly BffOptions _options;
    private readonly ILogger<SessionManager> _logger;

    public SessionManager(SessionCookie cookie, AuthClient auth, IOptions<BffOptions> options, ILogger<SessionManager> logger)
    {
        _cookie  = cookie;
        _auth    = auth;
        _options = options.Value;
        _logger  = logger;
    }

    public async Task<(SessionState State, SessionData? Session)> GetAsync(HttpContext context)
    {
        var session = _cookie.Read(context);
        if (session is null) return (SessionState.None, null);

        var now = DateTime.UtcNow;
        if (session.AccessExpiresAt > now.AddSeconds(Math.Max(5, _options.RefreshBeforeSeconds)))
            return (SessionState.Ready, session);
        if (session.RefreshExpiresAt <= now)
        {
            _cookie.Clear(context);
            return (SessionState.Ended, null);
        }

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session.RefreshToken)));
        var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<RefreshOutcome>>(() => RefreshAsync(key, session, context)));
        var outcome = await lazy.Value;

        switch (outcome.State)
        {
            case SessionState.Ready:
                _cookie.Write(context, outcome.Session!);
                return (SessionState.Ready, outcome.Session);
            case SessionState.Ended:
                _cookie.Clear(context);
                return (SessionState.Ended, null);
            default:
                // Auth fora: enquanto o token atual valer, segue com ele
                return session.AccessExpiresAt > now ? (SessionState.Ready, session) : (SessionState.Unavailable, null);
        }
    }

    /// <summary>
    /// Renova agora, mesmo com folga no token (a organização ativa mudou e o business_id do token
    /// precisa vir com ela). Passa pela mesma fila do refresh normal: chamadas atrasadas com o
    /// cookie antigo recebem o mesmo resultado e o Auth não vê o refresh reusado.
    /// </summary>
    public async Task<(SessionState State, SessionData? Session)> RenewAsync(HttpContext context)
    {
        var session = _cookie.Read(context);
        if (session is null) return (SessionState.None, null);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session.RefreshToken)));
        var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<RefreshOutcome>>(() => RefreshAsync(key, session, context)));
        var outcome = await lazy.Value;
        switch (outcome.State)
        {
            case SessionState.Ready:
                _cookie.Write(context, outcome.Session!);
                return (SessionState.Ready, outcome.Session);
            case SessionState.Ended:
                _cookie.Clear(context);
                return (SessionState.Ended, null);
            default:
                return (SessionState.Unavailable, null);
        }
    }

    /// <summary>Grava a sessão recém-emitida (login, cadastro).</summary>
    public SessionData Start(HttpContext context, AuthSession issued)
    {
        var data = ToData(issued);
        _cookie.Write(context, data);
        return data;
    }

    public SessionData? Current(HttpContext context) => _cookie.Read(context);

    public void End(HttpContext context) => _cookie.Clear(context);

    private async Task<RefreshOutcome> RefreshAsync(string key, SessionData session, HttpContext context)
    {
        var outcome = await CallRefreshAsync(session, context);
        // Sucesso ou fim: guarda um tempo para as chamadas atrasadas com o cookie antigo.
        // Auth fora: libera já, para a próxima chamada tentar de novo.
        if (outcome.State == SessionState.Unavailable) _inflight.TryRemove(key, out _);
        else _ = Task.Delay(KeepResult).ContinueWith(_ => _inflight.TryRemove(key, out Lazy<Task<RefreshOutcome>>? _), TaskScheduler.Default);
        return outcome;
    }

    private async Task<RefreshOutcome> CallRefreshAsync(SessionData session, HttpContext context)
    {
        try
        {
            var response = await _auth.PostAsync("internal/auth/refresh", new JsonObject { ["refreshToken"] = session.RefreshToken }, context, CancellationToken.None);
            if (response.Ok && AuthClient.ReadSession(response.Body) is { } issued)
                return new RefreshOutcome(SessionState.Ready, ToData(issued));
            if (response.Status == StatusCodes.Status401Unauthorized)
            {
                _logger.LogInformation("Sessão {Session} encerrada pelo Auth no refresh.", session.SessionId);
                return new RefreshOutcome(SessionState.Ended, null);
            }
            _logger.LogWarning("Refresh da sessão {Session} falhou com {Status}.", session.SessionId, response.Status);
            return new RefreshOutcome(SessionState.Unavailable, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refresh da sessão {Session} falhou.", session.SessionId);
            return new RefreshOutcome(SessionState.Unavailable, null);
        }
    }

    private static SessionData ToData(AuthSession s) =>
        new(s.AccessToken, s.AccessExpiresAt, s.RefreshToken, s.RefreshExpiresAt, s.SessionId, s.Account.Id);

    private sealed record RefreshOutcome(SessionState State, SessionData? Session);
}
