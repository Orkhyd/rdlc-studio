# syntax=docker/dockerfile:1

FROM node:22-bookworm-slim AS web
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npx tsc -b && npx vite build

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS dotnet
WORKDIR /src
COPY Directory.Build.props nuget.config ./
COPY data/*.csproj data/
COPY engine/*.csproj engine/
COPY server/*.csproj server/
COPY cli/*.csproj cli/
RUN dotnet restore server/RdlcStudio.Server.csproj -r linux-x64 \
 && dotnet restore cli/RdlcStudio.Cli.csproj -r win-x64
COPY data/ data/
COPY engine/ engine/
COPY server/ server/
COPY cli/ cli/
RUN dotnet publish server -c Release -r linux-x64 --self-contained false --no-restore -o /out/server \
 && dotnet publish cli -c Release -r win-x64 --self-contained true --no-restore -o /out/engine

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
ARG WINE_VERSION=11.0.0.0~bookworm-1
RUN dpkg --add-architecture i386 \
 && apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates fontconfig fonts-liberation fonts-dejavu-core \
 && mkdir -pm755 /etc/apt/keyrings \
 && curl -fsSL -o /etc/apt/keyrings/winehq-archive.key https://dl.winehq.org/wine-builds/winehq.key \
 && curl -fsSL -o /etc/apt/sources.list.d/winehq-bookworm.sources https://dl.winehq.org/wine-builds/debian/dists/bookworm/winehq-bookworm.sources \
 && apt-get update \
 && apt-get install -y --no-install-recommends winehq-stable=${WINE_VERSION} wine-stable=${WINE_VERSION} wine-stable-amd64=${WINE_VERSION} wine-stable-i386=${WINE_VERSION} libfreetype6 libfontconfig1 libgnutls30 \
 && fc-cache -f \
 && rm -rf /var/lib/apt/lists/* \
 && groupadd --system --gid 10001 rdlc \
 && useradd --system --uid 10001 --gid rdlc --home-dir /home/rdlc --create-home --shell /usr/sbin/nologin rdlc \
 && install -d -o rdlc -g rdlc -m 0700 /home/rdlc/.wine
COPY deploy/fonts.reg /opt/fonts.reg
COPY --from=dotnet /out/server /app/server
COPY --from=dotnet /out/engine /app/engine
COPY --from=web /src/server/wwwroot /app/server/wwwroot
COPY samples/ /app/samples/
COPY deploy/entrypoint.sh deploy/engine.sh /app/
RUN chmod -R a=rX /app /opt/fonts.reg && chmod 0555 /app/entrypoint.sh /app/engine.sh
USER rdlc
WORKDIR /home/rdlc
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_gcServer=0 \
    PORT=4430 \
    RDLC_PUBLIC_MODE=true \
    RDLC_SAMPLES_DIR=/app/samples \
    RDLC_WORK_DIR=/tmp/rdlc-work \
    RDLC_DEFAULT_REPORT=SalesInvoice.rdlc \
    RDLC_ENGINE_COMMAND=/app/engine.sh \
    RDLC_PNG_VIA_PDF=1 \
    RDLC_STUDIO_SETTINGS=/tmp/rdlc-settings.json \
    WINEPREFIX=/home/rdlc/.wine \
    WINEDEBUG=-all \
    XDG_CACHE_HOME=/tmp/.cache \
    XDG_RUNTIME_DIR=/tmp/xdg \
    WINEDLLOVERRIDES="winemenubuilder.exe=d"
EXPOSE 4430
HEALTHCHECK --interval=30s --timeout=5s --start-period=180s --retries=3 \
  CMD curl -fsS http://127.0.0.1:4430/api/health || exit 1
ENTRYPOINT ["/app/entrypoint.sh"]
