#if PRECOMPILED_PC_CORE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;

/// <summary>A bounded, nonblocking GPU readback on the existing render context.</summary>
internal sealed class GpuFrameReader : IDisposable
{
    private IntPtr reader;
    private Color[] pixels=[];
    private bool pending,disabled;
    private int queued,completed,contextChanges,errors,polls;
    private double issueMilliseconds,copyMilliseconds,maxIssueMilliseconds,maxCopyMilliseconds;
    public bool Pending=>pending;
    public bool Allocated=>reader!=IntPtr.Zero;
    public Color[] Pixels=>pixels;
    public object Diagnostic=>new {pending,queued,completed,contextChanges,errors,pixels=pixels.Length,
        issueMilliseconds=queued==0?0:issueMilliseconds/queued,copyMilliseconds=completed==0?0:copyMilliseconds/completed,
        maxIssueMilliseconds,maxCopyMilliseconds,polls};
    public bool Begin(Rectangle crop,int surfaceHeight,long token, bool topOrigin = true, bool flipRows = true, bool boundTarget = false, int texture = 0)
    {
        if(pending||disabled)return false;
        if(reader==IntPtr.Zero)reader=Create();
        if(reader==IntPtr.Zero)return false;
        int length=checked(crop.Width*crop.Height);
        if(pixels.Length!=length)pixels=new Color[length];
        long start=Stopwatch.GetTimestamp();
        int result=texture > 0 ? BeginTexture(reader,texture,crop.Width,crop.Height) :
            BeginNative(reader,crop.X,topOrigin ? surfaceHeight-crop.Bottom : crop.Y,crop.Width,crop.Height,token,flipRows ? 1 : 0,boundTarget ? 1 : 0);
#if !MACOS_PC_CORE
        if (HostedTimeline.Enabled) HostedTimeline.Finish(HostedTimeline.Kind.ReadbackIssue,start,crop.Width,crop.Height);
#endif
        double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if(result==1){queued++;issueMilliseconds+=elapsed;maxIssueMilliseconds=Math.Max(maxIssueMilliseconds,elapsed);pending=true;return true;}
        HandleFailure(result);return false;
    }
    public unsafe bool TryRead(out long token)
    {
        token=0;if(!pending)return false;
        long start=Stopwatch.GetTimestamp();int result;
        fixed(Color* output=pixels)result=PollNative(reader,(IntPtr)output,checked(pixels.Length*4),out token);
        polls++;double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if(result==0)return false;
#if !MACOS_PC_CORE
        if(result==1 && HostedTimeline.Enabled) HostedTimeline.Finish(HostedTimeline.Kind.ReadbackReady,start,pixels.Length,token);
#endif
        pending=false;
        if(result==1){completed++;copyMilliseconds+=elapsed;maxCopyMilliseconds=Math.Max(maxCopyMilliseconds,elapsed);return true;}
        HandleFailure(result);return false;
    }
    private void HandleFailure(int code)
    {
        if(code==-2){contextChanges++;Dispose();return;}
        if(code>=0)return;
        errors++;disabled=true;Console.WriteLine("[StarDuo preview] GPU readback failed: "+code);
    }
    public void Dispose()
    {
        if(reader!=IntPtr.Zero)Destroy(reader);
        reader=IntPtr.Zero;pending=disabled=false;pixels=[];
    }
    [DllImport("__Internal",EntryPoint="starduo_readback_create")] private static extern IntPtr Create();
    [DllImport("__Internal",EntryPoint="starduo_readback_begin")] private static extern int BeginNative(IntPtr reader,int x,int y,int width,int height,long token,int flipRows,int boundTarget);
    [DllImport("__Internal",EntryPoint="starduo_readback_texture")] private static extern int BeginTexture(IntPtr reader,int texture,int width,int height);
    [DllImport("__Internal",EntryPoint="starduo_readback_poll")] private static extern int PollNative(IntPtr reader,IntPtr output,int bytes,out long token);
    [DllImport("__Internal",EntryPoint="starduo_readback_destroy")] private static extern void Destroy(IntPtr reader);
}
#endif
