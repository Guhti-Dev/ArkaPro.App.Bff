namespace ArkaPro.App.Bff.Core;

/// <summary>Configuração do BFF (seção Bff).</summary>
public class BffOptions
{
    /// <summary>Endereços do front que podem chamar o BFF com cookie (CORS e conferência de Origin).</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>
    /// Cookies só por HTTPS, com prefixo __Host- (padrão). Em desenvolvimento por http pode ser
    /// false: os cookies perdem o prefixo e o Secure.
    /// </summary>
    public bool SecureCookies { get; set; } = true;

    /// <summary>Pasta das chaves do Data Protection (volume /keys no container).</summary>
    public string KeysPath { get; set; } = "/keys";

    /// <summary>Renova o token de acesso quando faltar menos que isto para vencer.</summary>
    public int RefreshBeforeSeconds { get; set; } = 60;

    /// <summary>
    /// Caminhos que funcionam sem sessão e sem CSRF (o app decide o que é público). Hoje: a
    /// aprovação de orçamento pelo link enviado ao cliente.
    /// </summary>
    public List<string> AnonymousPrefixes { get; set; } = ["/api/budgets/public"];

    /// <summary>Caminhos do app que nunca passam pelo BFF (rotas internas entre serviços).</summary>
    public List<string> BlockedPrefixes { get; set; } = ["/api/internal", "/internal"];
}

/// <summary>Serviço de autenticação (seção Auth). ApiKey = a do "bff" em Clients do Auth.</summary>
public class AuthServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 20;
}

/// <summary>
/// Financeiro (ArkaPro.Financial.Api), destino de /api/financial/** (seção Financial). Vazio = a
/// rota não existe (cai no app e responde 404).
/// </summary>
public class FinancialServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>
/// Vendas (ArkaPro.Sales.Api), destino de /api/sales/** (seção Sales). Vazio = a rota não existe
/// (cai no app e responde 404).
/// </summary>
public class SalesServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>
/// ArkaPro.Business.Api, destino padrão do proxy (seção Business): empresa, onboarding, arquivos,
/// notificações, assinatura e tudo o que não for de App, Customer ou Order.
/// </summary>
public class BusinessServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 120;
}

/// <summary>
/// ArkaPro.App.Api (seção App): a conta e as organizações do usuário (/api/organizations/**) e a
/// troca da organização ativa.
/// </summary>
public class AppServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>ArkaPro.Customer.Api (seção Customer): clientes, perfil e sessão do app.</summary>
public class CustomerServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>ArkaPro.Order.Api (seção Order): orçamentos (inclusive o link público), configurações e catálogo.</summary>
public class OrderServiceOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 120;
}
