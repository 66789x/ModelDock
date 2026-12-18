using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
namespace ModelDock;

internal sealed record UsageEntry(DateTimeOffset At,string Model,string Engine,string Scope,long? Input,long? Output,long? Cached,long? Requests,long? PairedInput,long? Evaluated) {
 public long Tokens=>(Input??Evaluated??0)+(Output??0);
 public bool Partial=>Input==null||Output==null;
 public string Rate=>PairedInput>0&&Cached.HasValue?$"{100d*Cached/PairedInput:0.#}%":"—";
 public string Amount=>(Limited?"≥ ":"")+Tokens.ToString("N0");
 public static UsageEntry Combine(IEnumerable<UsageEntry> source){
  var a=source as UsageEntry[]??source.ToArray();
  if(a.Length==0)return new(default,"","","",0,0,null,0,null,0);
  long? Sum(Func<UsageEntry,long?> value,bool strict=false){
   long? sum=null;
   foreach(var item in a){
    if(value(item) is long n)sum=(sum??0)+n;
    else if(strict)return null;
   }
   return sum;
  }
  return a[0] with{At=a.Max(x=>x.At),Input=Sum(x=>x.Input,true),Output=Sum(x=>x.Output),
   Cached=Sum(x=>x.Cached),PairedInput=Sum(x=>x.PairedInput),Requests=Sum(x=>x.Requests,true),
   Evaluated=Sum(x=>x.Input??x.Evaluated),Incomplete=a.Any(x=>x.Partial||x.Incomplete)};
 }
 public bool Incomplete{get;init;}
 public bool Limited=>Incomplete||Partial;
}

// Only aggregate counters, model display name and engine version are recorded. UI-thread owned.
// A launch uses one authoritative source. If native counters appear, tentative app replies are discarded.
internal sealed class UsageLedger {
 readonly string folder;
 readonly Action<string> warn;
 readonly List<UsageEntry> rows=[],fallback=[];
 readonly HashSet<DateOnly> dirty=[];
 readonly HashSet<DateOnly> protectedDays=[];
 long? input=0,output=0,requests=0,evaluated=0,paired=0,pairedCache=0;
 bool native;
 Task writing=Task.CompletedTask;
 DateTime lastWrite=DateTime.MinValue;
 public long Revision{get;private set;}
 public UsageLedger(string data,Action<string> warning){
  folder=Path.Combine(data,"用量");warn=warning;
 }
 string FileName(DateOnly day)=>Path.Combine(folder,day.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+".json");
 public void Read(DateTime now){
  if(!Directory.Exists(folder))return;
  DateOnly today=DateOnly.FromDateTime(now);
  for(int n=0;n<8;n++){
   var date=today.AddDays(-n);
   var path=FileName(date);if(!File.Exists(path))continue;
   try{
    var entries=JsonSerializer.Deserialize<UsageEntry[]>(File.ReadAllBytes(path));
    if(entries==null||entries.Any(x=>x==null||string.IsNullOrEmpty(x.Model)||x.Engine==null||x.Scope==null||
      x.Input<0||x.Output<0||x.Cached<0||x.Cached>x.PairedInput||x.Requests<0||x.Evaluated<0||DateOnly.FromDateTime(x.At.Date)!=date))
      throw new InvalidDataException("数据格式错误");
    rows.AddRange(entries);
   }catch(Exception e){protectedDays.Add(date);warn("已保留无法读取的用量文件 "+path+"  "+e.Message);}
  }
  try{
   foreach(var file in Directory.EnumerateFiles(folder,"????-??-??.json")){
    if(DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file),"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var date)&&
      date<today.AddDays(-29)&&new FileInfo(file).LinkTarget==null)File.Delete(file);
   }
  }catch(Exception e){warn("旧报表维护失败 "+e.Message);}
  Revision++;
 }
 public void Begin(){
  End();input=output=requests=evaluated=paired=pairedCache=0;native=false;
 }
 public void End(){
  foreach(var r in fallback)Append(rows,r);
  fallback.Clear();Flush(true);
 }
 static long? Diff(ref long? previous,long? current){
  if(current is not >=0)return null;
  long? delta=current>=previous?current-previous:current;
  previous=current;return delta;
 }
 public void Observe(RunPlan p,UsageTotals? seen,DateTimeOffset at){
  if(seen==null||seen.Prompt==null&&seen.Generated==null&&seen.Evaluated==null)return;
  if(!native&&!(seen.Prompt>0||seen.Generated>0||seen.Evaluated>0))return;
  if(!native){native=true;foreach(var item in fallback)dirty.Add(DateOnly.FromDateTime(item.At.Date));if(fallback.Count>0){fallback.Clear();Revision++;}}
  // Keep one input watermark when a partial metrics response is followed by an inclusive total.
  var raw=seen.Prompt??(seen.Evaluated+pairedCache);
  var credit=Diff(ref input,raw);
  long? i=seen.Prompt.HasValue?credit:null;var o=Diff(ref output,seen.Generated);
  var r=Diff(ref requests,seen.Requests);var n=i.HasValue?Diff(ref evaluated,seen.Evaluated):credit;
  long? c=null,b=null;
  if(seen.Cached>=0&&seen.Prompt>=seen.Cached){
   b=Diff(ref paired,seen.Prompt);c=Diff(ref pairedCache,seen.Cached);
   if(c>b){b=c=null;}
  }
  if(credit>0||o>0||r>0||c>0||b>0)Append(rows,new(at,p.Model.Name,p.Engine.ToString(),seen.Scope,i,o,c,r,b,n));
  Flush(false);
 }
 public void Reply(RunPlan p,CompletionStats stats,DateTimeOffset at){
  if(native)return;
  long? i=stats.Prompt>=0?stats.Prompt:null;
  long? c=stats.Cached>=0&&stats.Cached<=i?stats.Cached:null;
  Append(fallback,new(at,p.Model.Name,p.Engine.ToString(),"仅内置对话与测速",i,stats.Generated>=0?stats.Generated:null,c,1,c.HasValue?i:null,i-c));
  Flush(false);
 }
 void Append(List<UsageEntry> list,UsageEntry item){
  Revision++;
  dirty.Add(DateOnly.FromDateTime(item.At.Date));
  if(list.Count>0){
   var last=list[^1];
   if(last.At.ToUnixTimeSeconds()/60==item.At.ToUnixTimeSeconds()/60&&last.Model==item.Model&&last.Engine==item.Engine&&last.Scope==item.Scope&&
      last.Input.HasValue==item.Input.HasValue&&last.Output.HasValue==item.Output.HasValue&&last.Requests.HasValue==item.Requests.HasValue){
    list[^1]=UsageEntry.Combine([last,item]);return;
   }
  }
  list.Add(item);
 }
 public UsageEntry[] Between(DateTimeOffset start,DateTimeOffset end)=>rows.Concat(fallback).Where(x=>x.At>=start&&x.At<=end).ToArray();
 void Flush(bool force){
  if(dirty.Count==0||!force&&(!writing.IsCompleted||(DateTime.UtcNow-lastWrite).TotalSeconds<8))return;
  lastWrite=DateTime.UtcNow;
  var prior=writing;
  var work=dirty.Where(day=>!protectedDays.Contains(day)).Select(day=>(path:FileName(day),items:rows.Concat(fallback).Where(x=>DateOnly.FromDateTime(x.At.Date)==day).ToArray())).ToArray();
  dirty.Clear();
  writing=Task.Run(async()=>{
   await prior.ConfigureAwait(false);
   foreach(var (path,items) in work)try{
    Directory.CreateDirectory(folder);
    string temp=path+".tmp";
    File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(items));File.Move(temp,path,true);
   }catch(Exception e){warn("用量保存失败 "+e.Message);}
  });
 }
 public void Close(){End();writing.GetAwaiter().GetResult();}
}
