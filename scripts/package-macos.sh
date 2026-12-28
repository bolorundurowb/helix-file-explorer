#!/usr/bin/env bash
set -euo pipefail

version=${1:?Expected product version}
publish_dir=${2:?Expected publish directory}
dist_dir=${3:?Expected distribution directory}
root=$(cd "$(dirname "$0")/.." && pwd)
mkdir -p "$dist_dir"
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
app="$work_dir/Helix Explorer.app"
contents="$app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources"
# Keep the native executable and native libraries in MacOS; the managed assemblies and
# configuration are resources. Relative links preserve .NET's application-base resolution.
mkdir -p "$contents/Resources/runtime"
ditto "$publish_dir" "$contents/Resources/runtime"
printf "portable\n" > "$contents/Resources/runtime/helix-distribution.txt"
for entry in "$contents/Resources/runtime"/*; do
    name=$(basename "$entry")
    if [[ -f "$entry" ]] && file -b "$entry" | grep -q 'Mach-O'; then
        mv "$entry" "$contents/MacOS/$name"
        ln -s "../../MacOS/$name" "$entry"
    else
        ln -s "../Resources/runtime/$name" "$contents/MacOS/$name"
    fi
done
chmod +x "$contents/MacOS/HelixExplorer"

icon="$root/assets/helix-explorer-icon.png"
if [[ "$version" == *-preview.* ]]; then
    icon="$root/assets/helix-explorer-icon-dev.png"
fi
sips -s format icns "$icon" --out "$contents/Resources/Helix.icns" >/dev/null
cp "$root/LICENSE" "$contents/Resources/LICENSE"

numeric_version=${version%%-*}
/usr/libexec/PlistBuddy -c 'Clear dict' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundleIdentifier string dev.bolorundurowb.helix-explorer' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundleName string Helix Explorer' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundleDisplayName string Helix Explorer' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundleExecutable string HelixExplorer' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundlePackageType string APPL' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :CFBundleIconFile string Helix.icns' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :CFBundleShortVersionString string $numeric_version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :CFBundleVersion string $numeric_version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :HelixProductVersion string $version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :NSLocalNetworkUsageDescription string Find nearby SMB file servers and connect to network shares.' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :NSBonjourServices array' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :NSBonjourServices:0 string _smb._tcp' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :NSAppleEventsUsageDescription string Show Get Info and Open With actions using Finder.' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :LSMinimumSystemVersion string 15.0' "$contents/Info.plist"
/usr/libexec/PlistBuddy -c 'Add :NSHighResolutionCapable bool true' "$contents/Info.plist"
plutil -lint "$contents/Info.plist"

# Sign each native binary before the enclosing bundle so the final seal covers its contents.
while IFS= read -r -d '' binary; do
    if file -b "$binary" | grep -q 'Mach-O'; then
        codesign --force --sign - "$binary"
    fi
done < <(find "$contents" -type f -print0)
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
file "$contents/MacOS/HelixExplorer" | grep -q arm64
zip_path="$dist_dir/Helix-Explorer-${version}-osx-arm64-portable.zip"
ditto -c -k --sequesterRsrc --keepParent "$app" "$zip_path"
unzip -tq "$zip_path"

# The disk image carries its own distribution marker, covered by the bundle signature.
printf "installed\n" > "$contents/Resources/runtime/helix-distribution.txt"
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
ln -s /Applications "$work_dir/Applications"
dmg_path="$dist_dir/Helix-Explorer-${version}-osx-arm64.dmg"
hdiutil create -ov -volname "Helix Explorer" -srcfolder "$work_dir" -format UDZO -fs HFS+ "$dmg_path"
hdiutil verify "$dmg_path"
