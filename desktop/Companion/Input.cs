using HarmonyLib;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>Merge the paired phone with the desktop's original input samples.</summary>
internal static class HostedGamePad
{
    private static readonly LinkedList<GamePadState> pending=new();
    private static GamePadState current,physical;
    private static Vector2 assistance;
    private static int receipts,advances,samples;
    private static float maximumLeft;
    internal static object Diagnostic=>new{receipts,advances,samples,maximumLeft,pending=HostedPendingInputCount,
        current=current.ThumbSticks.Left.ToString(),physical=physical.ThumbSticks.Left.ToString()};
    private static readonly Buttons[] buttons=Enum.GetValues<Buttons>().Where(b=>b!=0&&((uint)b&((uint)b-1))==0).ToArray();
    public static int HostedPendingInputCount {get{lock(pending)return pending.Count;}}
    public static void QueueHostedInput(GamePadState value)
    {
        lock(pending)
        {
            receipts++;maximumLeft=Math.Max(maximumLeft,value.ThumbSticks.Left.Length());
            if(pending.Last is {} last&&Mask(last.Value)==Mask(value))last.Value=value;
            else pending.AddLast(value);
        }
    }
    internal static void Advance()
    {advances++;lock(pending){if(pending.First is {} first){current=first.Value;pending.RemoveFirst();}}HostedMouse.Advance();HostedKeyboard.Advance();}
    public static GamePadState GetHostedManualState()=>Merge(physical,current,Vector2.Zero);
    public static void SetHostedAssistance(Vector2 value)=>assistance=value;
    private static Buttons Mask(GamePadState state)=>buttons.Aggregate((Buttons)0,(all,b)=>state.IsButtonDown(b)?all|b:all);
    private static Vector2 Axis(Vector2 a,Vector2 b)=>a.LengthSquared()>=b.LengthSquared()?a:b;
    private static GamePadState Merge(GamePadState a,GamePadState b,Vector2 assist)
    {
        Vector2 left=Axis(a.ThumbSticks.Left,b.ThumbSticks.Left);
        if(left.LengthSquared()<.01f)left=assist;
        return new(left,Axis(a.ThumbSticks.Right,b.ThumbSticks.Right),Math.Max(a.Triggers.Left,b.Triggers.Left),
            Math.Max(a.Triggers.Right,b.Triggers.Right),Mask(a)|Mask(b));
    }
    public static GamePadState GetState(PlayerIndex index)=>Microsoft.Xna.Framework.Input.GamePad.GetState(index);
    private static void Sample(int index,ref GamePadState __result)
    {if(index!=0)return;samples++;physical=__result;__result=Merge(__result,current,assistance);}
#if WINDOWS_DESKTOP
    private static int RemoteRumbleAvailable(int index)=>index==0 && WindowsBridge.RumbleRoute!=0?1:0;
    private static int RemoteVibration(int index,float left,float right,float lt,float rt)=>WindowsBridge.Vibration(left,right,lt,rt);
#else
    [DllImport("__Internal",EntryPoint="starduo_controller_can_rumble")]
    private static extern int RemoteRumbleAvailable(int index);
    [DllImport("__Internal",EntryPoint="starduo_controller_vibration")]
    private static extern int RemoteVibration(int index,float left,float right,float leftTrigger,float rightTrigger);

#endif
    private static void SendPhoneVibration(int __0,float __1,float __2,float __3,float __4,ref bool __result)
    {
        if (__0!=0 || RemoteRumbleAvailable(__0)==0) return;
        var caps=Microsoft.Xna.Framework.Input.GamePad.GetCapabilities(PlayerIndex.One);
        if (caps.IsConnected && (caps.HasLeftVibrationMotor || caps.HasRightVibrationMotor))
            RemoteVibration(__0,0,0,0,0);
        else
            __result |= RemoteVibration(__0,__1,__2,__3,__4)!=0;
    }
    internal static void Install(Harmony harmony)
    {
        var vibration=AccessTools.Method(typeof(Microsoft.Xna.Framework.Input.GamePad),"PlatformSetVibration",
            new[]{typeof(int),typeof(float),typeof(float),typeof(float),typeof(float)});
        harmony.Patch(vibration,postfix:new HarmonyMethod(typeof(HostedGamePad),nameof(SendPhoneVibration)));
        // Stardew samples the overload with independent left/right dead zones.
        // The two-argument wrapper is bypassed by that path.
        var method=AccessTools.Method(typeof(Microsoft.Xna.Framework.Input.GamePad),"GetState",[typeof(int),typeof(GamePadDeadZone),typeof(GamePadDeadZone)]);
        harmony.Patch(method,postfix:new HarmonyMethod(typeof(HostedGamePad),nameof(Sample)));
        harmony.Patch(AccessTools.Method(typeof(Microsoft.Xna.Framework.Input.Mouse),"GetState",Type.EmptyTypes),
            postfix:new HarmonyMethod(typeof(HostedMouse),nameof(HostedMouse.Sample)));
        harmony.Patch(AccessTools.Method(typeof(Microsoft.Xna.Framework.Input.Keyboard),"GetState",Type.EmptyTypes),
            postfix:new HarmonyMethod(typeof(HostedKeyboard),nameof(HostedKeyboard.Sample)));
    }
}
internal static class HostedMouse
{
    private static readonly Queue<(int X,int Y,ButtonState Button)> pending=new();
    private static (int X,int Y,ButtonState Button) current;
    private static bool active;
    public static void QueuePointerInput(int x,int y,ButtonState button,bool replace)
    {lock(pending){active=true;pending.Enqueue((x,y,button));}}
    internal static void Advance(){lock(pending)if(pending.TryDequeue(out var value))current=value;}
    public static void Sample(ref MouseState __result)
    {
        if(!active)return;
        __result=new MouseState(current.X,current.Y,__result.ScrollWheelValue,current.Button,__result.MiddleButton,
            __result.RightButton,__result.XButton1,__result.XButton2);
        if(current.Button==ButtonState.Released&&pending.Count==0)active=false;
    }
}
internal static class HostedKeyboard
{
    private static readonly Queue<Keys> pending=new();
    private static Keys? current;
    public static void QueueHostedKey(Keys value){lock(pending)pending.Enqueue(value);}
    internal static void Advance(){lock(pending){if(current!=null)current=null;else if(pending.TryDequeue(out var value))current=value;}}
    public static KeyboardState GetState()=>Microsoft.Xna.Framework.Input.Keyboard.GetState();
    public static void Sample(ref KeyboardState __result)
    {if(current is {} value)__result=new KeyboardState(__result.GetPressedKeys().Append(value).Distinct().ToArray());}
}
