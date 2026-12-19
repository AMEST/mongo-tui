#!/bin/bash
set -euo pipefail

source_dir=$1
archive=$2
version=${3%%-*}
intel_dir=${4:-}
packaging_dir=$(cd "$(dirname "$0")" && pwd)
staging=$(mktemp -d)
trap 'rm -rf -- "$staging"' EXIT
contents=$staging/MangoTui.app/Contents
test -x "$source_dir/mongo-tui"

copy_slice() {
    local library=$1 architecture=$2 destination=$3
    if [[ $(xcrun lipo "$library" -archs) == "$architecture" ]]; then
        cp "$library" "$destination"
    else
        xcrun lipo "$library" -thin "$architecture" -output "$destination"
    fi
}

package_universal_payload() {
    local library name
    test -x "$intel_dir/mongo-tui"
    xcrun lipo "$source_dir/mongo-tui" -verify_arch arm64
    xcrun lipo "$intel_dir/mongo-tui" -verify_arch x86_64
    # Keep each single-file .NET payload intact so its bundle offsets stay valid.
    cp "$source_dir/mongo-tui" "$contents/MacOS/mongo-tui-arm64"
    cp "$intel_dir/mongo-tui" "$contents/MacOS/mongo-tui-x86_64"
    xcrun clang -Os -Wall -Wextra -Werror -arch arm64 -arch x86_64 -mmacosx-version-min=11.0 \
        "$packaging_dir/desktop-launcher.c" -o "$contents/MacOS/mongo-tui-desktop"

    for library in "$intel_dir"/*.dylib; do
        test -f "$source_dir/${library##*/}"
    done
    for library in "$source_dir"/*.dylib; do
        name=${library##*/}
        copy_slice "$library" arm64 "$staging/arm64.dylib"
        copy_slice "$intel_dir/$name" x86_64 "$staging/x86_64.dylib"
        xcrun lipo -create "$staging/arm64.dylib" "$staging/x86_64.dylib" -output "$contents/MacOS/$name"
    done
}

mkdir -p "$contents/MacOS" "$contents/Resources"
if [[ -n "$intel_dir" ]]; then
    package_universal_payload
else
    test -x "$source_dir/mongo-tui-desktop"
    cp "$source_dir/"{mongo-tui,mongo-tui-desktop,*.dylib} "$contents/MacOS/"
fi
cp "$source_dir/"{LICENSE,THIRD-PARTY-LICENSES.md} "$contents/Resources/"
cp "$packaging_dir/Info.plist" "$contents/Info.plist"
cp "$packaging_dir/../../assets/icons/mango-tui.icns" "$contents/Resources/"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $version" "$contents/Info.plist"
ditto -c -k --norsrc --keepParent "$staging/MangoTui.app" "$archive"
