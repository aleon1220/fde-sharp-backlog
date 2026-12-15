# Stage 1: Build & Publish (.NET 10 SDK)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

ARG NUGET_PROXY_FEED_URL=""
ARG NUGET_PROXY_ONLY="false"
ARG COPILOT_SKIP_CLI_DOWNLOAD="true"
ENV NUGET_ENABLE_ENHANCED_HTTP_RETRY=true \
    NUGET_ENHANCED_MAX_NETWORK_TRY_COUNT=6 \
    NUGET_ENHANCED_NETWORK_RETRY_DELAY_MILLISECONDS=1000 \
    NUGET_RETRY_HTTP_429=true \
    NUGET_OBSERVE_RETRY_AFTER=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=true \
    NUGET_PROXY_FEED_URL="${NUGET_PROXY_FEED_URL}" \
    NUGET_PROXY_ONLY="${NUGET_PROXY_ONLY}"

COPY ["Directory.Build.props", "nuget.config", "./"]
COPY ["src/SmartBacklogAssistant/SmartBacklogAssistant.csproj", "src/SmartBacklogAssistant/packages.lock.json", "src/SmartBacklogAssistant/"]
RUN dotnet restore "src/SmartBacklogAssistant/SmartBacklogAssistant.csproj" --configfile nuget.config --locked-mode

COPY ["prompts/", "prompts/"]
COPY ["assets/badges/", "assets/badges/"]
COPY ["src/SmartBacklogAssistant/", "src/SmartBacklogAssistant/"]
RUN dotnet publish "src/SmartBacklogAssistant/SmartBacklogAssistant.csproj" \
    -c Release \
    -o /app/publish \
    --no-restore \
    -p:UseAppHost=false \
    -p:TreatWarningsAsErrors=true \
    -p:CopilotSkipCliDownload="${COPILOT_SKIP_CLI_DOWNLOAD}"

# Stage 2: Runtime (.NET 10 Runtime, non-root 'app' user UID 1654)
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

ARG IMAGE_VERSION="1.2.0"
ARG IMAGE_REVISION=""
ARG IMAGE_CREATED=""

LABEL org.opencontainers.image.title="SmartBacklogAssistant" \
      org.opencontainers.image.description="AI-first .NET 10 CLI for turning unstructured engineering notes into standardized Jira backlog items (Type01 / Type02)." \
      org.opencontainers.image.source="https://github.com/aleon1220/fde-sharp-backlog" \
      org.opencontainers.image.url="https://github.com/aleon1220/fde-sharp-backlog" \
      org.opencontainers.image.documentation="https://github.com/aleon1220/fde-sharp-backlog/blob/main/docs/operations/containers.md" \
      org.opencontainers.image.vendor="aleon1220" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="${IMAGE_VERSION}" \
      org.opencontainers.image.revision="${IMAGE_REVISION}" \
      org.opencontainers.image.created="${IMAGE_CREATED}"

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=true \
    SBA_WORKSPACE_ROOT=/workspace

COPY --from=build --chown=app:app /app/publish ./
COPY --chown=app:app prompts/ ./prompts/
COPY --chown=app:app samples/ ./samples/

RUN mkdir -p /workspace/smart-backlog-assistant/in /workspace/smart-backlog-assistant/out \
    && chown -R app:app /workspace

# Numeric UID from mcr.microsoft.com/dotnet/runtime (APP_UID=1654 -> user 'app')
# satisfies Kubernetes runAsNonRoot: true image checks even if runAsUser is omitted.
USER $APP_UID

ENTRYPOINT ["dotnet", "SmartBacklogAssistant.dll"]
CMD ["process", "all", "--offline", "--non-interactive"]
