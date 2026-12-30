#!/bin/bash
# Use only local fixtures and pinned SwiftSteam error declarations.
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
    for file in Core/SteamError.swift Proto/SteamProtoMessages.swift; do
        git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/SwiftSteam/$file" > "$out/${file##*/}"
    done
    check DirectoryChecks Mobile/Steam/{Directory,PublicDirectory}.swift "$out/SteamError.swift"
    common=(Mobile/Steam/{Routes,Mainland,Directory,PublicDirectory}.swift "$out"/{SteamProtoMessages,SteamError}.swift)
    check RouteCases "${common[@]}"
    check TransferCases Mobile/Steam/{Transfer,Gate}.swift "${common[@]}"
    for file in SteamCloud.swift SteamKeyValues.swift; do
        git -C "$STARDUO_MADEIRA_SOURCE" show "$rev:app/Madeira/$file" > "$out/$file"
    done
    python3 -B Mobile/adapt-steam.py "$out/SteamCloud.swift" "$out/CloudMessages.swift"
    check CloudCases Mobile/Steam/Cloud{Catalog,Farm,HTTP,Store,Sync}.swift \
        "$out"/{CloudMessages,SteamProtoMessages,SteamError,SteamKeyValues}.swift
else
    echo "SKIP directory, routing, transfer and cloud tests (set STARDUO_MADEIRA_SOURCE)"
fi
