# syntax=docker/dockerfile:1
# The apdlc image (ADR 0008, 0011): the .NET 11 SDK builds apdlc native AOT, a minimal
# runtime-dependencies image runs it as a non-root user. Images for linux/amd64 and linux/arm64.
# Base images are pinned by the digest of their multi-platform index; Dependabot keeps the digests
# current (.github/dependabot.yml).
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
# Native AOT on Linux needs a C toolchain and zlib.
RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.rsp ./
COPY src/ src/
# The build stage runs on the target platform (emulated for arm64), so it builds for itself.
ARG TARGETARCH
RUN case "${TARGETARCH:-amd64}" in \
        amd64) rid=linux-x64 ;; \
        arm64) rid=linux-arm64 ;; \
        *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && dotnet publish src/Apdlc.Cli -c Release -r "$rid" -o /out --disable-build-servers

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0@sha256:e774335391e7f308817411c09dc2066faf8de8250b1a2ee9cd6611024e366e71
COPY --from=build /out/apdlc /usr/local/bin/apdlc
ENV APDLC_LISTEN=http://0.0.0.0:27613 \
    APDLC_DATA=/data
USER app
EXPOSE 27613
HEALTHCHECK --interval=30s --timeout=5s --start-period=5s --retries=3 CMD ["apdlc", "health"]
ENTRYPOINT ["apdlc"]
CMD ["serve"]
