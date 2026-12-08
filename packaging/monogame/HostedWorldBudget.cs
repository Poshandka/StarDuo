using System;

namespace Microsoft.Xna.Framework.Graphics
{
    public static class HostedWorldBudget
    {
        public static bool Automatic { get; set; }
        public static int Tier { get; private set; } = 2;
        private static double now, settleUntil, nextRaise, appliedBy;
        private static int priorTier;
        private static bool waitingForTarget;
        public static bool Holding => Automatic && (waitingForTarget || now < settleUntil);
        public static bool DeferEffectRaise => Automatic && (Tier < 2 || Holding);

        internal static void Elapse(double seconds)
        {
            if(seconds>0 && !double.IsInfinity(seconds))now+=Math.Min(seconds,2);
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
            if(!Automatic || Holding || LogicalWidth<=0 || LogicalHeight<=0 || raise && now<nextRaise)return false;
            int direction=raise?1:-1;
            int next=Tier+direction;
            var current=new Point(PixelWidth,PixelHeight);
            while(next>=0 && next<=2 && Fit(LogicalWidth,LogicalHeight,next)==current)next+=direction;
            if(next<0 || next>2)
            {
                if(raise)Tier=2; // Native pixels already satisfy the highest budget.
                return false;
            }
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
            int shortSide = tier == 0 ? 720 : tier == 1 ? 900 : 1080;
            int longSide = shortSide * 16 / 9;
            double ratio = Math.Min(1, Math.Min((double)longSide / Math.Max(width, height),
                                                (double)shortSide / Math.Min(width, height)));
            return new Point(Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
        }

        public static int LogicalWidth { get; internal set; }
        public static int LogicalHeight { get; internal set; }
        public static int PixelWidth { get; internal set; }
        public static int PixelHeight { get; internal set; }
        public static void SetGeometry(int width, int height, int pixelsWide, int pixelsHigh)
        {
            LogicalWidth = width; LogicalHeight = height; PixelWidth = pixelsWide; PixelHeight = pixelsHigh;
            if(waitingForTarget && Fit(width,height,Tier)==new Point(pixelsWide,pixelsHigh))
            {
                waitingForTarget=false;
                settleUntil=now+4;
                HostedTimeline.Add(HostedTimeline.Kind.WorldBudget,Tier,2,(long)pixelsWide*pixelsHigh*4);
            }
        }
    }
}
