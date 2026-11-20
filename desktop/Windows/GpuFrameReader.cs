using Microsoft.Xna.Framework;
using StardewValley;

internal sealed class GpuFrameReader : IDisposable
{
    private long frameToken;
    public Color[] Pixels {get; private set;} = Array.Empty<Color>();
    public bool Allocated => Pixels.Length > 0;
    public bool Pending {get; private set;}
    public object Diagnostic => new { Pending, pixels = Pixels.Length };
    public bool Begin(Rectangle crop,int backBufferHeight,long token)
    {
        if (Pending) return false;
        var length=checked(crop.Width*crop.Height);
        if (Pixels.Length!=length) Pixels=new Color[length];
        Game1.graphics.GraphicsDevice.GetBackBufferData(crop,Pixels,0,length);
        frameToken=token;Pending=true;
        return true;
    }
    public bool TryRead(out long token)
    {
        token=frameToken;
        if (!Pending) return false;
        Pending=false;
        return true;
    }
    public void Dispose(){Pending=false;Pixels=Array.Empty<Color>();}
}
