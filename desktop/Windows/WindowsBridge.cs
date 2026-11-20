using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

internal static class WindowsBridge
{
    private static readonly ConcurrentQueue<JsonElement> inbox = new();
    private static Channel<object>? outbound;
    private static Process? child;
    private static IMonitor? monitor;
    private static string? profile;
    private static string status = "Starting local sharing…";
    private static string code = "";
    private static bool showPanel, paired, held;
    private static long lastInput;
    internal static uint RumbleRoute { get; private set; }
    internal static Action<string,long>? Action;
    internal static Action<string>? Image;
    internal static Action<ulong,int,int,int,int>? Input;

    internal static void Start(string userProfile, IMonitor log)
    {
        profile = userProfile;
        monitor = log;
        StartService();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => outbound?.Writer.TryComplete();
    }

    private static void StartService()
    {
        if (child is { HasExited: false } || profile == null) return;
        var support = Path.Combine(Environment.GetEnvironmentVariable("STARDUO_DESKTOP_RUNTIME")!, "StarDuoSupport");
        var start = new ProcessStartInfo(Path.Combine(support, "python", "python.exe")) {
            WorkingDirectory = support, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] {"-I", "-B", Path.Combine(support, "remote.py"), Path.Combine(profile, "SecondScreen")})
            start.ArgumentList.Add(argument);
        status = "Starting local sharing…";
        try
        {
            var process = Process.Start(start) ?? throw new IOException("Could not start local sharing");
            child = process;
            var channel = Channel.CreateBounded<object>(new BoundedChannelOptions(128) { SingleReader = true });
            outbound = channel;
            _ = Task.Run(async () => {
                try {
                    await foreach (var message in channel.Reader.ReadAllAsync())
                        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
                } catch (IOException) { }
                finally { process.StandardInput.Close(); }
            });
            _ = Task.Run(async () => {
                try {
                    while (await process.StandardOutput.ReadLineAsync() is {} line)
                    {
                        using var json = JsonDocument.Parse(line);
                        if (inbox.Count < 512) inbox.Enqueue(json.RootElement.Clone());
                    }
                } catch (Exception error) { LogError(error.Message); }
                finally { channel.Writer.TryComplete(); LogError("Sharing stopped. Press F8 to retry."); }
            });
            _ = Task.Run(async () => { while (await process.StandardError.ReadLineAsync() is {} line) monitor?.Log(line, LogLevel.Debug); });
        }
        catch (Exception error) { LogError(error.Message); }
    }

    private static void LogError(string message) =>
        inbox.Enqueue(JsonSerializer.SerializeToElement(new { @event = "error", message }));

    internal static void Poll()
    {
        while (inbox.TryDequeue(out var packet))
        {
            switch (packet.GetProperty("event").GetString())
            {
                case "ready":
                    code = packet.GetProperty("code").GetString()!;
                    status = "Open Second screen on your iPhone.";
                    break;
                case "paired":
                    paired = packet.GetProperty("active").GetBoolean();
                    status = paired ? "iPhone connected" : "Open Second screen on your iPhone.";
                    Action?.Invoke("native_remote_presented", paired ? 1 : 0);
                    if (!paired) Release();
                    break;
                case "input" when paired:
                    var axes = packet.GetProperty("axes");
                    ulong buttons = packet.GetProperty("buttons").GetUInt64();
                    int lx = axes[0].GetInt32(), ly = axes[1].GetInt32(), rx = axes[2].GetInt32(), ry = axes[3].GetInt32();
                    Input?.Invoke(buttons,lx,ly,rx,ry);
                    held = buttons != 0 || (lx | ly | rx | ry) != 0;
                    lastInput = Stopwatch.GetTimestamp();
                    RumbleRoute = packet.GetProperty("route").GetUInt32();
                    break;
                case "action" when paired: Action?.Invoke(packet.GetProperty("name").GetString()!, packet.GetProperty("value").GetInt64()); break;
                case "image" when paired: Image?.Invoke(packet.GetProperty("key").GetString()!); break;
                case "error":
                    if (paired) Action?.Invoke("native_remote_presented",0);
                    paired = false; code = ""; Release();
                    status = packet.GetProperty("message").GetString()!;
                    monitor?.Log(status,LogLevel.Warn);
                    break;
            }
        }
        if (held && Stopwatch.GetElapsedTime(lastInput).TotalMilliseconds > 350) Release();
    }

    private static void Release() { held = false; RumbleRoute = 0; Input?.Invoke(0,0,0,0,0); }
    internal static bool Connected => paired;
    internal static void Send(object message) { if (paired) outbound?.Writer.TryWrite(message); }
    internal static void Notice(string message) => monitor?.Log(message, LogLevel.Info);
    internal static int Vibration(float left, float right, float lt, float rt)
    {
        if (!paired || RumbleRoute == 0) return 0;
        static int Level(float value) => (int)Math.Round(Math.Clamp(value, 0, 1)*255);
        Send(new { kind="rumble", levels=(Level(Math.Max(left,lt))<<8) | Level(Math.Max(right,rt)) });
        return 1;
    }
    internal static void ShowPairing()
    {
        if (child == null || child.HasExited) { showPanel = true; StartService(); } else showPanel = !showPanel;
    }
    internal static void DrawPairing(SpriteBatch batch)
    {
        if (!showPanel || Game1.smallFont == null || Game1.staminaRect == null) return;
        var text = "Stardew  /  iPhone\n" + (code == "" ? "" : code + "\n") + status + "\nF8   Close";
        var size = Game1.smallFont.MeasureString(text);
        var viewport = batch.GraphicsDevice.Viewport;
        var pos = new Vector2(Math.Max(16, (viewport.Width-size.X)/2), Math.Max(16, (viewport.Height-size.Y)/2));
        batch.Draw(Game1.staminaRect, new Rectangle((int)pos.X-14,(int)pos.Y-10,(int)size.X+28,(int)size.Y+20), new Color(53,33,23,242));
        batch.DrawString(Game1.smallFont,text,pos,Color.Wheat);
    }

    internal static string? ChooseModZip()
    {
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true };
        foreach (var arg in new[] { "-NoProfile","-STA","-Command",
            "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); Add-Type -AssemblyName System.Windows.Forms; $d=New-Object System.Windows.Forms.OpenFileDialog; $d.Filter='Mod ZIP (*.zip)|*.zip'; if($d.ShowDialog() -eq 'OK'){[Console]::Write($d.FileName)}" })
            info.ArgumentList.Add(arg);
        info.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(info);
        var path = process?.StandardOutput.ReadToEnd();
        return string.IsNullOrEmpty(path) ? null : path;
    }
}

internal sealed partial class PcCompanion
{
    private static void NativeCallbacks(ActionCallback action,InputCallback input,ImageCallback image)
    {
        WindowsBridge.Action = QueueAction;
        WindowsBridge.Input = (mask,lx,ly,rx,ry) => input(mask,lx,ly,rx,ry);
        WindowsBridge.Image = name => instance?.imageRequests.Enqueue(name);
    }
    private static void NativePublish(string json)
    {
        if (!WindowsBridge.Connected) return;
        using var document = JsonDocument.Parse(json);
        WindowsBridge.Send(new { kind="state", state=document.RootElement.Clone(),
            controller=Microsoft.Xna.Framework.Input.GamePad.GetCapabilities(PlayerIndex.One).IsConnected });
    }
    private static void NativeImage(string key,IntPtr pixels,int width,int height,long revision)
    {
        if (!WindowsBridge.Connected || pixels == IntPtr.Zero) return;
        var rgba = new byte[checked(4*width*height)];
        Marshal.Copy(pixels,rgba,0,rgba.Length);
        WindowsBridge.Send(new {kind="image",key,w=width,h=height,revision,rgba});
    }
    private static unsafe void NativeModPreview(string key,string file,int crop)
    {
        try
        {
            using var stream=File.OpenRead(file);
            using var texture=Texture2D.FromStream(Game1.graphics.GraphicsDevice,stream);
            if ((long)texture.Width*texture.Height>16000000) throw new InvalidDataException("Preview too large");
            int w=texture.Width, h=texture.Height;
            if(crop!=0){w=Math.Min(w,crop==1?64:48);h=Math.Min(h,crop==1?64:96);}
            var raw=new Color[w*h];texture.GetData(0,new Rectangle(0,0,w,h),raw,0,raw.Length);
            double scale=Math.Min(1,Math.Min(192d/w,112d/h));
            int width=Math.Max(1,(int)(w*scale)),height=Math.Max(1,(int)(h*scale));
            var sample=new Color[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)sample[y*width+x]=raw[(y*h/height)*w+x*w/width];
            fixed(Color* p=sample)NativeImage(key,(IntPtr)p,width,height,0);
        }
        catch(Exception error){WindowsBridge.Notice(error.Message);int clear=0;NativeImage(key,(IntPtr)(&clear),1,1,0);}
    }
    private static void NativeNotice(string message)=>WindowsBridge.Notice(message);
    private static void NativeKeyboardFocus(long session,string text){}
}
