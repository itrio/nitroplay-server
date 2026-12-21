#!/usr/bin/env bash
set -euo pipefail

mkdir -p \
    "${JELLYFIN_CONFIG_DIR:-/config}" \
    "${JELLYFIN_DATA_DIR:-/config/data}" \
    "${JELLYFIN_DATA_DIR:-/config/data}/plugins/configurations" \
    "${JELLYFIN_DATA_DIR:-/config/data}/transcodes" \
    "${JELLYFIN_CACHE_DIR:-/config/cache}" \
    "${JELLYFIN_LOG_DIR:-/config/log}"

if [ "$(id -u)" = "0" ] && [ -n "${PUID:-}" ] && [ -n "${PGID:-}" ]; then
    if ! getent group "${PGID}" >/dev/null 2>&1; then
        groupadd -g "${PGID}" nitroplay
    fi
    if ! getent passwd "${PUID}" >/dev/null 2>&1; then
        useradd -u "${PUID}" -g "${PGID}" -d "${HOME:-/config}" -s /bin/bash -M nitroplay
    fi

    # Ensure top-level config/data dirs are writable by PUID:PGID without slow recursive chown on 5GB+ metadata
    chown "${PUID}:${PGID}" \
        "${JELLYFIN_CONFIG_DIR:-/config}" \
        "${JELLYFIN_DATA_DIR:-/config/data}" \
        "${JELLYFIN_DATA_DIR:-/config/data}/plugins" \
        "${JELLYFIN_DATA_DIR:-/config/data}/plugins/configurations" \
        "${JELLYFIN_DATA_DIR:-/config/data}/transcodes" \
        "${JELLYFIN_CACHE_DIR:-/config/cache}" \
        "${JELLYFIN_LOG_DIR:-/config/log}" 2>/dev/null || true

    exec gosu "${PUID}:${PGID}" /jellyfin/jellyfin --ffmpeg="${JELLYFIN_FFMPEG:-/usr/lib/jellyfin-ffmpeg/ffmpeg}" "$@"
fi

exec /jellyfin/jellyfin --ffmpeg="${JELLYFIN_FFMPEG:-/usr/lib/jellyfin-ffmpeg/ffmpeg}" "$@"
