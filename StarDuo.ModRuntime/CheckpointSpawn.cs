namespace StarDuo.ModRuntime;

public static class CheckpointSpawn
{
    public static Func<bool>? PlaceFarmer { get; set; }

    public static bool TryPlaceFarmer() => PlaceFarmer?.Invoke() == true;
}
