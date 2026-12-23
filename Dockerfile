# ── Etapa 1: build ────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore em camada própria (só refaz quando um .csproj muda)
COPY global.json ArkaPro.App.Bff.slnx ./
COPY ArkaPro.App.Bff.Core/ArkaPro.App.Bff.Core.csproj ArkaPro.App.Bff.Core/
COPY ArkaPro.App.Bff/ArkaPro.App.Bff.csproj ArkaPro.App.Bff/
RUN dotnet restore ArkaPro.App.Bff/ArkaPro.App.Bff.csproj

COPY . .
RUN dotnet publish ArkaPro.App.Bff/ArkaPro.App.Bff.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# ── Etapa 2: runtime ──────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
# A imagem oficial já escuta na 8080 (ASPNETCORE_HTTP_PORTS)
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

COPY --from=build /app/publish .

# Chaves do Data Protection (cifram o cookie de sessão): volume, senão todos saem a cada deploy
RUN mkdir -p /keys && chown $APP_UID /keys
VOLUME /keys

# Usuário sem privilégios (já existe na imagem oficial)
USER $APP_UID

ENTRYPOINT ["dotnet", "ArkaPro.App.Bff.dll"]
