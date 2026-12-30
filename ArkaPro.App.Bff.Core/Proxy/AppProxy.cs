using System.Net.Http.Headers;
using ArkaPro.App.Bff.Core.Session;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

namespace ArkaPro.App.Bff.Core.Proxy;

/// <summary>
/// Roteia por prefixo (YARP): /api/financial/** → ArkaPro.Financial.Api; /api/sales/** → ArkaPro.Sales.Api; organizações →
/// ArkaPro.App.Api; clientes, perfil e sessão → ArkaPro.Customer.Api; orçamentos, configurações e
/// catálogo → ArkaPro.Order.Api; o resto de /api/** → ArkaPro.Business.Api (seção Business). Tira Cookie e Authorization vindos do navegador e põe o
/// Bearer da sessão do cookie. Sem sessão, segue sem token (as rotas públicas funcionam; as
/// outras respondem 401 e o front volta ao login). Uploads e downloads passam em streaming.
/// </summary>
public static class AppProxy
{
    public const string RouteId = "app";
    public const string ClusterId = "app";
    public const string FinancialRouteId = "financial";
    public const string FinancialClusterId = "financial";
    public const string SalesRouteId = "sales";
    public const string SalesClusterId = "sales";
    public const string CustomerClusterId = "customer";
    public const string OrderClusterId = "order";
    public const string AppClusterId = "app-api";

    /// <summary>Prefixos (depois de /api/) que vão para o ArkaPro.App.Api.</summary>
    public static readonly string[] AppPrefixes = ["organizations", "account"];

    /// <summary>Prefixos (depois de /api/) que vão para o ArkaPro.Customer.Api.</summary>
    public static readonly string[] CustomerPrefixes = ["clients", "profile", "session"];

    /// <summary>Prefixos (depois de /api/) que vão para o ArkaPro.Order.Api (inclui /api/budgets/public, anônima).</summary>
    public static readonly string[] OrderPrefixes =
        ["budgets", "budget-settings", "budget-sections", "budget-analyses", "services", "categories", "unit-of-measures"];

    public static IReverseProxyBuilder AddAppProxy(this IServiceCollection services, IConfiguration configuration)
    {
        var business = configuration.GetSection("Business").Get<BusinessServiceOptions>() ?? new BusinessServiceOptions();
        if (string.IsNullOrWhiteSpace(business.BaseUrl))
            throw new InvalidOperationException("Business__BaseUrl não configurada (endereço interno do ArkaPro.Business.Api, ex.: http://arkapro-business-api:8080).");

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
                Destinations = new Dictionary<string, DestinationConfig> { ["arkapro-business-api"] = new() { Address = business.BaseUrl } },
                HttpRequest  = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(Math.Clamp(business.TimeoutSeconds, 10, 600)) },
            },
        };

        // Customer e Order: mesma sessão e mesmos transforms; ordem menor que a do Business para ganhar dele.
        // Cada prefixo tem duas rotas: o próprio caminho (/api/clients) e o que vem depois (/api/clients/...).
        var customer = configuration.GetSection("Customer").Get<CustomerServiceOptions>() ?? new CustomerServiceOptions();
        var order = configuration.GetSection("Order").Get<OrderServiceOptions>() ?? new OrderServiceOptions();
        AddService(routes, clusters, CustomerClusterId, "arkapro-customer-api", customer.BaseUrl, customer.TimeoutSeconds, CustomerPrefixes);
        AddService(routes, clusters, OrderClusterId, "arkapro-order-api", order.BaseUrl, order.TimeoutSeconds, OrderPrefixes);
        var appApi = configuration.GetSection("App").Get<AppServiceOptions>() ?? new AppServiceOptions();
        AddService(routes, clusters, AppClusterId, "arkapro-app-api", appApi.BaseUrl, appApi.TimeoutSeconds, AppPrefixes);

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

        // Vendas: mesmo esquema do Financeiro (fotos dos produtos em /api/sales/media/**, sem login)
        var sales = configuration.GetSection("Sales").Get<SalesServiceOptions>() ?? new SalesServiceOptions();
        if (!string.IsNullOrWhiteSpace(sales.BaseUrl))
        {
            routes.Add(new RouteConfig
            {
                RouteId   = SalesRouteId,
                ClusterId = SalesClusterId,
                Order     = 50,
                Match     = new RouteMatch { Path = "/api/sales/{**catch-all}" },
            });
            clusters.Add(new ClusterConfig
            {
                ClusterId    = SalesClusterId,
                Destinations = new Dictionary<string, DestinationConfig> { ["arkapro-sales-api"] = new() { Address = sales.BaseUrl } },
                HttpRequest  = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(Math.Clamp(sales.TimeoutSeconds, 10, 600)) },
            });
        }

        return Build(services, routes, clusters);
    }

    private static void AddService(List<RouteConfig> routes, List<ClusterConfig> clusters, string clusterId, string destination,
        string baseUrl, int timeoutSeconds, IEnumerable<string> prefixes)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            throw new InvalidOperationException($"BaseUrl de {destination} não configurada.");
        foreach (var prefix in prefixes)
        {
            routes.Add(new RouteConfig { RouteId = $"{clusterId}-{prefix}", ClusterId = clusterId, Order = 60, Match = new RouteMatch { Path = $"/api/{prefix}" } });
            routes.Add(new RouteConfig { RouteId = $"{clusterId}-{prefix}-sub", ClusterId = clusterId, Order = 60, Match = new RouteMatch { Path = $"/api/{prefix}/{{**rest}}" } });
        }
        clusters.Add(new ClusterConfig
        {
            ClusterId    = clusterId,
            Destinations = new Dictionary<string, DestinationConfig> { [destination] = new() { Address = baseUrl } },
            HttpRequest  = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 600)) },
        });
    }

    private static IReverseProxyBuilder Build(IServiceCollection services, List<RouteConfig> routes, List<ClusterConfig> clusters)
    {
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
