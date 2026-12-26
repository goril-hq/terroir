# syntax=docker/dockerfile:1
# The terroir image (ADR 0008, 0011): the .NET 11 SDK builds terroir native AOT, a minimal
# runtime-dependencies image runs it as a non-root user. Images for linux/amd64 and linux/arm64.
# Base images are pinned by the digest of their multi-platform index; Dependabot keeps the digests
# current (.github/dependabot.yml).
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build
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
    && dotnet publish src/Terroir.Cli -c Release -r "$rid" -o /out --disable-build-servers

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0@sha256:68290ec568683f4ad342146591b11bf24204367e47b06cd3dfc5b0f046323613
COPY --from=build /out/terroir /usr/local/bin/terroir
ENV TERROIR_LISTEN=http://0.0.0.0:27613 \
    TERROIR_DATA=/data
USER app
EXPOSE 27613
HEALTHCHECK --interval=30s --timeout=5s --start-period=5s --retries=3 CMD ["terroir", "health"]
ENTRYPOINT ["terroir"]
CMD ["serve"]
