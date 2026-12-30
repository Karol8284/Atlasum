# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

ENV DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true

COPY Atlasum.slnx global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ ./src/
COPY tests/ ./tests/

RUN dotnet restore src/Atlasum.Web/Atlasum.Web.csproj \
 && dotnet restore src/Atlasum.Console/Atlasum.Console.csproj \
 && dotnet restore tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj \
 && dotnet restore tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj \
 && dotnet restore tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj \
 && dotnet restore tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj \
 && dotnet restore tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj

# Run all non-MAUI automated tests and package vulnerability audit.
FROM build AS test
RUN dotnet test tests/Atlasum.Core.Tests/Atlasum.Core.Tests.csproj -c Release --no-restore \
 && dotnet test tests/Atlasum.IntegrationTests/Atlasum.IntegrationTests.csproj -c Release --no-restore \
 && dotnet test tests/Atlasum.Vault.Tests/Atlasum.Vault.Tests.csproj -c Release --no-restore \
 && dotnet test tests/Atlasum.SecureSync.Tests/Atlasum.SecureSync.Tests.csproj -c Release --no-restore \
 && dotnet test tests/Atlasum.Web.Tests/Atlasum.Web.Tests.csproj -c Release --no-restore

# Publish Linux hosts.
FROM build AS publish
RUN dotnet publish src/Atlasum.Web/Atlasum.Web.csproj \
      -c Release \
      --no-restore \
      -o /app/publish/web \
 && dotnet publish src/Atlasum.Console/Atlasum.Console.csproj \
      -c Release \
      --no-restore \
      -o /app/publish/console

# Runtime image for Atlasum.Web.
# BindAnyInterface is enabled only inside the container; always publish port to 127.0.0.1 on the host:
#   docker run --rm -p 127.0.0.1:5278:5278 -v atlasum-data:/data atlasum-web
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS web
WORKDIR /app

RUN mkdir -p /data && chown -R $APP_UID:$APP_UID /data /app
USER $APP_UID

ENV ASPNETCORE_HTTP_PORTS="" \
    Atlasum__Web__Port=5278 \
    Atlasum__Web__BindAnyInterface=true \
    Atlasum__DatabasePath=/data/atlasum.db \
    Atlasum__Vault__Directory=/data/vaults \
    DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true

COPY --from=publish --chown=$APP_UID:$APP_UID /app/publish/web ./

VOLUME ["/data"]
EXPOSE 5278

ENTRYPOINT ["dotnet", "Atlasum.Web.dll"]
