namespace StarDuo.ModRuntime;

// A host must supply all three callbacks before a constructor can omit a texture.
// A later detour blocks new work, but an open menu must still finish its icons.
public static class CollectionIcons
{
    private static Func<object, object, bool>? defer;
    private static Action<object, object, object>? remember;
    private static Action<object>? prepare;
    internal static volatile bool Modified;

    public static void Bind(Func<object, object, bool> eligible, Action<object, object, object> track,
        Action<object> beforeDraw)
    {
        remember = track;
        prepare = beforeDraw;
        defer = eligible;
    }

    public static bool CanDefer(object page, object item) => !Modified && defer?.Invoke(page, item) == true;
    public static void Remember(object icon, object page, object item) => remember!(icon, page, item);
    public static void BeforeDraw(object page) => prepare?.Invoke(page);
}
