# ArkaPro.App.Bff

Porta de entrada do app Arka. Todo o tráfego do front passa por aqui.

- **Sessão:** fica num cookie **HttpOnly** cifrado. O token nunca chega ao JavaScript nem ao `localStorage`.
- **Login, cadastro, Google e senha:** são feitos no **ArkaPro.Auth.Api**.
- **O resto de `/api/**`:** vai para o **arkapro-api** (YARP), com `Authorization: Bearer <token RS256>`, que o BFF anexa a partir da sessão.

```
Navegador ──cookie + X-CSRF-Token──▶ BFF ──Bearer──▶ arkapro-api   (rede interna)
                                      └──X-Api-Key──▶ ArkaPro.Auth.Api
```

## Projetos

| Projeto | O que tem |
|---|---|
| `ArkaPro.App.Bff.Core` | Sessão (`SessionManager`, `SessionCookie`), CSRF, `/api/auth/*`, proxy (YARP), clientes do Auth e do app |
| `ArkaPro.App.Bff` | Host: `Program.cs`, `/health`, `/health/details` |

## Como funciona

**Cookie de sessão.**
- **Nome e flags:** `__Host-arka_session`, `HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/`, 30 dias.
- **Conteúdo:** token de acesso, refresh, validade e `sid`, cifrados com ASP.NET Data Protection.
- **Chaves:** ficam em `/keys`, que precisa ser um volume. Sem ele, cada deploy derruba todas as sessões.

**Renovação.** Quando faltam menos de `Bff__RefreshBeforeSeconds` (60 s) para o token vencer, o BFF chama o `refresh` do Auth e regrava o cookie. Isso acontece uma vez por sessão, mesmo com chamadas simultâneas de várias abas.
- **Refresh recusado** (logout, senha redefinida, reuso): o cookie é apagado → 401 → o front vai para o login.
- **Auth fora do ar:** 503, e a sessão é mantida.

**CSRF.** Todo método que não seja GET/HEAD/OPTIONS precisa de:
- `Origin` (ou `Referer`) dentro de `Bff__AllowedOrigins`;
- o header `X-CSRF-Token` igual ao cookie `__Host-arka_csrf` (HttpOnly).

O valor vai ao front no header de resposta `X-CSRF-Token` (exposto no CORS) e em `GET /api/auth/csrf`. Falhou → 403 `csrf_failed`, e o front pede o token de novo uma vez.

**Proxy.**
- `/api/**` vai para o arkapro-api.
- **Na ida:** o BFF tira `Cookie`, `Authorization` e `X-CSRF-Token` que vieram do navegador. Repassa `X-Operational-Unit-Id` e `X-Forwarded-For/Proto`, e os uploads vão em streaming (até `Bff__MaxRequestBodyBytes`, 110 MB, o mesmo limite do nginx do front).
- **Na volta:** o `Set-Cookie` do app é removido.
- **Anônimas:** `Bff__AnonymousPrefixes` (padrão: `/api/budgets/public`, a aprovação pelo link) passam sem sessão e sem CSRF.
- **Bloqueadas:** `Bff__BlockedPrefixes` (`/api/internal`, `/internal`) → 404.

### Rotas próprias

| Rota | O que faz |
|---|---|
| `POST /api/auth/login` | E-mail e senha |
| `POST /api/users/register` | Cadastro (mesmo corpo de antes) |
| `POST /api/auth/google` | Login com Google. Também responde `NeedsRegistration` / `NeedsLink`, como antes. |
| `POST /api/auth/google/register`, `/api/auth/google/link` | Cadastro e vínculo pelo Google |
| `POST /api/auth/forgot-password`, `/api/auth/reset-password` | Senha |
| `POST /api/auth/logout` | Encerra a sessão no Auth e apaga o cookie |
| `GET /api/auth/session` | Sessão atual. O front chama na abertura do app (401 se não houver sessão). |
| `GET /api/auth/csrf` | Token de CSRF |

As rotas que abrem sessão gravam o cookie e respondem com o `GET api/session` do arkapro-api: `{ user: { id, name, email, plan }, businessId, operationalUnits }`. O corpo nunca traz token.

## Variáveis (`.env.bff`)

```env
ASPNETCORE_ENVIRONMENT=Production

Bff__AllowedOrigins__0=https://app.arkapro.com.br
Bff__SecureCookies=true
Bff__KeysPath=/keys
Bff__RefreshBeforeSeconds=60

# Auth (= Clients__0__ApiKey do .env.auth)
Auth__BaseUrl=http://arkapro-auth-api:8080
Auth__ApiKey=c774973f08ed1d4779d01c36f59348d235702fc4587d7d5a9b9be5f23cb1d0aa

# App
App__BaseUrl=http://arkapro-backend:8080
App__TimeoutSeconds=120
```

## Implantação (já no `docker/vps/docker-compose.yml` e no `publicar.sh`)

### 1. Compose (`docker/vps/docker-compose.yml`)

```yaml
  # BFF: entrada do app (cookie de sessão + proxy para o backend). Único exposto ao nginx do app.
  app-bff:
    image: guuhti/arkapro-app-bff:${ARKA_VERSION:?defina ARKA_VERSION}
    container_name: arkapro-app-bff
    <<: *dotnet
    env_file:
      - .env.bff
    volumes:
      - bff-keys:/keys          # chaves do cookie: sem o volume, cada deploy desloga todo mundo
    depends_on:
      auth-api:
        condition: service_healthy
      backend:
        condition: service_started
    ports:
      - "127.0.0.1:8097:8080"

volumes:
  bff-keys:
```

- **Serviço do Auth:** o `auth-api` está no README do `ArkaPro.Auth.Api`.
- **Backend:** o `backend` pode tirar o `ports: 127.0.0.1:8080:8080` depois da virada. Ele só precisa da rede interna.

### 2. Roteamento do `/api/`

Quem manda `/api/` para o backend é o nginx **de dentro da imagem do front** (`orcapro-front-end/nginx.conf`), não o nginx da VPS. Ele já foi trocado para o BFF:

```nginx
    location ^~ /api/ {
        proxy_pass         http://app-bff:8080;     # antes: http://backend:8080
        proxy_read_timeout 180s;
        client_max_body_size 110m;
        ...
    }
```

- **Compose:** no serviço `frontend`, troque `depends_on: - backend` por `- app-bff`. O nginx não sobe se não achar o nome `app-bff` na rede.
- **nginx da VPS:** `app.arkapro.com.br → 127.0.0.1:3000` continua igual.
- **Porta 8080:** se algum domínio público apontar direto para `127.0.0.1:8080` (o backend), remova-o. O backend deixa de ser público.

### 3. Imagem

`docker build -t guuhti/arkapro-app-bff:<versão> .` (na raiz deste repositório).

### 4. Conferir

```bash
curl -s http://127.0.0.1:8097/health/details   # auth, app e chaves de Data Protection
```

No navegador (DevTools → Application):
- o cookie `__Host-arka_session` aparece como HttpOnly e Secure;
- o `localStorage` não tem `orcapro-token`.

## Desenvolvimento

```bash
dotnet build ArkaPro.App.Bff.slnx
dotnet run --project ArkaPro.App.Bff    # http://localhost:5170
```

Para usar o BFF localmente:
- **Ordem de subida:** Auth (5160), arkapro-api (5056) e BFF (5170).
- **Front:** `VITE_API_URL=http://localhost:5170` no `.env.local`.
- **Em desenvolvimento:** `SecureCookies=false` faz o cookie se chamar `arka_session`, sem `Secure`, e as chaves ficam em `./keys`.
