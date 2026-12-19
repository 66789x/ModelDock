using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
namespace ModelDock;
internal static class DefaultFolders
{
    public static string Root { get; set; } = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
    public static string Models => Path.Combine(Root, "models");
    public static string Engines => Path.Combine(Root, "engines");

    public static bool IsShared(string path)
    {
        if (string.IsNullOrWhiteSpace(path))return false;
        if (path.StartsWith(@"\\") || path.StartsWith("//"))return true;
        try{return Path.GetPathRoot(path) is {Length:>0} drive && new DriveInfo(drive).DriveType==DriveType.Network;}
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException){return false;}
    }

    public static bool MissingOldDefault(string path,string folder)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return false;
        var full=Path.TrimEndingDirectorySeparator(path);
        var drive=Path.GetPathRoot(full)!;
        var legacy=Path.Combine(drive,"AI",folder=="models"?"models":"大模型推理引擎");
        return (full.Equals(legacy,StringComparison.OrdinalIgnoreCase) ||
                full.EndsWith(Path.Combine(@"\AppData\Local\ModelDock",folder),StringComparison.OrdinalIgnoreCase))
               && (IsShared(full) || !Directory.Exists(full));
    }

    // Only paths inside this copy travel with it. Never resolve relative to the launcher's CWD.
    public static string ToStored(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return path;
        var relative=Path.GetRelativePath(Root,path);
        if (Path.IsPathRooted(relative) || relative==".." || relative.StartsWith(@"..\")) return path;
        return relative=="." ? @".\" : @".\"+relative;
    }
    public static string ToLocal(string path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith(@".\",StringComparison.Ordinal)) return path;
        var full=Path.GetFullPath(path,Root);
        if (!ToStored(full).StartsWith(@".\",StringComparison.Ordinal)) throw new InvalidDataException("便携路径超出程序目录。");
        return Path.TrimEndingDirectorySeparator(full);
    }
}

public sealed record ModelPack(string Name,string Path,string Kind,string Family="",string Variant="",string? Vision=null,string? Ple=null,string? Mtp=null,string? Tokenizer=null,long Bytes=0) {
 public int? NativeContext {get;init;}
 public bool? HasEmbeddedVision {get;init;}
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
 [System.Text.Json.Serialization.JsonIgnore] public string? Issue{get;init;}
 [System.Text.Json.Serialization.JsonIgnore] public bool Shared{get;init;}
 public override string ToString()=>(Kind=="Gufo"?"GUFO":Kind)+"   "+Version+(Backend==""?"":" · "+Backend);
}
public sealed record RunPlan(ModelPack Model,EngineInfo Engine, int Port=8080,string Alias="qwen4",int ContextK=128,int Parallel=1,string Vision="dynamic",string KV="int8", string Draft="auto",int Gpu=0,bool Fit=true,string Effort="default",int MaxTokens=32768,double Temperature=0.7,bool FollowCC=false) {
 public string Url=>"http://127.0.0.1:"+Port;
 // Keep the original choices independent of values resolved at launch.
 public int? LocalContextK {get;init;}
 // null = legacy settings, 0 = automatic, positive = user-entered limit.
 public int? OutputOverride {get;init;}
}
public sealed record Slot(int Id,string Stage,int Prompt,int Generated,int Limit,double? Rate=null,double? First=null,string? RequestId=null);
// Per managed engine lifetime, cumulative. Null means unavailable. Prompt includes Cached.
// Evaluated counts inputs actually processed. Never add it to an already inclusive Prompt.
public sealed record UsageTotals(long? Prompt,long? Generated,long? Cached,long? Requests,bool Complete,string Source,string Scope,long? Evaluated=null);
public sealed record Snapshot(string State,bool Ready=false,double? Speed=null,double? Previous=null,int? Running=null,int? Capacity=null,int? Queued=null,double? First=null,double? Prefill=null,Slot[]? Slots=null,double? Load=null,bool AnswerNow=false,UsageTotals? Usage=null){
 public int? ReportedContext {get;init;}
 public bool? ImagesEnabled {get;init;}
}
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
