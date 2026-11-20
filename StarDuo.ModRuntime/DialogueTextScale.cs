namespace StarDuo.ModRuntime;

public static class DialogueTextScale
{
    public static float Factor { get; set; } = 1;
    [ThreadStatic] private static int depth;

    public static void Enter() => depth++;
    public static void Exit() => depth--;
    public static float Apply(float size) => Factor == 1 || depth == 0 ? size : size * Factor;
}
