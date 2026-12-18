using System;

namespace ModelDock;

// One window per loaded engine. TickCount64 is monotonic and independent of wall-clock changes.
internal sealed class IdleWindow
{
    public const int DefaultMinutes=240, MaxMinutes=7*24*60;
    long? since;
    UsageTotals? previous;

    public void Reset(){since=null;previous=null;}

    public static bool IsIdle(Snapshot frame,bool busy) =>
        !busy && frame is {Ready:true,Running:0,Queued:0,Capacity:>0}
        && frame.Slots is not {Length:>0};

    public TimeSpan? Remaining(long now,int minutes) => since is long start
        ? TimeSpan.FromMilliseconds(Math.Max(0,minutes*60000L-(now-start))) : null;

    public bool Observe(Snapshot frame,bool busy,bool enabled,int minutes,long now)
    {
        // Counters also catch short external requests between two polling samples.
        var usage=frame.Usage;
        if(!enabled||!IsIdle(frame,busy)||usage==null||
           (usage.Requests==null&&usage.Generated==null&&usage.Evaluated==null&&usage.Prompt==null))
        {
            Reset();
            return false;
        }
        if(since==null||previous!=usage)since=now;
        previous=usage;
        return now-since.Value>=minutes*60000L;
    }

    public static string Duration(int minutes) => (minutes/60,minutes%60) switch{
        (0,var m)=>$"{m} 分钟",(var h,0)=>$"{h} 小时",(var h,var m)=>$"{h} 小时 {m} 分钟"
    };
}
