namespace StarDuo.ModRuntime;

public static class ToolbarHover
{
    // Desktop and touch-only hosts keep the game's previous-draw visibility rule.
    public static Predicate<object>? BeforeCursorDraw { private get; set; }

    public static bool Allows(object menu) => BeforeCursorDraw?.Invoke(menu) == true;
}
