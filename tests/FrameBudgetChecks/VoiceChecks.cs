using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;

internal static class VoiceChecks
{
    static void Check(bool test)
    {
        if (!test) throw new InvalidOperationException("Unexpected audio voice ownership or telemetry.");
    }

    internal static void CheckPool()
    {
        Check(HostedVoicePool.FinalBeforeRefill(true, false, true));
        Check(!HostedVoicePool.FinalBeforeRefill(true, false, false));
        Check(!HostedVoicePool.FinalBeforeRefill(false, false, true));
        Check(!HostedVoicePool.FinalBeforeRefill(true, true, true));
        const int second = 44100 * 4;
        Check(HostedVoicePool.StreamDepth(3, 44100, second * 5 - 1) == 3);
        Check(HostedVoicePool.StreamDepth(3, 44100, second * 5) == 5);
        Check(HostedVoicePool.StreamDepth(3, 48000, 48000 * 4 * 5) == 5);
        Check(HostedVoicePool.StreamDepth(3, 44100, 1024) == 3);
        Check(HostedVoicePool.StreamDepth(3, 22050, second * 5) == 3);
        Check(HostedVoicePool.StreamDepth(4, 44100, second * 5) == 4);
        Check(HostedVoicePool.StreamDepth(3, int.MaxValue, int.MaxValue) == 3);
        foreach (int size in new[] { 1, 2, 32, 256 })
        foreach (bool rotate in new[] { false, true })
        {
            int[] handles=new int[size];
            for (int n=0; n<size; n++) handles[n]=137+n*5;
            var queue=new HostedVoicePool(handles,rotate);
            var free=new List<int>(handles);
            free.Reverse();
            var used=new List<int>(size);
            var rng=new Random(90321);
            for (int i=0; i<40000; i++)
            {
                if (queue.Count>0 && (used.Count==0 || rng.Next(2)==0))
                {
                    int voice=queue.Take();
                    Check(free[0]==voice && !used.Contains(voice));
                    free.RemoveAt(0);
                    used.Add(voice);
                }
                else
                {
                    int j=rng.Next(used.Count);
                    queue.Return(used[j]);
                    free.Insert(rotate?free.Count:0,used[j]);
                    used.RemoveAt(j);
                }
                Check(queue.Count+used.Count==size);
            }
            foreach (int id in used) queue.Return(id);
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int j=0; j<50000; j++) queue.Return(queue.Take());
            Check(GC.GetAllocatedBytesForCurrentThread()==before && queue.Count==size);
            for (int j=0; j<size; j++) Check(handles[j]==137+j*5);
        }
        bool rotateEffects = Environment.GetEnvironmentVariable("STARDUO_AUDIO_LEGACY_INSTANCES") != "1"
            && Environment.GetEnvironmentVariable("STARDUO_AUDIO_LEGACY_RECYCLE") != "1";
        foreach (int size in new[] { 1, 2, 24, 256 })
        {
            var free = new List<object>(size);
            var initial = new object[size];
            for (int i=0; i<size; i++) free.Add(initial[i]=new object());
            for (int n=0; n<3*size; n++)
            {
                Check(HostedVoicePool.EffectSlot(size, false)==size-1);
                int slot=HostedVoicePool.EffectSlot(free.Count, true);
                var value=free[slot];
                Check(ReferenceEquals(value, initial[rotateEffects ? n%size : size-1]));
                free.RemoveAt(slot);
                free.Add(value);
            }
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int n=0; n<50000; n++)
            {
                int slot=HostedVoicePool.EffectSlot(free.Count, (n&3)!=0);
                var value=free[slot];
                free.RemoveAt(slot);
                free.Add(value);
            }
            Check(GC.GetAllocatedBytesForCurrentThread()==before && free.Count==size);
            foreach (var value in initial) Check(free.Contains(value));
        }
        HostedTimeline.Enable();
        try
        {
            foreach (var stage in Enum.GetValues<HostedTimeline.SourceStage>())
            {
                long t=HostedTimeline.Start();
                HostedTimeline.EndSourceStage(t-System.Diagnostics.Stopwatch.Frequency/100,49,stage);
            }
            HostedTimeline.Add(HostedTimeline.Kind.EffectReplay,49,0,2);
            HostedTimeline.RecordEffectBuffer(49,75,true,true);
            HostedTimeline.RecordEffectBuffer(47,65,false,true);
            HostedTimeline.RecordEffectBuffer(41,32,true,false);
            var events=HostedTimeline.Take(out int lost);
            Check(lost==0 && events.Length==18);
            Check(events[15].Type==HostedTimeline.Kind.EffectBuffer && events[15].A==49 &&
                events[15].B==75 && events[15].C==3 && events[16].C==2 && events[17].C==1);
            for(int i=0; i<14; i++)
                Check(events[i].Type==HostedTimeline.Kind.AudioPhase && events[i].A==49 &&
                    events[i].B==i+1 && events[i].C>=9900);
            Check(events[14].Type==HostedTimeline.Kind.EffectReplay && events[14].C==2);
            Check((int)HostedTimeline.SourceStage.Start==5 && (int)HostedTimeline.SourceStage.Unbind==8);
        }
        finally { HostedTimeline.Disable(); }
    }
}
