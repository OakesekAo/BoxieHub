FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY BoxieHub/BoxieHub.csproj BoxieHub/
COPY BoxieHub.Client/BoxieHub.Client.csproj BoxieHub.Client/
RUN dotnet restore BoxieHub/BoxieHub.csproj
COPY BoxieHub/ BoxieHub/
COPY BoxieHub.Client/ BoxieHub.Client/
RUN dotnet publish BoxieHub/BoxieHub.csproj --no-restore -c Release -o /out /p:UseAppHost=false

FROM node:24-bookworm-slim AS javascript

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG YTDLP_RELEASE=latest
COPY --from=javascript /usr/local/bin/node /usr/local/bin/node
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl libatomic1 ffmpeg \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /opt/yt-dlp \
    && case "$(dpkg --print-architecture)" in amd64) asset=yt-dlp_linux;; arm64) asset=yt-dlp_linux_aarch64;; *) exit 1;; esac \
    && if [ "$YTDLP_RELEASE" = latest ]; then release_url=https://github.com/yt-dlp/yt-dlp/releases/latest/download; \
       else release_url="https://github.com/yt-dlp/yt-dlp/releases/download/$YTDLP_RELEASE"; fi \
    && curl -fsSL "$release_url/$asset" -o "/opt/yt-dlp/$asset" \
    && curl -fsSL "$release_url/SHA2-256SUMS" -o /tmp/yt-dlp-checksums \
    && (cd /opt/yt-dlp && grep "  $asset\$" /tmp/yt-dlp-checksums | sha256sum -c -) \
    && mv "/opt/yt-dlp/$asset" /opt/yt-dlp/yt-dlp \
    && chmod 755 /opt/yt-dlp/yt-dlp && chown -R app:app /opt/yt-dlp \
    && rm /tmp/yt-dlp-checksums
WORKDIR /app
COPY --from=build --chown=app:app /out .
RUN rm -f appsettings.Development.json && mkdir -p /home/app/.local/share/BoxieHub/DataProtectionKeys && chown -R app:app /home/app
ENV ASPNETCORE_URLS=http://127.0.0.1:8781 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/home/app \
    PATH=/opt/yt-dlp:$PATH
USER app
ENTRYPOINT ["/bin/sh","-c","dotnet BoxieHub.dll --migrate=true && exec dotnet BoxieHub.dll"]
