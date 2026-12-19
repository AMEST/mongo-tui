#!/usr/bin/env bash
set -euo pipefail

usage() {
    printf 'Usage: %s [osx-arm64|osx-x64] [version]\n' "${0##*/}"
}

if [[ ${1:-} == --help || ${1:-} == -h ]]; then
    usage
    exit 0
fi
if (( $# > 2 )); then
    usage >&2
    exit 2
fi
if [[ $(uname -s) != Darwin ]]; then
    printf 'Packaging the macOS app requires macOS.\n' >&2
    exit 2
fi

rid=${1:-osx-$(uname -m)}
if [[ $rid == osx-x86_64 ]]; then
    rid=osx-x64
fi
case "$rid" in
    osx-arm64|osx-x64) ;;
    *) printf 'Unsupported macOS runtime identifier: %s\n' "$rid" >&2; exit 2 ;;
esac

root=$(cd "$(dirname "$0")/.." && pwd -P)
cd "$root"
version=${2:-$(dotnet msbuild src/MongoTui.TUI/MongoTui.TUI.csproj -getProperty:Version -nologo)}
version=${version#v}
"$root/scripts/build-desktop.sh" "$rid" "$version"

output="$root/artifacts/macos/$rid"
mkdir -p "$(dirname "$output")"
staging=$(mktemp -d "$(dirname "$output")/.package.XXXXXX")
trap 'rm -rf -- "$staging"' EXIT
archive="mango-tui-app-$rid.zip"
"$root/packaging/macos/package-app.sh" "$root/artifacts/desktop/$rid" "$staging/$archive" "$version"
ditto -x -k "$staging/$archive" "$staging"

rm -rf -- "$output"
mv "$staging" "$output"
printf '\nApp bundle: %s\nZIP archive: %s\n' "$output/MangoTui.app" "$output/$archive"
