#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
output="$root/Релизы"
app_output="$root/artifacts/macos"
rid=osx-arm64
dmg_name=PDFPresenter-macOS-14plus-AppleSilicon.dmg
publish_options=(-p:MontereyBuild=false)
corporate=false
signed_dmg=false
case "${1:-}" in
    "") ;;
    --corporate) corporate=true; output="$output/ПСИ-0.1.5" ;;
    --signed-dmg) signed_dmg=true ;;
    --monterey-arm64) dmg_name=PDFPresenter-macOS-12-Monterey-AppleSilicon.dmg ;;
    --monterey-x64) dmg_name=PDFPresenter-macOS-12-Monterey-Intel.dmg ;;
    *) echo "Usage: $0 [--corporate|--signed-dmg|--monterey-arm64|--monterey-x64]" >&2; exit 2 ;;
esac
application_id=${PDFPRESENTER_MAC_APPLICATION_IDENTITY:-}
installer_id=${PDFPRESENTER_MAC_INSTALLER_IDENTITY:-}
notary_profile=${PDFPRESENTER_MAC_NOTARY_PROFILE:-}
sign_distribution=false
if "$signed_dmg" || { "$corporate" && [[ -n "$application_id$installer_id$notary_profile" ]]; }; then
    : "${application_id:?Developer ID Application identity is required}"
    : "${notary_profile:?notarytool keychain profile is required}"
    if "$corporate"; then
        : "${installer_id:?Developer ID Installer identity is required}"
    fi
    sign_distribution=true
fi
if [[ "${1:-}" == --monterey-* ]]; then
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
if [[ "${1:-}" == --monterey-* ]]; then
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

if "$corporate"; then
    "${PSI_PYTHON:-python3}" "$here/../psi/inventory.py" "$app/Contents/MacOS" \
        "${NUGET_PACKAGES:-$HOME/.nuget/packages}" "$output"
fi
if "$sign_distribution"; then
    for binary in "$app/Contents/MacOS/"*; do
        if [[ "$binary" != "$app/Contents/MacOS/PdfPresenter" ]] && file -b "$binary" | grep -q '^Mach-O'; then
            codesign --force --options runtime --timestamp --sign "$application_id" "$binary"
        fi
    done
    codesign --force --options runtime --timestamp --entitlements "$here/entitlements.plist" \
        --sign "$application_id" "$app"
    codesign --verify --deep --strict "$app"
    ditto -c -k --keepParent "$app" "$staging/notarize.zip"
    xcrun notarytool submit "$staging/notarize.zip" --wait --keychain-profile "$notary_profile"
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"
    spctl --assess --type execute "$app"
else
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
fi

if "$corporate"; then
    mkdir "$staging/payload"
    mv "$app" "$staging/payload/"
    pkgbuild --analyze --root "$staging/payload" "$staging/components.plist"
    plutil -replace 0.BundleIsRelocatable -bool NO "$staging/components.plist"
    plutil -replace 0.BundleOverwriteAction -string upgrade "$staging/components.plist"
    version=$(plutil -extract CFBundleShortVersionString raw "$staging/payload/PDFPresenter.app/Contents/Info.plist")
    pkgbuild --root "$staging/payload" --component-plist "$staging/components.plist" \
        --install-location /Applications --ownership recommended --identifier app.pdfpresenter.desktop.installer \
        --version "$version" "$staging/component.pkg"
    productbuild --synthesize --product "$here/product-requirements.plist" \
        --package "$staging/component.pkg" "$staging/Distribution"

    result="$staging/PDFPresenter-Corporate-macOS-arm64.pkg"
    product_options=(--distribution "$staging/Distribution" --package-path "$staging")
    if "$sign_distribution"; then
        productbuild "${product_options[@]}" --sign "$installer_id" "$result"
        xcrun notarytool submit "$result" --wait --keychain-profile "$notary_profile"
        xcrun stapler staple "$result"
        xcrun stapler validate "$result"
        pkgutil --check-signature "$result"
        spctl --assess --type install "$result"
    else
        productbuild "${product_options[@]}" "$result"
    fi
    mv "$result" "$output/"
    exit
fi

mkdir "$staging/dmg"
ditto "$app" "$staging/dmg/PDFPresenter.app"
ln -s /Applications "$staging/dmg/Applications"
dmg="$staging/$dmg_name"
hdiutil create -fs HFS+ -format UDZO -volname "PDFPresenter" -srcfolder "$staging/dmg" "$dmg"
if "$signed_dmg"; then
    codesign --force --timestamp --sign "$application_id" "$dmg"
    xcrun notarytool submit "$dmg" --wait --keychain-profile "$notary_profile"
    xcrun stapler staple "$dmg"
    xcrun stapler validate "$dmg"
    spctl --assess --type open --context context:primary-signature "$dmg"
fi
hdiutil verify "$dmg"
mv "$dmg" "$output/"

if [[ "${1:-}" == --monterey-* ]]; then
    exit
fi

mkdir -p "$app_output"
rm -rf "$app_output/PDFPresenter.app"
ditto "$app" "$app_output/PDFPresenter.app"
ditto -c -k --keepParent "$app" "$output/PDFPresenter-macos-arm64.zip"
