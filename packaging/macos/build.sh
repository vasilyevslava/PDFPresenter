#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
output="$root/artifacts/macos"
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
app="$staging/PDFPresenter.app"
iconset="$staging/PDFPresenter.iconset"
icon_source="$root/design/pdfpresenter-icon.png"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$iconset" "$output"
for size in 16 32 128 256 512; do
    retina=$((size * 2))
    sips -z "$size" "$size" "$icon_source" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    sips -z "$retina" "$retina" "$icon_source" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/PDFPresenter.icns"
"${DOTNET:-dotnet}" publish "$root/PdfPresenter/PdfPresenter.csproj" -c Release -r osx-arm64 --self-contained \
    -o "$app/Contents/MacOS"
cp "$here/Info.plist" "$app/Contents/Info.plist"
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

rm -rf "$output/PDFPresenter.app"
ditto "$app" "$output/PDFPresenter.app"
ditto -c -k --keepParent "$app" "$output/PDFPresenter-macos-arm64.zip"
