using ArkaPro.App.Bff.Core.Clients;
using ArkaPro.App.Bff.Core.Endpoints;
using ArkaPro.App.Bff.Core.Proxy;
using ArkaPro.App.Bff.Core.Security;
using ArkaPro.App.Bff.Core.Session;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ArkaPro.App.Bff.Core;

public static class DependencyInjection
{
    public const string CorsPolicy = "app";

    public static IServiceCollection AddBff(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.Configure<BffOptions>(configuration.GetSection("Bff"));
        services.Configure<AuthServiceOptions>(configuration.GetSection("Auth"));
        services.Configure<BusinessServiceOptions>(configuration.GetSection("Business"));
        services.Configure<AppServiceOptions>(configuration.GetSection("App"));
        services.Configure<FinancialServiceOptions>(configuration.GetSection("Financial"));
        services.Configure<SalesServiceOptions>(configuration.GetSection("Sales"));
        services.Configure<CustomerServiceOptions>(configuration.GetSection("Customer"));
        var bff  = configuration.GetSection("Bff").Get<BffOptions>() ?? new BffOptions();
        var auth = configuration.GetSection("Auth").Get<AuthServiceOptions>() ?? new AuthServiceOptions();

        if (string.IsNullOrWhiteSpace(auth.BaseUrl) || string.IsNullOrWhiteSpace(auth.ApiKey))
            throw new InvalidOperationException("Auth__BaseUrl e Auth__ApiKey são obrigatórios (endereço interno do ArkaPro.Auth.Api e a chave do bff em Clients de lá).");
        if (string.IsNullOrWhiteSpace(configuration["Customer:BaseUrl"]) || string.IsNullOrWhiteSpace(configuration["Order:BaseUrl"])
            || string.IsNullOrWhiteSpace(configuration["App:BaseUrl"]))
            throw new InvalidOperationException("Customer__BaseUrl, Order__BaseUrl e App__BaseUrl são obrigatórios (endereços internos do ArkaPro.Customer.Api, do ArkaPro.Order.Api e do ArkaPro.App.Api).");
        if (bff.AllowedOrigins.Count == 0)
            throw new InvalidOperationException("Bff__AllowedOrigins__0 é obrigatório (endereço do front, ex.: https://app.arkapro.com.br).");

        // Cookie cifrado com chaves em disco (volume): sem volume, todo deploy desloga todo mundo
        var keysPath = Path.IsPathRooted(bff.KeysPath) ? bff.KeysPath : Path.Combine(environment.ContentRootPath, bff.KeysPath);
        services.AddDataProtection()
            .SetApplicationName("arkapro-app-bff")
            .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

        services.AddSingleton<SessionCookie>();
        services.AddSingleton<SessionManager>();
        services.AddSingleton<CsrfProtection>();
        services.AddSingleton<AuthClient>();
        services.AddSingleton<AppSessionClient>();
        services.AddSingleton<OrganizationClient>();
        services.AddHttpClient(AuthClient.HttpClientName, h => h.Timeout = TimeSpan.FromSeconds(Math.Clamp(auth.TimeoutSeconds, 3, 60)));
        services.AddHttpClient(AppSessionClient.HttpClientName, h => h.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient(OrganizationClient.HttpClientName, h => h.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient("health", h => h.Timeout = TimeSpan.FromSeconds(5));

        services.AddCors(o => o.AddPolicy(CorsPolicy, p => p
            .WithOrigins(bff.AllowedOrigins.Select(x => x.TrimEnd('/')).ToArray())
            .AllowCredentials()
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders(CsrfProtection.HeaderName, "Content-Disposition")
            .SetPreflightMaxAge(TimeSpan.FromHours(1))));

        services.AddAppProxy(configuration);
        return services;
    }

    public static WebApplication UseBff(this WebApplication app)
    {
        app.UseCors(CorsPolicy);
        app.UseMiddleware<BffGatewayMiddleware>();
        app.MapBffAuth();
        app.MapReverseProxy();
        return app;
    }
}
