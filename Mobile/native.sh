#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
base=$PWD
m=$2/app/Madeira/SwiftSteam
sdk=${1:-iphonesimulator}
target=arm64-apple-ios18.0
case "$sdk" in iphoneos) ;; iphonesimulator) target="$(uname -m)-apple-ios18.0-simulator";; *) exit 2;; esac
dest="$3/$sdk"
mkdir -p "$dest"
sdkr=$(xcrun --sdk "$sdk" --show-sdk-path)
files=("$base"/Steam/*.swift "$m"/{Core,Content,Library,Install,Proto}/*.swift "$m"/Auth/{SteamQRAuth,SteamAuthAPI,SteamCredentialAuth}.swift "$m"/Helpers/SteamDevice.swift "$m"/../{SteamInstall,SteamKeyValues}.swift)
# Compile adapted sources in the private build tree. Leave the pinned snapshot unmodified.
for i in "${!files[@]}"; do
    if [[ "${files[$i]}" = "$m/Core/CMServerList.swift" ]]; then
        test "$(grep -cF 'URLSession.shared.data(for: request)' "${files[$i]}")" = 1
        sed 's/URLSession.shared.data(for: request)/LabNetwork.directory(request)/' "${files[$i]}" >"$dest/CMServerList.swift"
        files[$i]="$dest/CMServerList.swift"
    elif [[ "${files[$i]}" = "$m/Core/SteamProtocol.swift" ]]; then
        python3 -B adapt-steam.py "${files[$i]}" "$dest/SteamProtocol.swift"
        files[$i]="$dest/SteamProtocol.swift"
    elif [[ "${files[$i]}" = "$m/Content/DepotDownloader.swift" || "${files[$i]}" = "$m/Auth/SteamAuthAPI.swift" || "${files[$i]}" = "$m/Core/SteamMessageCodec.swift" || "${files[$i]}" = "$m/Core/SteamConnection.swift" ]]; then
        src="${files[$i]}"
        files[$i]="$dest/${src##*/}"
        python3 -B adapt-steam.py "$src" "${files[$i]}"
    fi
done
python3 -B adapt-steam.py "$m/../SteamCloud.swift" "$dest/CloudMessages.swift"
files+=("$dest/CloudMessages.swift")
opts=(-target "$target" -sdk "$sdkr" -module-name NativeSteam -swift-version 5 -import-objc-header "$m/lzma_shim.h" -module-cache-path "$3/SwiftCache")
if [[ ${4:-} = cloud* ]]; then opts+=(-D STARDUO_CLOUD_ONLY); fi
if [[ ${4:-} = *check ]]; then
   exec xcrun --sdk "$sdk" swiftc "${opts[@]}" -typecheck "${files[@]}"
fi
cd "$dest"
for part in chunk_zip lzma_shim zstddeclib zstd_edu zstd_shim; do
    xcrun --sdk "$sdk" clang -target "$target" -isysroot "$sdkr" -O2 -c "$m/$part.c" -o "$part.o"
done
xcrun --sdk "$sdk" swiftc "${opts[@]}" -O -whole-module-optimization -emit-object "${files[@]}" -o host.o
xcrun libtool -static -o libNativeSteam.a host.o chunk_zip.o lzma_shim.o zstddeclib.o zstd_edu.o zstd_shim.o
