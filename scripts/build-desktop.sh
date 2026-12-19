#!/usr/bin/env bash
set -euo pipefail

usage() {
    printf 'Usage: %s [runtime-identifier] [version]\n' "${0##*/}"
    printf 'Defaults to the current platform and the project version.\n'
}

host_rid() {
    local platform architecture
    case "$(uname -s)" in
        Darwin) platform=osx ;;
        Linux) platform=linux ;;
        MINGW*|MSYS*|CYGWIN*) platform=win ;;
        *) return 1 ;;
    esac
    case "$(uname -m)" in
        x86_64|amd64) architecture=x64 ;;
        arm64|aarch64) architecture=arm64 ;;
        *) return 1 ;;
    esac
    printf '%s-%s\n' "$platform" "$architecture"
}

if [[ ${1:-} == --help || ${1:-} == -h ]]; then
    usage
    exit 0
fi
if (( $# > 2 )); then
    usage >&2
    exit 2
fi

if ! rid=${1:-$(host_rid)}; then
    printf 'Unable to detect a supported runtime identifier. Pass one explicitly.\n' >&2
    exit 2
fi
case "$rid" in
    osx-x64|osx-arm64|linux-x64|linux-arm64) extension= ;;
    win-x64|win-arm64) extension=.exe ;;
    *) printf 'Unsupported runtime identifier: %s\n' "$rid" >&2; exit 2 ;;
esac

root=$(cd "$(dirname "$0")/.." && pwd -P)
cd "$root"
output="$root/artifacts/desktop/$rid"
mkdir -p "$(dirname "$output")"
staging=$(mktemp -d "$(dirname "$output")/.publish.XXXXXX")
trap 'rm -rf -- "$staging"' EXIT

publish_options=(-c Release -r "$rid" --self-contained true -p:PublishSingleFile=true
    -p:DebugType=none -p:DebugSymbols=false --artifacts-path "$staging/build")
if [[ -n ${2:-} ]]; then
    publish_options+=("-p:Version=${2#v}")
fi
dotnet publish src/MongoTui.TUI "${publish_options[@]}" -o "$staging/app"
dotnet publish src/MongoTui.Desktop "${publish_options[@]}" \
    -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$staging/launcher"
cp "$staging/launcher/mongo-tui-desktop$extension" "$staging/app/"

case "$rid" in
    win-*) cp packaging/windows/install-desktop.bat "$staging/app/" ;;
    linux-*) install -m 755 packaging/linux/install-desktop.sh "$staging/app/" ;;
esac

rm -rf -- "$output"
mv "$staging/app" "$output"
printf '\nDesktop build: %s\n' "$output"
