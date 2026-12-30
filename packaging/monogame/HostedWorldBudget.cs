using System;

namespace Microsoft.Xna.Framework.Graphics
{
    public static class HostedWorldBudget
    {
        public static bool Automatic { get; set; }
        public static bool FullHdMinimum { get; private set; }
        public static string Selection { get; private set; } = "auto";

        // Set once, before the first world target. Both form factors use the
        // same budget. Only explicit HD mode may upsample a small viewport.
        public static int Configure(string value)
        {
            FullHdMinimum = value == "hd";
            Automatic = false;
            Selection = value;
            switch (value)
            {
                case "720": return 0;
                case "900": return 1;
                case "1080": case "hd": return 2;
                case "original": return -3;
                default: Selection = "auto"; Automatic = true; return -1;
            }
        }
        public static int Tier { get; private set; } = 2;
        private static double now, settleUntil, nextRaise, appliedBy;
        private static int priorTier, requestedWidth, requestedHeight;
        internal static long RequestId { get; private set; }
        internal static long AppliedId { get; private set; }
        internal static bool Pending => waitingForTarget;
        private static bool waitingForTarget;
        private static int memoryWarning;
        private static double memoryUntil;
        public static bool MemoryHold => now < memoryUntil;
        public static void MemoryWarning() => System.Threading.Interlocked.Exchange(ref memoryWarning,1);
        public static bool Holding => Automatic && (waitingForTarget || now < settleUntil);
        public static bool DeferEffectRaise => MemoryHold || Automatic && (Tier < 2 || Holding);

        internal static void Elapse(double seconds)
        {
            if(seconds>0 && !double.IsInfinity(seconds))now+=Math.Min(seconds,2);
            if(System.Threading.Interlocked.Exchange(ref memoryWarning,0)!=0)
                memoryUntil=now+60;
            if(waitingForTarget && now>=appliedBy)
            {
                Tier=priorTier;
                waitingForTarget=false;
                settleUntil=now+4;
                nextRaise=now+25;
                HostedTimeline.Add(HostedTimeline.Kind.WorldBudget,Tier,3,0);
            }
        }

        internal static bool Request(bool raise)
        {
            if(FullHdMinimum || !Automatic || Holding || LogicalWidth<=0 || LogicalHeight<=0 || raise && (now<nextRaise || MemoryHold))return false;
            int direction=raise?1:-1;
            int next=Tier+direction;
            var current=new Point(PixelWidth,PixelHeight);
            while(next>=0 && next<=2 && Fit(LogicalWidth,LogicalHeight,next)==current)next+=direction;
            if(next<0 || next>2)
            {
                if(raise)Tier=2; // Native pixels already satisfy the highest budget.
                return false;
            }
            requestedWidth=LogicalWidth;
            requestedHeight=LogicalHeight;
            RequestId++;
            priorTier=Tier;
            Tier=next;
            waitingForTarget=true;
            appliedBy=now+2;
            nextRaise=now+25;
            HostedTimeline.Add(HostedTimeline.Kind.WorldBudget,Tier,raise?1:-1,0);
            return true;
        }
        public static Point Fit(int width, int height, int tier)
        {
            if (width <= 0 || height <= 0) return new Point(Math.Max(1, width), Math.Max(1, height));
            if (FullHdMinimum)
            {
                // Keep the short edge at 1080 even in a wide window or when zoom
                // makes the logical viewport smaller. Original may render higher.
                double scale = 1080d / Math.Min(width, height);
                if (tier < 0) scale = Math.Max(1d, scale);
                return new Point(checked((int)Math.Round(width * scale)), checked((int)Math.Round(height * scale)));
            }
            if (tier < 0) return new Point(width, height);
            int shortSide = tier == 0 ? 720 : tier == 1 ? 900 : 1080;
            int longSide = shortSide * 16 / 9;
            double ratio = Math.Min(1, Math.Min((double)longSide / Math.Max(width, height),
                                                (double)shortSide / Math.Min(width, height)));
            return new Point(Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
        }

        // DS allocates during the zoom callback, before SetGeometry publishes
        // the new frame. Use that pool's current viewport, never the previous
        // frame. Only fixed policies have a known pixel budget at this point.
        internal static Point FitShadow(string pass, int width, int height, int viewWidth, int viewHeight)
        {
            var original = new Point(width, height);
            if ((pass != "Shadow" && pass != "BelowBuildingsShadow") ||
                (Selection != "1080" && Selection != "hd") ||
                viewWidth <= 0 || viewHeight <= 0 || width <= 0 || height <= 0 ||
                width - viewWidth != 256 || height - viewHeight != 320)
                return original;

            // Preserve a 25% sampling margin above the world in both axes,
            // including the asymmetric padding. Never enlarge the mask.
            var pixels = Fit(viewWidth, viewHeight, 2);
            double scale = 1.25 * Math.Max((double)pixels.X / viewWidth, (double)pixels.Y / viewHeight);
            if (scale >= 1) return original;
            return new Point((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
        }

        public static int LogicalWidth { get; internal set; }
        public static int LogicalHeight { get; internal set; }
        public static int PixelWidth { get; internal set; }
        public static int PixelHeight { get; internal set; }
        public static void SetGeometry(int width, int height, int pixelsWide, int pixelsHigh)
        {
            LogicalWidth = width; LogicalHeight = height; PixelWidth = pixelsWide; PixelHeight = pixelsHigh;
            if(waitingForTarget && width==requestedWidth && height==requestedHeight &&
                Fit(width,height,Tier)==new Point(pixelsWide,pixelsHigh))
            {
                AppliedId=RequestId;
                waitingForTarget=false;
                settleUntil=now+4;
                HostedTimeline.Add(HostedTimeline.Kind.WorldBudget,Tier,2,(long)pixelsWide*pixelsHigh*4);
            }
        }
    }
}
