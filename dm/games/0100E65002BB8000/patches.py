"""Scope native tooltips and the toolbar; keep the world visible behind GameMenu."""

import struct

from nso_asm import ADDI, ADRP, B, BEQ, CMPR, LDP, LDP_POST, LDRX, STP_PRE, STRX


# The verified NSO's text ends at 0x7c45cf0 before rodata at 0x7c46000.
# Its rodata ends at 0xba133e8 before writable data at 0xba14000.
# The loaders map the first gap executable and the second writable.
code = 0x7c45cf0
state = 0xba13fc0
area = state + 16
safe_area = 0x1b81d90  # Utility.getSafeArea


def words(*instructions):
    return struct.pack("<" + "I" * len(instructions), *instructions).hex()


# A Rectangle is returned in x0/x1. An empty rectangle falls through to the
# original function. Only the six calls in IClickableMenu.drawHoverText enter
# this stub, so projection and the game's other uses of the safe area agree.
stub = words(
    ADRP(9, code, area),
    ADDI(9, 9, area & 0xfff),
    LDP(0, 1, 9, 0),
    CMPR(1, 31),
    BEQ(code + 16, code + 24),
    0xd65f03c0,  # ret
    B(code + 24, safe_area),
)
tooltip_calls = (0x17a3f9c, 0x17a3fb4, 0x17a3fec, 0x17a4014, 0x17a402c, 0x17a4044)


def linked_branch(site, destination):
    return B(site, destination) | 0x80000000


# Toolbar.draw and performHoverAction use a fixed twelve-slot geometry, even
# when Farmer.CurrentToolIndex is in an unlocked lower row. Translate only
# the toolbar's reads, selection highlight and click. Inventory order and
# the current tool field still belong to the game.
toolbar_code = 0x7c45d10
get_player = 0x1440570
get_current_tool = 0x13b8c00
set_current_tool = 0x13b9120
get_inventory = 0x13b4cd0
inventory_count = 0x15a7a00
inventory_at = 0x15a7a20
ret = 0xd65f03c0
cmp_tool_limit = 0x7100901f  # cmp w0, #36
row_width = 0x52800188  # mov w8, #12
row_quotient = 0x1ac80809  # udiv w9, w0, w8

column_at = toolbar_code
column = words(
    STP_PRE(29, 30, 31, -16),
    linked_branch(column_at + 4, get_current_tool),
    cmp_tool_limit,
    BEQ(column_at + 12, column_at + 28) | 2,  # b.hs to restore
    row_width,
    row_quotient,
    0x1b088120,  # msub w0, w9, w8, w0
    LDP_POST(29, 30, 31, 16),
    ret,
)
row_slot_at = column_at + len(column) // 2
row_slot = words(
    STP_PRE(1, 30, 31, -16),
    linked_branch(row_slot_at + 4, get_current_tool),
    cmp_tool_limit,
    0x1a9f3000,  # csel w0, w0, wzr, lo
    row_width,
    row_quotient,
    LDP_POST(1, 30, 31, 16),
    0x1b080520,  # madd w0, w9, w8, w1
    ret,
)
item_at = row_slot_at + len(row_slot) // 2
item = words(
    STP_PRE(0, 1, 31, -32),
    STRX(30, 31, 2),
    linked_branch(item_at + 8, get_player),
    LDRX(1, 31, 1),
    linked_branch(item_at + 16, row_slot_at),
    STRX(0, 31, 1),
    LDRX(0, 31),
    linked_branch(item_at + 28, inventory_count),
    0x2a0003e8,  # mov w8, w0
    LDRX(30, 31, 2),
    LDP_POST(0, 1, 31, 32),
    0x6b08003f,  # cmp w1, w8
    BEQ(item_at + 48, item_at + 56) | 2,  # b.hs to null
    B(item_at + 52, inventory_at),
    0xaa1f03e0,  # mov x0, xzr
    ret,
)
click_at = item_at + len(item) // 2
click = words(
    STP_PRE(0, 1, 31, -32),
    STRX(30, 31, 2),
    linked_branch(click_at + 8, row_slot_at),
    STRX(0, 31, 1),
    LDRX(0, 31),
    linked_branch(click_at + 20, get_inventory),
    linked_branch(click_at + 24, inventory_count),
    0x2a0003e8,  # mov w8, w0
    LDRX(30, 31, 2),
    LDP_POST(0, 1, 31, 32),
    0x6b08003f,  # cmp w1, w8
    BEQ(click_at + 44, click_at + 52) | 2,  # b.hs to return
    B(click_at + 48, set_current_tool),
    ret,
)
toolbar_stub = column + row_slot + item + click
assert toolbar_code + len(toolbar_stub) // 2 <= 0x7c46000
toolbar_calls = (
    (0x186ce1c, get_current_tool, column_at),
    (0x186cfdc, get_current_tool, column_at),
    (0x186cfb8, inventory_at, item_at),
    (0x186cfcc, inventory_at, item_at),
    (0x186c110, inventory_at, item_at),
    (0x186c13c, inventory_at, item_at),
    (0x186bc88, set_current_tool, click_at),
)

CUTS = {
    "e7f845093e8cbc68dacf011ccb620d66": [
        (code, "00" * (len(stub) // 2), stub, "Companion tooltip bounds stub"),
        (state, "00" * 32, (b"DMTIP01\0" + bytes(24)).hex(), "Companion tooltip bounds state"),
        *((site, words(B(site, safe_area) | 0x80000000), words(B(site, code) | 0x80000000),
           "Use visible companion bounds for the original tooltip") for site in tooltip_calls),
        (toolbar_code, "00" * (len(toolbar_stub) // 2), toolbar_stub, "Toolbar row helpers"),
        *((site, words(linked_branch(site, old)), words(linked_branch(site, new)),
           "Use the equipped row in the original toolbar") for site, old, new in toolbar_calls),
        # GameMenu.draw uses the full viewport and Color.Black * 0.4 here.
        # Jump to its existing bypass, leaving the menu and world fades intact.
        (0x1798580, words(ADRP(8, 0x1798580, 0xbbc4000)),
         words(B(0x1798580, 0x17985f4)), "Skip the native GameMenu dimmer"),
    ],
}
