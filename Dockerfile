# syntax=docker/dockerfile:1.7

# ==============================================================================
# Stage 1: Deterministic Restore & Release Publish (Pinned .NET 10 SDK)
# ==============================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG APP_VERSION=1.0.0-dev
ARG SOURCE_COMMIT=unknown
WORKDIR /src

# Copy build configuration and project/lock manifests first for optimal layer caching
COPY global.json Directory.Build.props NuGet.config .editorconfig ./
COPY src/ ./src/

# Enforce locked dependency restoration and NuGetAudit policy (moderate + High/Critical as errors)
RUN --mount=type=cache,id=northstar-nuget,target=/root/.nuget/packages \
    dotnet restore src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj \
    --locked-mode

# Publish framework-dependent Release artifact with embedded version and commit provenance
RUN --mount=type=cache,id=northstar-nuget,target=/root/.nuget/packages \
    dotnet publish src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    -p:ContinuousIntegrationBuild=true \
    -p:Version="${APP_VERSION}" \
    -p:SourceRevisionId="${SOURCE_COMMIT}" \
    && rm -f /app/publish/appsettings.Development.json

# ==============================================================================
# Stage 2: Hardened Non-Root ASP.NET Core 10 Runtime Image
# ==============================================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS final
ARG APP_VERSION=1.0.0-dev
ARG SOURCE_COMMIT=unknown
ARG BUILD_DATE=unknown

LABEL org.opencontainers.image.title="NorthStarRebuilt API" \
      org.opencontainers.image.description="NorthStarRebuilt .NET 10 Modular Monolith E-Commerce API" \
      org.opencontainers.image.version="${APP_VERSION}" \
      org.opencontainers.image.revision="${SOURCE_COMMIT}" \
      org.opencontainers.image.created="${BUILD_DATE}" \
      org.opencontainers.image.source="https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt" \
      org.opencontainers.image.licenses="MIT"

WORKDIR /app

# curl is required for container HEALTHCHECK probes; clean apt lists to minimize attack surface
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

# Copy published artifacts as root-owned read-only files so non-root runtime user cannot tamper with binaries
COPY --from=build --chown=root:root /app/publish ./
COPY --chown=root:root docker-entrypoint.sh /app/docker-entrypoint.sh
RUN sed -i 's/\r$//' /app/docker-entrypoint.sh \
    && chmod -R a-w /app \
    && chmod 0555 /app/docker-entrypoint.sh

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -sf http://127.0.0.1:8080/health/live > /dev/null || exit 1

ENTRYPOINT ["/app/docker-entrypoint.sh"]
