#!/bin/bash
set -euo pipefail

source_dir=$1
archive=$2
version=${3%%-*}
packaging_dir=$(cd "$(dirname "$0")" && pwd)
staging=$(mktemp -d)
trap 'rm -rf -- "$staging"' EXIT
contents=$staging/MangoTui.app/Contents
test -x "$source_dir/mongo-tui"
test -x "$source_dir/mongo-tui-desktop"

mkdir -p "$contents/MacOS" "$contents/Resources"
ditto "$source_dir" "$contents/MacOS"
mv "$contents/MacOS/"{LICENSE,THIRD-PARTY-LICENSES.md,mango-tui.ico,mango-tui-256.png} "$contents/Resources/"
cp "$packaging_dir/Info.plist" "$contents/Info.plist"
cp "$packaging_dir/../../assets/icons/mango-tui.icns" "$contents/Resources/"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $version" "$contents/Info.plist"
ditto -c -k --keepParent "$staging/MangoTui.app" "$archive"
