#!/usr/bin/env bash
# Wydanie ksef (Native AOT) dla architektury tej maszyny. Linux: w kontenerze AlmaLinux 9
# (scripts/release.Containerfile), żeby binarka działała też na starszych dystrybucjach; KSEF_LIBC=musl —
# w kontenerze Alpine (scripts/release-musl.Containerfile), binarka dla Alpine. macOS: wprost na
# maszynie (Native AOT nie kompiluje krzyżowo na macOS; kontenerów z macOS nie ma).
# Wynik: dist/release/ksef-<wersja>-<linux|linux-musl|osx>-<x64|arm64>.tar.gz + .sha256.
# Użycie: scripts/release-build.sh [wersja]   (domyślnie git describe)
set -euo pipefail
cd "$(dirname "$0")/.."

# Najwyższa wersja glibc, której binarka może wymagać — glibc AlmaLinux 9.
max_glibc=2.34

version=${1:-$(git describe --tags --always --dirty)}
# Tag v0.1.0 → wersja 0.1.0, tak samo jak w release.yml.
version=${version#v}
case $(uname -m) in
    x86_64) arch=x64 ;;
    aarch64 | arm64) arch=arm64 ;;
    *) echo "release-build: nieobsługiwana architektura $(uname -m) (Native AOT: x64, arm64)" >&2; exit 1 ;;
esac
case ${KSEF_LIBC:-glibc} in
    glibc) os=linux image=ksef-release-alma9 containerfile=scripts/release.Containerfile ;;
    musl) os=linux-musl image=ksef-release-alpine containerfile=scripts/release-musl.Containerfile ;;
    *) echo "release-build: KSEF_LIBC=$KSEF_LIBC — dozwolone glibc albo musl" >&2; exit 1 ;;
esac
out=dist/release
mkdir -p "$out"

if [[ $(uname -s) == Darwin ]]; then
    make aot RID="osx-$arch" KSEF_VERSION="$version"
    # Binarka nie może zależeć od niczego spoza systemu (np. bibliotek z Homebrew).
    foreign=$(otool -L dist/aot/ksef | tail -n +2 | awk '{print $1}' | grep -vE '^(/usr/lib/|/System/Library/)' || true)
    if [[ -n $foreign ]]; then
        echo "release-build: binarka zależy od bibliotek spoza systemu: $foreign" >&2
        exit 1
    fi
    minos=$(otool -l dist/aot/ksef | awk '/LC_BUILD_VERSION/ {found = 1} found && $1 == "minos" {print $2; exit}')
    name=ksef-$version-osx-$arch
    staging=$(mktemp -d)
    mkdir "$staging/$name"
    cp dist/aot/ksef README.md LICENSE THIRD-PARTY-NOTICES.md "$staging/$name/"
    tar -C "$staging" -czf "$out/$name.tar.gz" "$name"
    rm -rf "$staging"
    (cd "$out" && shasum -a 256 "$name.tar.gz" >"$name.tar.gz.sha256")
    echo "SDK $(dotnet --version), macOS >= ${minos:-?}: $out/$name.tar.gz"
    exit 0
fi

engine=${CONTAINER_ENGINE:-$(command -v podman || command -v docker || true)}
if [[ -z $engine ]]; then
    echo "release-build: potrzebny podman albo docker" >&2
    exit 1
fi

# SDK w kontenerze = SDK hosta (w CI: zainstalowane przez setup-dotnet), żeby wydanie budował ten sam
# kompilator AOT co testy; bez dotnet na hoście — DOTNET_SDK_VERSION albo najnowsze 11.0.
sdk=${DOTNET_SDK_VERSION:-$(dotnet --version 2>/dev/null || true)}
if [[ -z $sdk ]]; then
    metadata=$(curl -sSL https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/11.0/releases.json)
    sdk=$(grep -m1 -oE '"latest-sdk": *"[^"]+"' <<<"$metadata" | sed -E 's/.*"([^"]+)"$/\1/')
fi
image=$image:sdk-$sdk
"$engine" build -q -t "$image" --build-arg DOTNET_SDK_VERSION="$sdk" -f "$containerfile" scripts >/dev/null

# Podman bez roota mapuje root z kontenera na użytkownika hosta, więc pliki wynikowe zostają przy UID 0.
owner=$(id -u):$(id -g)
if [[ ${engine##*/} == podman && $(id -u) != 0 ]]; then
    owner=0:0
fi

# Źródła tylko do odczytu, budowanie na kopii w kontenerze: obj/ i bin/ z builda na hoście się nie mieszają.
# Pakiety NuGet w nazwanym wolumenie — kolejne wydania nie pobierają ich od nowa.
"$engine" run --rm \
    -v "$PWD":/src:ro \
    -v "$PWD/$out":/out \
    -v ksef-release-nuget:/root/.nuget/packages \
    -e KSEF_VERSION="$version" -e OS="$os" -e ARCH="$arch" -e MAX_GLIBC="$max_glibc" -e OWNER="$owner" \
    "$image" bash -euo pipefail -c '
        rsync -a --exclude=bin/ --exclude=obj/ --exclude=dist/ --exclude=.git/ /src/ /work/
        cd /work
        make aot RID=$OS-$ARCH KSEF_VERSION="$KSEF_VERSION"
        if [[ $OS == linux-musl ]]; then
            if readelf -d dist/aot/ksef | grep NEEDED | grep -v "libc.musl-"; then
                echo "release-build: binarka zależy od bibliotek spoza musl (wyżej)" >&2
                exit 1
            fi
            libc="musl (Alpine)"
        else
            needed=$(objdump -T dist/aot/ksef | grep -oE "GLIBC_[0-9.]+" | sed "s/GLIBC_//" | sort -V | tail -1)
            if [[ $(printf "%s\n%s\n" "$needed" "$MAX_GLIBC" | sort -V | tail -1) != "$MAX_GLIBC" ]]; then
                echo "release-build: binarka wymaga glibc $needed > $MAX_GLIBC" >&2
                exit 1
            fi
            libc="glibc >= $needed"
        fi
        name=ksef-$KSEF_VERSION-$OS-$ARCH
        mkdir -p /tmp/$name
        cp dist/aot/ksef README.md LICENSE THIRD-PARTY-NOTICES.md /tmp/$name/
        tar -C /tmp -czf /out/$name.tar.gz $name
        (cd /out && sha256sum $name.tar.gz > $name.tar.gz.sha256)
        chown "$OWNER" /out/$name.tar.gz /out/$name.tar.gz.sha256
        echo "SDK $(dotnet --version), $libc: /out/$name.tar.gz"
    '
