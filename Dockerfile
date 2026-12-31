FROM node:26-bookworm-slim@sha256:91800df00693b328158b9ed5ed77eb28d63afdba500fed37789eed57dc17e214 AS web-build
# The build context excludes `.git`, so the short commit is passed in here and
# read by vite.config.ts (it falls back to "unknown" when absent).
ARG GIT_HASH=unknown
ENV GIT_HASH=${GIT_HASH}
WORKDIR /src
COPY web/package*.json web/
WORKDIR /src/web
RUN npm ci
COPY web/ /src/web/
RUN npm run build

FROM web-build AS sidecar-web-build
RUN npm run build:sidecar

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS api-build
WORKDIR /src
COPY Optimisarr.slnx global.json ./
COPY src/Optimisarr.Api/Optimisarr.Api.csproj src/Optimisarr.Api/
COPY src/Optimisarr.Core/Optimisarr.Core.csproj src/Optimisarr.Core/
COPY src/Optimisarr.Data/Optimisarr.Data.csproj src/Optimisarr.Data/
COPY tests/Optimisarr.Tests/Optimisarr.Tests.csproj tests/Optimisarr.Tests/
COPY tools/Optimisarr.VmafStudy/Optimisarr.VmafStudy.csproj tools/Optimisarr.VmafStudy/
COPY tools/Optimisarr.AudioStudy/Optimisarr.AudioStudy.csproj tools/Optimisarr.AudioStudy/
COPY tools/Optimisarr.ExactCopyStudy/Optimisarr.ExactCopyStudy.csproj tools/Optimisarr.ExactCopyStudy/
COPY tools/Optimisarr.UploadStudy/Optimisarr.UploadStudy.csproj tools/Optimisarr.UploadStudy/
COPY sidecars/windows/src/Optimisarr.Sidecar.Core/Optimisarr.Sidecar.Core.csproj sidecars/windows/src/Optimisarr.Sidecar.Core/
COPY sidecars/native/src/Optimisarr.Sidecar.Native/Optimisarr.Sidecar.Native.csproj sidecars/native/src/Optimisarr.Sidecar.Native/
RUN dotnet restore
COPY . .
COPY --from=web-build /src/src/Optimisarr.Api/wwwroot/ src/Optimisarr.Api/wwwroot/
RUN dotnet publish src/Optimisarr.Api/Optimisarr.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

# Dedicated, dependency-free VMAF measurement binary. This image is multi-architecture
# (linux/amd64 + linux/arm64), includes libvmaf, and is pinned by manifest digest so an upstream
# tag change cannot silently alter Optimisarr's verification toolchain. 9.1 embeds libvmaf 3.2.1,
# including the thread-pool backpressure fix required for bounded v1 measurement.
FROM mwader/static-ffmpeg:9.1@sha256:dd09509d8c2152bfa601c8c20e3dd166bde906d37951b9f7e8bbd922267f5ac9 AS vmaf-ffmpeg

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS sidecar-build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Optimisarr.Core/ src/Optimisarr.Core/
COPY sidecars/windows/src/Optimisarr.Sidecar.Core/ sidecars/windows/src/Optimisarr.Sidecar.Core/
COPY sidecars/linux/src/ sidecars/linux/src/
COPY src/Optimisarr.Api/Metrics/LinuxSystemMetrics.cs src/Optimisarr.Api/Metrics/
RUN dotnet publish sidecars/linux/src/Optimisarr.Sidecar.Linux --configuration Release \
    -p:UseAppHost=false -warnaserror --output /app/sidecar

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS audio-quality-build
WORKDIR /src
RUN apt-get -o Acquire::Retries=5 update && apt-get install -y --no-install-recommends cmake make g++ git python3 \
    && rm -rf /var/lib/apt/lists/*
COPY tools/audio-quality-native/ tools/audio-quality-native/
COPY scripts/build_audio_quality.sh scripts/build_audio_quality.sh
RUN bash scripts/build_audio_quality.sh /audio-build /audio-install

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS image-quality-build
WORKDIR /src
RUN apt-get -o Acquire::Retries=5 update && apt-get install -y --no-install-recommends cmake make g++ git python3 \
    && rm -rf /var/lib/apt/lists/*
COPY tools/image-quality-native/ tools/image-quality-native/
COPY scripts/build_image_quality.sh scripts/build_image_quality.sh
RUN bash scripts/build_image_quality.sh /image-build /image-install

# Real-CUGAN super-resolution engine (experimental, off by default). The official x86-64 release
# is pinned by checksum and verified before extraction; it carries the binary and its three model
# sets. Other architectures get no engine, which the settings report as not installed.
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS realcugan-fetch
ARG TARGETARCH
ARG REALCUGAN_VERSION=20220728
ARG REALCUGAN_SHA256=d745174bd04c0232c89d935b74799311008fda06bea4195f61be5f0f3cc087cb
RUN mkdir -p /opt/realcugan /licenses \
    && if [ "${TARGETARCH:-amd64}" = "amd64" ]; then \
        apt-get -o Acquire::Retries=5 update \
        && apt-get install -y --no-install-recommends ca-certificates curl unzip \
        && curl -fsSL --retry 4 --retry-all-errors --retry-delay 5 -o /tmp/realcugan.zip \
            "https://github.com/nihui/realcugan-ncnn-vulkan/releases/download/${REALCUGAN_VERSION}/realcugan-ncnn-vulkan-${REALCUGAN_VERSION}-ubuntu.zip" \
        && echo "${REALCUGAN_SHA256}  /tmp/realcugan.zip" | sha256sum -c - \
        && unzip -q /tmp/realcugan.zip -d /tmp/realcugan \
        && release="$(find /tmp/realcugan -mindepth 1 -maxdepth 1 -type d)" \
        && cp -r "$release/realcugan-ncnn-vulkan" "$release/models-se" "$release/models-pro" "$release/models-nose" /opt/realcugan/ \
        && cp "$release/LICENSE" /licenses/realcugan-ncnn-vulkan-LICENSE \
        && chmod -R a-w,a+rX /opt/realcugan \
        && chmod 0555 /opt/realcugan/realcugan-ncnn-vulkan; \
    fi

# Real-ESRGAN super-resolution engine, for the live action Real-CUGAN is not trained for. Pinned and
# verified the same way. The release carries no licence file; docker/licenses/realesrgan has them.
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS realesrgan-fetch
ARG TARGETARCH
ARG REALESRGAN_RELEASE=v0.2.5.0
ARG REALESRGAN_BUILD=20220424
ARG REALESRGAN_SHA256=e5aa6eb131234b87c0c51f82b89390f5e3e642b7b70f2b9bbe95b6a285a40c96
RUN mkdir -p /opt/realesrgan \
    && if [ "${TARGETARCH:-amd64}" = "amd64" ]; then \
        apt-get -o Acquire::Retries=5 update \
        && apt-get install -y --no-install-recommends ca-certificates curl unzip \
        && curl -fsSL --retry 4 --retry-all-errors --retry-delay 5 -o /tmp/realesrgan.zip \
            "https://github.com/xinntao/Real-ESRGAN/releases/download/${REALESRGAN_RELEASE}/realesrgan-ncnn-vulkan-${REALESRGAN_BUILD}-ubuntu.zip" \
        && echo "${REALESRGAN_SHA256}  /tmp/realesrgan.zip" | sha256sum -c - \
        && unzip -q /tmp/realesrgan.zip -d /tmp/realesrgan \
        && cp -r /tmp/realesrgan/realesrgan-ncnn-vulkan /tmp/realesrgan/models /opt/realesrgan/ \
        && chmod -R a-w,a+rX /opt/realesrgan \
        && chmod 0555 /opt/realesrgan/realesrgan-ncnn-vulkan; \
    fi

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS media-runtime
WORKDIR /app

# jellyfin-ffmpeg drives transcoding and hardware detection. It supplies NVENC and, crucially, the
# Intel iHD driver + oneVPL runtime for QSV/VA-API on iGPUs like the N100, but its Debian build does
# not include libvmaf. Quality measurement therefore uses the dedicated static binary copied below;
# loudness and image SSIM share it so every optional measurement uses one known toolchain.
RUN apt-get -o Acquire::Retries=5 update \
    && apt-get install -y --no-install-recommends \
        ca-certificates \
        curl \
        ffmpeg \
        gnupg \
        gosu \
        libimage-exiftool-perl \
        libio-compress-perl \
        passwd \
        tzdata \
    && perl -MCompress::Zlib -e 'exit 0' \
    && mkdir -p /etc/apt/keyrings \
    && curl -fsSL --retry 4 --retry-all-errors --retry-delay 5 -o /tmp/jellyfin_team.gpg.key \
        https://repo.jellyfin.org/jellyfin_team.gpg.key \
    && gpg --dearmor -o /etc/apt/keyrings/jellyfin.gpg /tmp/jellyfin_team.gpg.key \
    && rm /tmp/jellyfin_team.gpg.key \
    && . /etc/os-release \
    && printf 'Types: deb\nURIs: https://repo.jellyfin.org/%s\nSuites: %s\nComponents: main\nArchitectures: %s\nSigned-By: /etc/apt/keyrings/jellyfin.gpg\n' \
        "$ID" "$VERSION_CODENAME" "$(dpkg --print-architecture)" \
        > /etc/apt/sources.list.d/jellyfin.sources \
    && apt-get -o Acquire::Retries=5 --error-on=any update \
    && apt-get install -y --no-install-recommends jellyfin-ffmpeg7 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=audio-quality-build /audio-install/bin/optimisarr-audio-quality /app/optimisarr-audio-quality
COPY --from=audio-quality-build /audio-install/share/optimisarr-audio-quality/ /app/licenses/audio-quality/
COPY --from=image-quality-build /image-install/bin/optimisarr-image-quality /app/optimisarr-image-quality
COPY --from=image-quality-build /image-install/share/optimisarr-image-quality/ /app/licenses/image-quality/
COPY --from=vmaf-ffmpeg /ffmpeg /usr/local/lib/optimisarr/ffmpeg-vmaf
COPY --from=vmaf-ffmpeg /ffprobe /usr/local/lib/optimisarr/ffprobe-vmaf
RUN /usr/local/lib/optimisarr/ffmpeg-vmaf -hide_banner -filters 2>&1 \
    | grep -Eq '^[[:space:]].*[[:space:]]libvmaf[[:space:]]' \
    && /usr/local/lib/optimisarr/ffprobe-vmaf -version >/dev/null

FROM media-runtime AS sidecar-runtime
LABEL org.opencontainers.image.title="Optimisarr Linux Sidecar" \
      org.opencontainers.image.description="Paired Linux container worker for Optimisarr with CPU, Intel QSV, VA-API, and NVIDIA NVENC transcoding and strict media verification." \
      org.opencontainers.image.url="https://github.com/Jellman86/optimisarr" \
      org.opencontainers.image.source="https://github.com/Jellman86/optimisarr" \
      org.opencontainers.image.documentation="https://github.com/Jellman86/optimisarr/blob/main/docs/setup/linux-sidecar.md" \
      org.opencontainers.image.licenses="GPL-3.0-only"
# The upscaling engines and what they need, exactly as in the server image below.
RUN apt-get -o Acquire::Retries=5 update \
    && apt-get install -y --no-install-recommends libegl1 libvulkan1 libgomp1 mesa-vulkan-drivers \
    && rm -rf /var/lib/apt/lists/*
COPY --from=realcugan-fetch /opt/realcugan/ /opt/realcugan/
COPY --from=realcugan-fetch /licenses/ /app/licenses/realcugan/
COPY docker/licenses/realcugan/ /app/licenses/realcugan/
COPY --from=realesrgan-fetch /opt/realesrgan/ /opt/realesrgan/
COPY docker/licenses/realesrgan/ /app/licenses/realesrgan/
COPY --from=sidecar-build /app/sidecar/ /app/
COPY --from=sidecar-web-build /src/sidecars/linux/src/Optimisarr.Sidecar.Linux/wwwroot/ /app/wwwroot/
COPY --chmod=0755 sidecars/linux/entrypoint.sh /entrypoint.sh
ENV OPTIMISARR_CONFIG_DIR=/config \
    OPTIMISARR_SIDECAR_WORK=/work \
    OPTIMISARR_FFMPEG=/usr/lib/jellyfin-ffmpeg/ffmpeg \
    OPTIMISARR_AUDIO_QUALITY=/app/optimisarr-audio-quality \
    OPTIMISARR_IMAGE_QUALITY=/app/optimisarr-image-quality \
    OPTIMISARR_FFMPEG_VMAF=/usr/local/lib/optimisarr/ffmpeg-vmaf \
    PATH=/opt/realcugan:/opt/realesrgan:$PATH \
    PUID=1000 PGID=1000 UMASK=077 \
    OPTIMISARR_WEB_ENABLED=true ASPNETCORE_URLS=http://0.0.0.0:8788
EXPOSE 8788
HEALTHCHECK --interval=30s --timeout=5s --start-period=180s --retries=3 \
    CMD ["dotnet", "/app/Optimisarr.Sidecar.Linux.dll", "--healthcheck"]
STOPSIGNAL SIGTERM
ENTRYPOINT ["/entrypoint.sh"]

# Keep the server as the default target for existing builds.
FROM media-runtime AS runtime
LABEL org.opencontainers.image.title="Optimisarr" \
      org.opencontainers.image.description="Safety-first, self-hosted FFmpeg media library optimiser for video, audio, and photos with VMAF/SSIM verification, GPU transcoding, and quarantine rollback." \
      org.opencontainers.image.url="https://github.com/Jellman86/optimisarr" \
      org.opencontainers.image.source="https://github.com/Jellman86/optimisarr" \
      org.opencontainers.image.documentation="https://github.com/Jellman86/optimisarr/blob/main/docs/index.md" \
      org.opencontainers.image.licenses="GPL-3.0-only"
# Super-resolution runs here and on workers. The engine needs the Vulkan loader and OpenMP; Mesa's
# drivers cover Intel and AMD GPUs. NVIDIA injects its Vulkan ICD (libGLX_nvidia.so.0) through the
# container runtime, which also requires libEGL.so.1 (libegl1) in the container to expose
# vkCreateInstance instead of falling back to CPU llvmpipe.
RUN apt-get -o Acquire::Retries=5 update \
    && apt-get install -y --no-install-recommends libegl1 libvulkan1 libgomp1 mesa-vulkan-drivers \
    && rm -rf /var/lib/apt/lists/*
COPY --from=realcugan-fetch /opt/realcugan/ /opt/realcugan/
COPY --from=realcugan-fetch /licenses/ /app/licenses/realcugan/
COPY docker/licenses/realcugan/ /app/licenses/realcugan/
COPY --from=realesrgan-fetch /opt/realesrgan/ /opt/realesrgan/
COPY docker/licenses/realesrgan/ /app/licenses/realesrgan/
COPY --chmod=0755 docker/entrypoint.sh /entrypoint.sh
COPY --chmod=0755 scripts/nvenc_benchmark.sh /app/scripts/nvenc-benchmark
COPY --from=api-build /app/publish/ /app/

ENV ASPNETCORE_URLS=http://0.0.0.0:8787 \
    OPTIMISARR_CONFIG_DIR=/config \
    OPTIMISARR_FFMPEG=/usr/lib/jellyfin-ffmpeg/ffmpeg \
    OPTIMISARR_FFPROBE=/usr/lib/jellyfin-ffmpeg/ffprobe \
    OPTIMISARR_AUDIO_QUALITY=/app/optimisarr-audio-quality \
    OPTIMISARR_IMAGE_QUALITY=/app/optimisarr-image-quality \
    OPTIMISARR_FFMPEG_VMAF=/usr/local/lib/optimisarr/ffmpeg-vmaf \
    OPTIMISARR_FFPROBE_VMAF=/usr/local/lib/optimisarr/ffprobe-vmaf \
    PATH=/opt/realcugan:/opt/realesrgan:$PATH \
    PUID=1000 \
    PGID=1000 \
    UMASK=002

EXPOSE 8787
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
  CMD curl --fail --silent http://127.0.0.1:8787/api/ready || exit 1
STOPSIGNAL SIGTERM
ENTRYPOINT ["/entrypoint.sh"]
