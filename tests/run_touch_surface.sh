#!/bin/bash
# Run only on an explicitly selected, booted test simulator. No game data needed.
set -eu
if [[ $# -ne 4 || ! "$4" =~ ^[0-9a-fA-F-]{36}$ ]]; then
    echo "Usage: bash tests/run_touch_surface.sh UI_ROOT NATIVE_SIMULATOR_DIR NEW_OUTPUT_DIR SIMULATOR_UDID" >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/.." && pwd)
ui=$1
native=$2
mkdir "$3"
out=$(cd "$3" && pwd)
device=$4
app="$out/Controls.app"
bundle=local.starduo.tests.touchsurface
mkdir "$app"
python3 - "$app/Info.plist" "$bundle" <<'PY'
from pathlib import Path
import plistlib
import sys

Path(sys.argv[1]).write_bytes(plistlib.dumps(dict(
    CFBundleVersion="1", CFBundleShortVersionString="1.0", CFBundleIdentifier=sys.argv[2],
    CFBundleName="Controls", CFBundleExecutable="Controls", CFBundlePackageType="APPL",
    CFBundleSupportedPlatforms=["iPhoneSimulator"], UIDeviceFamily=[1, 2],
    MinimumOSVersion="18.0", UILaunchScreen={},
    UIApplicationSceneManifest={"UIApplicationSupportsMultipleScenes": False,
        "UISceneConfigurations": {"UIWindowSceneSessionRoleApplication": [
            {"UISceneConfigurationName": "Checks", "UISceneDelegateClassName": "SurfaceScene"}
        ]}}
)))
PY
xcrun --sdk iphonesimulator clang -fobjc-arc -target "$(uname -m)-apple-ios18.0-simulator" \
    -isysroot "$(xcrun --sdk iphonesimulator --show-sdk-path)" -I"$ui/dm/host" -I"$ui/dm/ios/Sources" \
    -I"$root/NativeUI" -I"$native/include" -framework UIKit -framework CoreGraphics -framework GameController \
    -framework QuartzCore -framework CoreMotion -framework CoreText -framework Foundation \
    "$root/tests/TouchSurfaceChecks.m" "$native/DmGamepad.o" -o "$app/Controls"
codesign -s - --timestamp=none "$app"
xcrun simctl install "$device" "$app"
xcrun simctl launch --stderr="$out/results.log" "$device" "$bundle"
trap 'xcrun simctl terminate "$device" "$bundle" >/dev/null 2>&1 || true' EXIT
for ((i=0;i<90;i++)); do
    if grep -qs '^RESULT ' "$out/results.log"; then break; fi
    sleep 1
done
cat "$out/results.log"
grep -Eq '^RESULT [1-9][0-9]* checks, 0 errors$' "$out/results.log"
