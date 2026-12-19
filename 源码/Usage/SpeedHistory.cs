using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ModelDock;

internal readonly record struct SpeedPoint(DateTimeOffset At,double Rate,bool Average=false);

// UI thread owns the samples. Each UTC hour file stores one peak per active
// second as (UTC ticks, tok/s, source flag). Repeated local hours stay distinct.
internal sealed class SpeedHistory(string data,Action<string> warn)
{
    const long Hour=TimeSpan.TicksPerHour,Second=TimeSpan.TicksPerSecond;
    const int RetainedHours=26;
    const int RecordSize=sizeof(long)+sizeof(double)+sizeof(byte);
    const string Format="'速度-'yyyyMMddHH'.bin'";
    readonly string folder=Path.Combine(data,"用量");
    readonly SortedDictionary<long,Bucket> hours=[];
    readonly HashSet<long> expired=[];
    Task writing=Task.CompletedTask;
    long latest=-1,lastWrite;

    sealed class Bucket
    {
        public readonly SortedList<int,SpeedPoint> Points=[];
        public volatile bool Dirty;
        public bool Add(SpeedPoint point)
        {
            int second=(int)(point.At.UtcTicks%Hour/Second);
            // A short reply's average only fills a second with no live reading.
            if(Points.TryGetValue(second,out var old)&&
                (old.Average==point.Average?old.Rate>=point.Rate:!old.Average))return false;
            Points[second]=point;
            return true;
        }
    }

    string PathOf(long hour)=>Path.Combine(folder,new DateTime(hour*Hour,DateTimeKind.Utc).ToString(Format,CultureInfo.InvariantCulture));

    public void Read(DateTimeOffset now)
    {
        latest=now.UtcTicks/Hour;
        if(!Directory.Exists(folder))return;
        try{
            foreach(var file in new DirectoryInfo(folder).EnumerateFiles("速度-??????????.bin")){
                if(!DateTime.TryParseExact(file.Name,Format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
                    ||file.LinkTarget!=null)continue;
                long hour=date.Ticks/Hour;
                if(hour<latest-RetainedHours){expired.Add(hour);continue;}
                if(hour>latest)continue;
                try{
                    using var reader=new BinaryReader(file.OpenRead());
                    long bytes=reader.BaseStream.Length;
                    if(bytes<=0||bytes>3600*RecordSize)throw new InvalidDataException("长度异常");
                    var bucket=new Bucket();
                    bool invalid=bytes%RecordSize!=0;
                    for(long i=0;i<bytes/RecordSize;i++){
                        long ticks=reader.ReadInt64();
                        double value=reader.ReadDouble();
                        byte source=reader.ReadByte();
                        if(ticks<0||ticks>DateTime.MaxValue.Ticks||ticks/Hour!=hour||
                            !double.IsFinite(value)||value<=0||source>1){invalid=true;continue;}
                        bucket.Add(new(new DateTimeOffset(ticks,TimeSpan.Zero).ToLocalTime(),value,source==1));
                    }
                    hours[hour]=bucket;
                    if(invalid)warn("已跳过损坏的生成速度记录 "+file.Name);
                }catch(Exception e){warn("无法读取生成速度记录 "+file.Name+"  "+e.Message);}
            }
        }catch(Exception e){warn("生成速度记录读取失败 "+e.Message);}
        Flush();
    }

    public void Record(DateTimeOffset at,double value,bool average=false)
    {
        if(value<=0||!double.IsFinite(value))return;
        long hour=at.UtcTicks/Hour;
        if(hour<latest-RetainedHours)return;
        if(hour>latest){
            latest=hour;
            while(hours.Count!=0){
                long key=hours.First().Key;
                if(key>=latest-RetainedHours)break;
                hours.Remove(key);
                expired.Add(key);
            }
        }
        if(!hours.TryGetValue(hour,out var bucket))hours.Add(hour,bucket=new());
        if(bucket.Add(new(at.ToLocalTime(),value,average)))bucket.Dirty=true;
        Checkpoint();
    }

    public void Checkpoint(){
        if(writing.IsCompleted&&(lastWrite==0||Environment.TickCount64-lastWrite>=30000)&&hours.Values.Any(b=>b.Dirty))Flush();
    }

    // Downsample only at query time. The endpoints and the original time of
    // the winning sample survive even in partially visible five-second bins.
    public IEnumerable<SpeedPoint> Enumerate(DateTimeOffset start,DateTimeOffset end)
    {
        if(start>end)yield break;
        long from=start.UtcTicks,to=end.UtcTicks;
        long previous=-1;
        SpeedPoint best=default;
        foreach(var (hour,bucket) in hours){
            if(hour<from/Hour)continue;
            if(hour>to/Hour)break;
            foreach(var point in bucket.Points.Values){
                long t=point.At.UtcTicks;
                if(t<from)continue;
                if(t>to)break;
                if(t>=to-Hour){
                    if(previous>=0){yield return best;previous=-1;}
                    yield return point;
                    continue;
                }
                long slot=t/(5*Second);
                if(slot!=previous){
                    if(previous>=0)yield return best;
                    previous=slot;
                    best=point;
                }else if(point.Rate>best.Rate||point.Rate==best.Rate&&best.Average&&!point.Average)best=point;
            }
        }
        if(previous>=0)yield return best;
    }
    public SpeedPoint[] Window(DateTimeOffset start,DateTimeOffset end)=>Enumerate(start,end).ToArray();

    // Take immutable snapshots of changed hours only, normally at most 61 KB
    // per write. Serialize writes so a late flush cannot restore stale values.
    public void Flush()
    {
        var work=new List<(string Path,Bucket Bucket,SpeedPoint[] Rows)>();
        foreach(var (key,bucket) in hours){
            if(!bucket.Dirty)continue;
            bucket.Dirty=false;
            work.Add((PathOf(key),bucket,bucket.Points.Values.ToArray()));
        }
        if(work.Count==0&&expired.Count==0)return;
        var obsolete=expired.Select(PathOf).ToArray();
        expired.Clear();
        var prior=writing;
        lastWrite=Environment.TickCount64;
        writing=Task.Run(async()=>{
            await prior.ConfigureAwait(false);
            foreach(var path in obsolete)try{
                if(new FileInfo(path).LinkTarget==null)File.Delete(path);
            }catch(Exception e){warn("过期生成速度记录清理失败 "+e.Message);}
            foreach(var (path,bucket,rows) in work)try{
                WriteHour(path,rows);
            }catch(Exception e){
                bucket.Dirty=true;
                warn("生成速度记录保存失败 "+e.Message);
            }
        });
    }
    void WriteHour(string path,SpeedPoint[] rows)
    {
        Directory.CreateDirectory(folder);
        string temp=path+"."+Path.GetRandomFileName();
        var output=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            using(var writer=new BinaryWriter(output)){
                foreach(var point in rows){
                    writer.Write(point.At.UtcTicks);
                    writer.Write(point.Rate);
                    writer.Write(point.Average);
                }
            }
            File.Move(temp,path,true);
        }catch{File.Delete(temp);throw;}
    }
    public void Close(){Flush();writing.GetAwaiter().GetResult();}
}
