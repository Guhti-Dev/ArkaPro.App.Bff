using System.Net.Http.Headers;
using ArkaPro.App.Bff.Core.Session;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

namespace ArkaPro.App.Bff.Core.Proxy;

/// <summary>
/// /api/financial/** → ArkaPro.Financial.Api e o resto de /api/** → arkapro-api (YARP). Tira Cookie e Authorization vindos do navegador e põe o
/// Bearer da sessão do cookie. Sem sessão, segue sem token (as rotas públicas funcionam; as
/// outras respondem 401 e o front volta ao login). Uploads e downloads passam em streaming.
/// </summary>
public static class AppProxy
{
    public const string RouteId = "app";
    public const string ClusterId = "app";
    public const string FinancialRouteId = "financial";
    public const string FinancialClusterId = "financial";

    public static IReverseProxyBuilder AddAppProxy(this IServiceCollection services, IConfiguration configuration)
    {
        var app = configuration.GetSection("App").Get<AppServiceOptions>() ?? new AppServiceOptions();
        if (string.IsNullOrWhiteSpace(app.BaseUrl))
            throw new InvalidOperationException("App__BaseUrl não configurada (endereço interno do arkapro-api, ex.: http://arkapro-backend:8080).");

        var routes = new List<RouteConfig>
        {
            new RouteConfig
            {
                RouteId   = RouteId,
                ClusterId = ClusterId,
                // Depois das rotas próprias do BFF (/api/auth/*)
                Order     = 100,
                Match     = new RouteMatch { Path = "/api/{**catch-all}" },
            },
        };
        var clusters = new List<ClusterConfig>
        {
            new ClusterConfig
            {
                ClusterId    = ClusterId,
                Destinations = new Dictionary<string, DestinationConfig> { ["arkapro-api"] = new() { Address = app.BaseUrl } },
                HttpRequest  = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(Math.Clamp(app.TimeoutSeconds, 10, 600)) },
            },
        };

        // Financeiro: mesma sessão e mesmos transforms; ordem menor que a do app para ganhar dele
        var financial = configuration.GetSection("Financial").Get<FinancialServiceOptions>() ?? new FinancialServiceOptions();
        if (!string.IsNullOrWhiteSpace(financial.BaseUrl))
        {
            routes.Add(new RouteConfig
            {
                RouteId   = FinancialRouteId,
                ClusterId = FinancialClusterId,
                Order     = 50,
                Match     = new RouteMatch { Path = "/api/financial/{**catch-all}" },
            });
            clusters.Add(new ClusterConfig
            {
                ClusterId    = FinancialClusterId,
                Destinations = new Dictionary<string, DestinationConfig> { ["arkapro-financial-api"] = new() { Address = financial.BaseUrl } },
                HttpRequest  = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(Math.Clamp(financial.TimeoutSeconds, 10, 600)) },
            });
        }

        return services.AddReverseProxy()
            .LoadFromMemory(routes, clusters)
            .AddTransforms(ctx =>
            {
                ctx.AddRequestHeaderRemove("Cookie");
                ctx.AddRequestHeaderRemove("Authorization");
                ctx.AddRequestHeaderRemove("X-CSRF-Token");
                ctx.AddRequestTransform(t =>
                {
                    if (t.HttpContext.Items[BffGatewayMiddleware.SessionItem] is SessionData session)
                        t.ProxyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                    return ValueTask.CompletedTask;
                });
                // Cookies que valem são só os do BFF (sessão renovada, CSRF), gravados antes do
                // proxy. Os do app não passam. Um AddResponseHeaderRemove("Set-Cookie") apagaria
                // também os do BFF, e a sessão renovada se perderia.
                ctx.AddResponseTransform(t =>
                {
                    var own = t.HttpContext.Items[BffGatewayMiddleware.OwnCookiesItem] as string[] ?? [];
                    t.HttpContext.Response.Headers.SetCookie = own;
                    return ValueTask.CompletedTask;
                });
            });
    }
}
