#if !MACOS_PC_CORE
// Only the outline uses this short lease. A release always asks the game
// about the current inventory, including an in-place Stack change.
internal struct TransferPreview
{
    private int slot, count;
    private long refreshAt;

    internal bool NeedsCheck(int target, int items, long now, bool released)
    {
        if (target < 0)
        {
            this = default;
            return false;
        }
        if (!released && target == slot && items == count && now < refreshAt) return false;
        slot = target;
        count = items;
        refreshAt = now + 50;
        return true;
    }
}
#endif
