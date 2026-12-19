#if INTEGRATION_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModelDock;

internal static class VerifySpeedHistory
{
    public static void Check(string tempRoot)
    {
        static void Need(bool condition,string label)
        {
            if(!condition)throw new InvalidOperationException("Speed history: "+label);
        }
        var data=Path.Combine(tempRoot,"速度存储测试-"+Guid.NewGuid().ToString("N"));
        var folder=Path.Combine(data,"用量");
        var warnings=new List<string>();
        var now=new DateTimeOffset(2026,12,19,0,10,0,TimeSpan.FromHours(8));
        var history=new SpeedHistory(data,warnings.Add);
        history.Read(now);
        foreach(double value in new[]{0,-1,double.NaN,double.PositiveInfinity,double.NegativeInfinity})
            history.Record(now,value);
        history.Close();
        Need(!Directory.Exists(folder),"empty run leaves no speed records");

        var yesterday=now.AddMinutes(-30);
        var earlier=now.AddHours(-2);
        var peakTime=earlier.AddSeconds(2).AddMilliseconds(128);
        history=new(data,warnings.Add);
        history.Read(now);
        history.Record(yesterday,200,true);
        history.Record(now,40,true);
        history.Record(now.AddMilliseconds(222),23);
        history.Record(now.AddMilliseconds(700),90,true);
        history.Record(now.AddMilliseconds(898),24);
        history.Flush();
        history.Record(earlier,17);
        history.Record(peakTime,109.75,true);
        history.Record(earlier.AddSeconds(4),28);
        history.Record(earlier.AddSeconds(5),31);
        history.Record(yesterday.AddSeconds(1),22);
        history.Record(yesterday.AddSeconds(2),25);
        var after=now.AddSeconds(1);
        var rows=history.Window(earlier,after);
        Need(rows.Length==6&&rows[0]==new SpeedPoint(peakTime,109.75,true)&&rows[1].Rate==31,
            "five-second maximum retains timestamp and source");
        Need(rows[^1]==new SpeedPoint(now.AddMilliseconds(898),24)&&rows[2].Rate==200&&rows[2].Average,
            "direct samples outrank reply averages within the same second only");
        Need(history.Window(peakTime.AddTicks(1),after).First().Rate==28&&history.Window(after,earlier).Length==0&&
            history.Window(now.AddMinutes(-10),after).Length==1,"partial interval, invalid range and midnight");
        history.Close();
        history=new(data,warnings.Add);
        history.Read(after);
        Need(rows.SequenceEqual(history.Enumerate(earlier,after))&&warnings.Count==0,"restart restores ordered records");
        history.Close();

        var files=Directory.GetFiles(folder,"*.bin").Order().ToArray();
        using(var file=File.Open(files[0],FileMode.Append))file.WriteByte(255);
        history=new(data,warnings.Add);
        history.Read(after);
        Need(warnings.Count==1&&rows.SequenceEqual(history.Window(earlier,after)),"truncated tail leaves valid samples readable");
        File.WriteAllText(Path.Combine(folder,"2026-12-19.json"),"[]");
        var later=now.AddHours(28);
        history.Record(later,9);
        history.Close();
        Need(files.All(f=>!File.Exists(f))&&File.Exists(Path.Combine(folder,"2026-12-19.json")),"retention preserves usage reports");

        // Two different UTC instants with the same fall-back wall clock time.
        var first=new DateTimeOffset(2026,11,1,1,30,0,TimeSpan.FromHours(-4));
        var second=first.AddHours(1).ToOffset(TimeSpan.FromHours(-5));
        var other=Path.Combine(data,"offsets");
        history=new(other,warnings.Add);
        history.Record(second,19);
        history.Record(first,43);
        history.Close();
        history=new(other,warnings.Add);
        history.Read(second);
        Need(history.Window(first,second).SequenceEqual(new SpeedPoint[]{new(first,43),new(second,19)}),
            "fall-back hour and out-of-order samples");
        history.Close();
    }
}
#endif
