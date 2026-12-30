using ArkaPro.App.Bff.Core;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddBff(builder.Configuration, builder.Environment);

// IP real do usuário vem do nginx (repassado ao Auth para limites e auditoria)
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// Uploads passam pelo BFF: plantas do orçamento com IA vão até 5 × 20 MB (o nginx do front aceita 110 MB)
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = builder.Configuration.GetValue<long>("Bff:MaxRequestBodyBytes", 110L * 1024 * 1024));

var app = builder.Build();

app.UseForwardedHeaders();

app.MapGet("/health", () => Results.Text("ok"));
app.MapGet("/health/details", async (IHttpClientFactory http, IOptions<AuthServiceOptions> auth, IOptions<BusinessServiceOptions> businessOptions, IOptions<AppServiceOptions> appOptions,
    IOptions<FinancialServiceOptions> financial, IOptions<SalesServiceOptions> sales, IOptions<CustomerServiceOptions> customer, IConfiguration configuration,
    IKeyManager keys, CancellationToken ct) =>
{
    async Task<string> Ping(string baseUrl)
    {
        try
        {
            using var r = await http.CreateClient("health").GetAsync($"{baseUrl.TrimEnd('/')}/health", ct);
            return r.IsSuccessStatusCode ? "ok" : $"status {(int)r.StatusCode}";
        }
        catch (Exception)
        {
            return "unavailable";
        }
    }
    var now = DateTimeOffset.UtcNow;
    return Results.Json(new
    {
        auth = await Ping(auth.Value.BaseUrl),
        app = await Ping(appOptions.Value.BaseUrl),
        business = await Ping(businessOptions.Value.BaseUrl),
        customer = await Ping(customer.Value.BaseUrl),
        order = await Ping(configuration["Order:BaseUrl"] ?? string.Empty),
        financial = string.IsNullOrWhiteSpace(financial.Value.BaseUrl) ? "disabled" : await Ping(financial.Value.BaseUrl),
        sales = string.IsNullOrWhiteSpace(sales.Value.BaseUrl) ? "disabled" : await Ping(sales.Value.BaseUrl),
        dataProtection = new { keys = keys.GetAllKeys().Count(k => !k.IsRevoked && k.ExpirationDate > now) },
    });
});

app.UseBff();

app.Run();

public partial class Program;
