# Środowisko budowania wydań dla Alpine (musl): binarka z najstarszej wspieranej wersji działa też na nowszych.
FROM docker.io/library/alpine:3.22
RUN apk add --no-cache bash clang build-base zlib-dev binutils rsync curl icu-libs icu-data-full libssl3 libstdc++ libxslt ca-certificates
# Oficjalne SDK w wersji podanej przez release-build.sh (ta sama co na hoście / w CI), nie paczka dystrybucji.
ARG DOTNET_SDK_VERSION
RUN curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --version "$DOTNET_SDK_VERSION" --install-dir /usr/share/dotnet \
    && ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
