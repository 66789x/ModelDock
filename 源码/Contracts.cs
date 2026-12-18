using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
namespace ModelDock;
internal static class DefaultFolders
{
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModelDock");
    public static string Models => Path.Combine(Root, "models");
    public static string Engines => Path.Combine(Root, "engines");
}

public sealed record ModelPack(string Name,string Path,string Kind,string Family="",string Variant="",string? Vision=null,string? Ple=null,string? Mtp=null,string? Tokenizer=null,long Bytes=0) {
 public override string ToString()=>Name;
}
// Gufo v0.43.x text families. A family match alone cannot certify a quantization.
public static class GufoModels {
 public static bool Supports(string text) {
  var clean=System.Text.RegularExpressions.Regex.Replace(text,"[^A-Za-z0-9]","").ToLowerInvariant();
  return clean.Contains("qwen435b") || clean.Contains("qwen38flashnext") || clean.Contains("qwen3827b")
    || clean.Contains("deepseekv41flash") || clean.Contains("inkling2mini");
 }
 public static bool Supports(ModelPack model) => model.Kind=="llama.cpp" &&
  (Supports(model.Name)||Supports(model.Family)||Supports(model.Path));
}
public sealed record EngineInfo(string Kind,string Version,string Path,string Backend="",string? Note=null) {
 public override string ToString()=>Kind+"   "+Version+(Backend==""?"":" · "+Backend);
}
public sealed record RunPlan(ModelPack Model,EngineInfo Engine, int Port=8080,string Alias="qwen4",int ContextK=256,int Parallel=4,string Vision="dynamic",string KV="int8", string Draft="auto",int Gpu=0,bool Fit=true,string Effort="default",int MaxTokens=4096,double Temperature=0.7,bool FollowCC=false) {
 public string Url=>"http://127.0.0.1:"+Port;
}
public sealed record Slot(int Id,string Stage,int Prompt,int Generated,int Limit,double? Rate=null,double? First=null,string? RequestId=null);
// Per managed engine lifetime, cumulative. Null means unavailable. Prompt includes Cached.
// Evaluated counts inputs actually processed. Never add it to an already inclusive Prompt.
public sealed record UsageTotals(long? Prompt,long? Generated,long? Cached,long? Requests,bool Complete,string Source,string Scope,long? Evaluated=null);
public sealed record Snapshot(string State,bool Ready=false,double? Speed=null,double? Previous=null,int? Running=null,int? Capacity=null,int? Queued=null,double? First=null,double? Prefill=null,Slot[]? Slots=null,double? Load=null,bool AnswerNow=false,UsageTotals? Usage=null);
public interface IEngineHost:IDisposable {
 IReadOnlyList<EngineInfo> Discover(string root);
 int? ReadContextK(string alias,int port);
 event Action<string>? Log;
 bool Alive {get;}
 Task StartAsync(RunPlan plan,string workdir,CancellationToken ct);
 Task<Snapshot> PollAsync(CancellationToken ct);
 Task StopAsync();
}
public interface ILibrary {
 FrameworkElement View {get;}
 FrameworkElement Downloads {get;}
 Task<IReadOnlyList<ModelPack>> ScanAsync(string[] roots,CancellationToken ct);
 void SetRoots(string[] roots);
 event Action<string[]>? RootsChanged;
 event Action? Rescan;
 event Action<ModelPack>? SelectPack;
 int ActiveDownloads {get;}
}
public interface IWorkloads {
 FrameworkElement Chat {get;}
 FrameworkElement Bench {get;}
 void Update(RunPlan? active, Snapshot snapshot);
 bool Busy {get;}
 void Cancel();
 event Action<RunPlan,string>? SavePlan;
 event Action? GoRun;
}
