# NitroPlay Server (Jellyfin 12.4 fork + NitroPlay Web fork)
ARG DOTNET_VERSION=10.0
ARG NODEJS_VERSION=24
ARG OS_VERSION=trixie
ARG FFMPEG_PACKAGE=jellyfin-ffmpeg8
ARG TARGETARCH=amd64
ARG JELLYFIN_VERSION=12.4.0
ARG WEB_REPO=https://github.com/itrio/nitroplay-web.git
ARG WEB_REF=nitroplay
ARG WEB_COMMIT=da5d96334d3d56c497f9e1d7f846810a56de690b

#
# Stage 1: Build NitroPlay Web client
#
FROM node:${NODEJS_VERSION}-alpine AS web

ARG JELLYFIN_VERSION
ARG WEB_REPO
ARG WEB_REF
ARG WEB_COMMIT
ENV JELLYFIN_VERSION=${JELLYFIN_VERSION}

RUN apk add --no-cache \
    autoconf \
    g++ \
    make \
    libpng-dev \
    gifsicle \
    alpine-sdk \
    automake \
    libtool \
    gcc \
    musl-dev \
    nasm \
    python3 \
    git

WORKDIR /src
RUN echo "Building nitroplay-web ref=${WEB_REF} commit=${WEB_COMMIT}" \
 && git clone --depth 1 --branch "${WEB_REF}" "${WEB_REPO}" . \
 && npm ci --no-audit --unsafe-perm \
 && npm run build:production \
 && mv dist /web

#
# Stage 2: Build NitroPlay Server (.NET 10)
#
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS server

ARG TARGETARCH
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1

WORKDIR /src
COPY . .

RUN DOTNET_ARCH=$([ "${TARGETARCH}" = "arm64" ] && echo "arm64" || echo "x64") \
 && dotnet publish Jellyfin.Server \
    --arch "${DOTNET_ARCH}" \
    --configuration Release \
    --output /server \
    --self-contained \
    -p:DebugSymbols=false \
    -p:DebugType=none

#
# Stage 3: Final Runtime Image (LinuxServer /config layout compatible)
#
FROM debian:${OS_VERSION}-slim AS runtime

ARG OS_VERSION
ARG FFMPEG_PACKAGE
ARG TARGETARCH
ARG JELLYFIN_VERSION

ENV DEBIAN_FRONTEND="noninteractive" \
    LC_ALL="en_US.UTF-8" \
    LANG="en_US.UTF-8" \
    LANGUAGE="en_US:en" \
    HOME="/config" \
    PUID="1000" \
    PGID="1000" \
    JELLYFIN_DATA_DIR="/config/data" \
    JELLYFIN_CONFIG_DIR="/config" \
    JELLYFIN_CACHE_DIR="/config/cache" \
    JELLYFIN_LOG_DIR="/config/log" \
    JELLYFIN_WEB_DIR="/jellyfin/jellyfin-web" \
    JELLYFIN_FFMPEG="/usr/lib/jellyfin-ffmpeg/ffmpeg" \
    XDG_CACHE_HOME="/config/cache" \
    MALLOC_TRIM_THRESHOLD_="131072" \
    HEALTHCHECK_URL="http://127.0.0.1:8096/health"

RUN apt-get update \
 && apt-get install --no-install-recommends --no-install-suggests --yes \
    ca-certificates \
    gnupg \
    curl \
 && mkdir -p /etc/apt/keyrings \
 && curl -fsSL https://repo.jellyfin.org/jellyfin_team.gpg.key \
    | gpg --dearmor -o /etc/apt/keyrings/jellyfin.gpg \
 && printf 'Types: deb\nURIs: https://repo.jellyfin.org/debian\nSuites: %s\nComponents: main\nArchitectures: %s\nSigned-By: /etc/apt/keyrings/jellyfin.gpg\n' "${OS_VERSION}" "${TARGETARCH}" \
    > /etc/apt/sources.list.d/jellyfin.sources \
 && apt-get update \
 && apt-get install --no-install-recommends --no-install-suggests --yes \
    ${FFMPEG_PACKAGE} \
    gosu \
    openssl \
    locales \
    libicu76 \
    libfontconfig1 \
    libfreetype6 \
    libjemalloc2 \
    libdrm2 \
    fonts-dejavu-core \
    fonts-noto-core \
    fonts-noto-cjk \
 && sed -i -e 's/# en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen \
 && locale-gen \
 && apt-get remove gnupg --yes \
 && apt-get clean autoclean --yes \
 && apt-get autoremove --yes \
 && rm -rf /var/cache/apt/archives* /var/lib/apt/lists/*

RUN mkdir -p /usr/lib/jellyfin \
 && if [ -f "/usr/lib/x86_64-linux-gnu/libjemalloc.so.2" ]; then \
        ln -s /usr/lib/x86_64-linux-gnu/libjemalloc.so.2 /usr/lib/jellyfin/libjemalloc.so.2; \
    elif [ -f "/usr/lib/aarch64-linux-gnu/libjemalloc.so.2" ]; then \
        ln -s /usr/lib/aarch64-linux-gnu/libjemalloc.so.2 /usr/lib/jellyfin/libjemalloc.so.2; \
    fi

ENV LD_PRELOAD=/usr/lib/jellyfin/libjemalloc.so.2

COPY --from=server /server /jellyfin
COPY --from=web /web /jellyfin/jellyfin-web
COPY docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh
RUN sed -i 's/\r$//' /usr/local/bin/docker-entrypoint.sh \
 && chmod +x /usr/local/bin/docker-entrypoint.sh

LABEL org.opencontainers.image.source="https://github.com/itrio/nitroplay-server" \
      org.opencontainers.image.title="NitroPlay Server" \
      org.opencontainers.image.description="NitroPlay Media Server (Jellyfin fork)" \
      org.opencontainers.image.version="${JELLYFIN_VERSION}"

EXPOSE 8096
VOLUME /config
ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]

HEALTHCHECK --interval=30s --timeout=30s --start-period=15s --retries=3 \
    CMD curl --noproxy '127.0.0.1,localhost' -fsS "${HEALTHCHECK_URL}" || exit 1
