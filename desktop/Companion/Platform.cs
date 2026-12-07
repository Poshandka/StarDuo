global using GamePad=HostedGamePad;
global using Mouse=HostedMouse;
global using Keyboard=HostedKeyboard;
global using Stopwatch=HostedStopwatch;
global using SHA256=HostedSha256;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class MacCompanionPlatform
{
    internal static void Initialize(string nativePath)
    {
        NativeLibrary.SetDllImportResolver(typeof(PcCompanion).Assembly,(name,assembly,path)=>
            name=="__Internal"?NativeLibrary.Load(nativePath):IntPtr.Zero);
    }
    internal static string? ChooseArchive()
    {
#if WINDOWS_DESKTOP
        return WindowsBridge.ChooseModZip();
#else
        IntPtr value=Pick();if(value==IntPtr.Zero)return null;
        try{return Marshal.PtrToStringUTF8(value);}finally{Free(value);}
#endif
    }
    [DllImport("__Internal",EntryPoint="starduo_mac_mod_zip")] private static extern IntPtr Pick();
    [DllImport("__Internal",EntryPoint="starduo_mac_free")] private static extern void Free(IntPtr value);
}
internal static class HostedStopwatch
{
    public static long Frequency => System.Diagnostics.Stopwatch.Frequency;
    public static System.Diagnostics.Stopwatch StartNew()=>System.Diagnostics.Stopwatch.StartNew();
    public static long GetTimestamp()=>System.Diagnostics.Stopwatch.GetTimestamp();
    public static TimeSpan GetElapsedTime(long start) => GetElapsedTime(start, GetTimestamp());

    public static TimeSpan GetElapsedTime(long start, long end) =>
        TimeSpan.FromTicks((long)((end - start) * (TimeSpan.TicksPerSecond / (double)Frequency)));
}
internal static class HostedSha256
{
    public static byte[] HashData(Stream stream){using var hash=System.Security.Cryptography.SHA256.Create();return hash.ComputeHash(stream);}
}
namespace ObjCRuntime
{
    [AttributeUsage(AttributeTargets.Method)]internal sealed class MonoPInvokeCallbackAttribute(Type type):Attribute;
}
namespace Foundation
{
    internal sealed class NSUserDefaults
    {
        public static NSUserDefaults StandardUserDefaults {get;}=new();
        private readonly string path=Path.Combine(Environment.GetEnvironmentVariable("STARDUO_MAC_PROFILE")!,"Data/companion-preferences.json");
        private Dictionary<string,JsonElement> values;
        private NSUserDefaults()=>values=File.Exists(path)?JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(File.ReadAllText(path))!:new();
        public bool BoolForKey(string key)=>values.TryGetValue(key,out var value)&&value.ValueKind==JsonValueKind.True;
        public double DoubleForKey(string key)=>values.TryGetValue(key,out var value)?value.GetDouble():0;
        public void SetBool(bool value,string key)=>Set(key,JsonSerializer.SerializeToElement(value));
        public void SetDouble(double value,string key)=>Set(key,JsonSerializer.SerializeToElement(value));
        private void Set(string key,JsonElement value)
        {values[key]=value;var pending=path+".tmp";File.WriteAllText(pending,JsonSerializer.Serialize(values));File.Move(pending,path,true);}
    }
}
