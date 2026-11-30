#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
output="$root/artifacts/macos"
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
app="$staging/PDFPresenter.app"

mkdir -p "$app/Contents/MacOS" "$output"
"${DOTNET:-dotnet}" publish "$root/PdfPresenter/PdfPresenter.csproj" -c Release -r osx-arm64 --self-contained \
    -o "$app/Contents/MacOS"
cp "$here/Info.plist" "$app/Contents/Info.plist"
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

rm -rf "$output/PDFPresenter.app"
ditto "$app" "$output/PDFPresenter.app"
ditto -c -k --keepParent "$app" "$output/PDFPresenter-macos-arm64.zip"
