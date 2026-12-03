#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
output="$root/Релизы"
app_output="$root/artifacts/macos"
rid=osx-arm64
dmg_name=PDFPresenter-macOS-14plus-AppleSilicon.dmg
publish_options=(-p:MontereyBuild=false)
case "${1:-}" in
    "") ;;
    --monterey-arm64) dmg_name=PDFPresenter-macOS-12-Monterey-AppleSilicon.dmg ;;
    --monterey-x64) dmg_name=PDFPresenter-macOS-12-Monterey-Intel.dmg ;;
    *) echo "Usage: $0 [--monterey-arm64|--monterey-x64]" >&2; exit 2 ;;
esac
if [[ -n "${1:-}" ]]; then
    rid="osx-${1##*-}"
    publish_options=(-p:MontereyBuild=true)
fi
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
app="$staging/PDFPresenter.app"
iconset="$staging/PDFPresenter.iconset"
icon_source="$root/design/pdfpresenter-icon.png"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$iconset" "$output"
# macOS expects the visible artwork on an 824 px tile inside a 1024 px canvas.
sips -z 824 824 "$icon_source" --out "$staging/icon-tile.png" >/dev/null
sips -p 1024 1024 "$staging/icon-tile.png" --out "$staging/icon-canvas.png" >/dev/null
for size in 16 32 128 256 512; do
    retina=$((size * 2))
    sips -z "$size" "$size" "$staging/icon-canvas.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    sips -z "$retina" "$retina" "$staging/icon-canvas.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/PDFPresenter.icns"
"${DOTNET:-dotnet}" publish "$root/PdfPresenter/PdfPresenter.csproj" -c Release -r "$rid" --self-contained \
    "${publish_options[@]}" -o "$app/Contents/MacOS"
cp "$here/Info.plist" "$app/Contents/Info.plist"
if [[ -n "${1:-}" ]]; then
    plutil -replace LSMinimumSystemVersion -string 12.0 "$app/Contents/Info.plist"
    arch=${rid#osx-}
    [[ "$arch" != x64 ]] || arch=x86_64
    for binary in "$app/Contents/MacOS/PdfPresenter" "$app/Contents/MacOS/"*.dylib; do
        xcrun vtool -arch "$arch" -show-build "$binary" |
            awk -v binary="$binary" '
                $1 == "cmd" { legacy = ($2 == "LC_VERSION_MIN_MACOSX") }
                $1 == "minos" || ($1 == "version" && legacy) {
                    if ($2 + 0 > 12) { print binary ": requires macOS " $2 > "/dev/stderr"; exit 1 }
                    found = 1
                }
                END { if (!found) exit 1 }
            '
    done
fi
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

mkdir "$staging/dmg"
ditto "$app" "$staging/dmg/PDFPresenter.app"
ln -s /Applications "$staging/dmg/Applications"
hdiutil create -ov -fs HFS+ -format UDZO -volname "PDFPresenter" \
    -srcfolder "$staging/dmg" "$output/$dmg_name"

if [[ -n "${1:-}" ]]; then
    exit
fi

mkdir -p "$app_output"
rm -rf "$app_output/PDFPresenter.app"
ditto "$app" "$app_output/PDFPresenter.app"
ditto -c -k --keepParent "$app" "$output/PDFPresenter-macos-arm64.zip"
