# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG SOURCE_COMMIT=unknown
WORKDIR /src

COPY . .

# Enforce the same NuGetAudit policy as Directory.Build.props (moderate + High/Critical as errors)
# and use --locked-mode for reproducible dependency restoration.
RUN --mount=type=cache,id=northstar-nuget,target=/root/.nuget/packages \
    dotnet restore src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj \
    --locked-mode

RUN --mount=type=cache,id=northstar-nuget,target=/root/.nuget/packages \
    dotnet publish src/Host/NorthStarRebuilt/NorthStarRebuilt.csproj \
    -c Release \
    -o /app/publish \
    --no-restore \
    -p:ContinuousIntegrationBuild=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
ARG SOURCE_COMMIT=unknown
LABEL org.opencontainers.image.source="https://github.com/mahmoud-abdalmaksoud/NorthStarRebuilt" \
      org.opencontainers.image.revision="${SOURCE_COMMIT}" \
      org.opencontainers.image.title="NorthStarRebuilt API"

WORKDIR /app

# curl is required by container health checks (both Dockerfile HEALTHCHECK and docker-compose.yml)
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build --chown=$APP_UID:$APP_UID /app/publish ./
COPY --chown=$APP_UID:$APP_UID docker-entrypoint.sh /app/docker-entrypoint.sh
RUN sed -i 's/\r$//' /app/docker-entrypoint.sh && chmod 0555 /app/docker-entrypoint.sh

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -sf http://127.0.0.1:8080/health/live > /dev/null || exit 1

ENTRYPOINT ["/app/docker-entrypoint.sh"]
