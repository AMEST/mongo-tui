#!/bin/bash
set -euo pipefail

archive=$2
if [[ "$archive" != /* ]]; then
    archive="$PWD/$archive"
fi

cd "$1"
test -x ./mongo-tui
tar -czf "$archive" ./mongo-tui ./*.dylib ./LICENSE ./THIRD-PARTY-LICENSES.md
