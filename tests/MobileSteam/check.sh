#!/bin/bash
# Local fixtures and pinned Steam wire types only. No real login or server.
set -euo pipefail
cd "$(dirname "$0")/../.."
out=$(mktemp -d "${TMPDIR:-/tmp}/starduo-steam.XXXXXXXX")
trap 'rm -rf "$out"' EXIT
check(){
    local test="$1"
    shift
    xcrun swiftc -D LAB_ROUTE_TEST -module-cache-path "$out/modules" -swift-version 5 \
        "tests/MobileSteam/$test.swift" "$@" -o "$out/$test"
    "$out/$test"
}
check GateCases Mobile/Steam/Gate.swift
check PublicListCases Mobile/Steam/PublicDirectory.swift
if [ -n "${STARDUO_MADEIRA_SOURCE:-}" ]; then
    rev=$(python3 -B -c 'from Mobile.build import MADEIRA; print(MADEIRA)')
    for file in Core/SteamError.swift Core/SteamProtocol.swift Proto/SteamProtoMessages.swift; do
        git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/SwiftSteam/$file" > "$out/${file##*/}"
    done
    for file in Core/SteamMessageCodec.swift Core/SteamSession.swift Auth/SteamAuthAPI.swift Auth/SteamQRAuth.swift Helpers/SteamDevice.swift; do
        git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/SwiftSteam/$file" > "$out/${file##*/}"
    done
    mkdir "$out/qr"
    for file in SteamMessageCodec.swift SteamProtocol.swift SteamAuthAPI.swift; do
        python3 -B Mobile/adapt-steam.py "$out/$file" "$out/qr/$file"
    done
    sed -n '1,10p;/^import Compression$/,$p' "$out/SteamSession.swift" > "$out/Inflate.swift"
    sed '/^import UIKit/d;/^typealias LabAuth/,$d' Mobile/Steam/Account.swift > "$out/HTTP.swift"
    check ClientQRCases Mobile/Steam/{ClientQR,Gate,Module,CloudRetry,Directory,PublicDirectory}.swift \
        "$out"/qr/*.swift "$out"/{Inflate,HTTP,SteamQRAuth,SteamDevice,SteamProtoMessages,SteamError}.swift
    check DirectoryChecks Mobile/Steam/{Directory,PublicDirectory}.swift "$out/SteamError.swift"
    git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/SwiftSteam/Core/CMServerList.swift" > "$out/CMSource.swift"
    test "$(grep -cF 'URLSession.shared.data(for: request)' "$out/CMSource.swift")" = 1
    sed 's/URLSession.shared.data(for: request)/Fixture.directory(request)/' "$out/CMSource.swift" > "$out/CMServerList.swift"
    check CloudServerCases Mobile/Steam/{Module,CloudRetry,Directory,PublicDirectory}.swift "$out"/{CMServerList,SteamError}.swift
    common=(Mobile/Steam/{Routes,Mainland,Directory,PublicDirectory}.swift "$out"/{SteamProtoMessages,SteamError}.swift)
    check RouteCases "${common[@]}"
    check FallbackCases "${common[@]}"
    check NodeCheckCases Mobile/Steam/NodeCheck.swift "${common[@]}"
    # Match the device build. Task-group results differed under Swift optimization.
    check NodeCheckCases -O -whole-module-optimization Mobile/Steam/NodeCheck.swift "${common[@]}"
    check TransferCases Mobile/Steam/{Transfer,Gate}.swift "${common[@]}"
    for file in SteamCloud.swift SteamKeyValues.swift; do
        git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/$file" > "$out/$file"
    done
    python3 -B Mobile/adapt-steam.py "$out/SteamCloud.swift" "$out/CloudMessages.swift"
    cloud=(Mobile/Steam/Cloud{Catalog,Farm,Store,Sync}.swift Mobile/Steam/RebuildInfo.swift "$out"/{CloudMessages,SteamProtoMessages,SteamError,SteamKeyValues}.swift)
    check CloudCases Mobile/Steam/CloudHTTP.swift "${cloud[@]}"
    check CloudServiceCases Mobile/Steam/{Gate,CloudService,CloudRetry,Directory,PublicDirectory}.swift "$out/SteamProtocol.swift" "${cloud[@]}"
else
    echo "SKIP directory, routing, transfer and cloud tests (set STARDUO_MADEIRA_SOURCE)"
fi
