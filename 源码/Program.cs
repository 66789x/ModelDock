using System;
using System.IO;
using System.Windows;
using System.Threading;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
namespace ModelDock;

internal sealed class Settings{
 public string[] Roots{get;set;}=[DefaultFolders.Models];
 public string EngineRoot{get;set;}=DefaultFolders.Engines;
 public Dictionary<string,string> EngineFolders{get;set;}=new();
 public RunPlan? Last{get;set;}
 public List<RunPlan> Recent{get;set;}=[];
 public Dictionary<string,RunPlan> Profiles{get;set;}=new();
 public HashSet<string> Favorites{get;set;}=[];
 public VoiceOptions Voice{get;set;}=new();
 public bool Tray{get;set;}=true;
 public bool IdleUnloadEnabled{get;set;}=true;
 public int IdleUnloadMinutes{get;set;}=IdleWindow.DefaultMinutes;
 public TokenUnit UsageUnit{get;set;}=TokenUnit.Auto;
 public bool WatchModels{get;set;}=true;
 public bool Mini{get;set;}
 public bool Narrow{get;set;}
 public double? X{get;set;}
 public double? Y{get;set;}
 public string? Selected{get;set;}
}
static class Store{
 public static string Root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
 public static string Data=>Path.Combine(Root,"数据");
 public static string Logs=>Path.Combine(Root,"日志");
 public static string Temp=>Path.Combine(Root,"缓存");
 static string Config=>Path.Combine(Data,"设置.json");
 static readonly JsonSerializerOptions Options=new(){WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)};
 public static string? Warning{get;private set;}
 static bool readOnly,useBackup;
 static bool Valid(Settings p){
  static bool Plan(RunPlan? item)=>item is {Engine:{Path:not null,Kind:not null,Version:not null},Model:{Name:not null,Path:not null,Kind:not null,Family:not null,Variant:not null},
     Alias:not null,KV:not null,Effort:not null,Vision:not null,Parallel:>=1 and <=64,ContextK:>0,Port:>=1 and <=65535};
  return p is {Roots:not null,EngineRoot:not null,Recent:not null,Profiles:not null}&&
   p.Roots.All(x=>!string.IsNullOrWhiteSpace(x))&&(p.Last==null||Plan(p.Last))&&p.Recent.All(Plan)&&p.Profiles.Values.All(Plan);
 }
 public static Settings Load(){
  Directory.CreateDirectory(Data);readOnly=useBackup=false;Warning=null;bool failed=false;
  foreach(var path in new[]{Config,Config+".bak"}){
   if(!File.Exists(path))continue;
   try{
    if(JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) is Settings p&&Valid(p)){
     p.EngineFolders=(p.EngineFolders??[]).Where(x=>Path.IsPathFullyQualified(x.Value??"")).ToDictionary(x=>x.Key,x=>x.Value);
     p.Favorites??=[];p.Favorites.IntersectWith(p.Profiles.Keys);p.Voice??=new();
     if(p.IdleUnloadMinutes is <1 or >IdleWindow.MaxMinutes)p.IdleUnloadMinutes=IdleWindow.DefaultMinutes;
     if(!Enum.IsDefined(p.UsageUnit))p.UsageUnit=TokenUnit.Auto;
     if(path!=Config){useBackup=true;Warning="已从备份恢复设置，原配置将单独保留";}
     return p;
    }
   }catch(Exception){}
   failed=true;
  }
  if(failed){readOnly=true;Warning="设置与备份均无法读取，本次使用临时配置，原文件已保留";}
  return new();
 }
 public static void Save(Settings p){
  if(readOnly)return;
  if(!Valid(p))throw new InvalidDataException("配置无效，已保留原文件");
  var tmp=Config+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(p,Options));
  if(File.Exists(Config))File.Replace(tmp,Config,useBackup?Config+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".invalid":Config+".bak");else File.Move(tmp,Config);
  useBackup=false;
 }
 public static void Error(Exception e){
  try{Directory.CreateDirectory(Logs);File.AppendAllText(Path.Combine(Logs,"异常.log"),$"{DateTime.Now:u} {e}\n");}catch{}
 }
}
internal static class Program{
 [STAThread]
 public static int Main(string[] args){
  bool check=false;
#if INTEGRATION_TESTS
  check=args.Length>=2&&args[0]=="--verify";
#endif
  if(check){
   Store.Root=Path.Combine(Path.GetTempPath(),"ModelDockLab",Guid.NewGuid().ToString("N"));
  }else if(!Directory.Exists(Path.Combine(Store.Root,"程序")))Store.Root=Path.Combine(AppContext.BaseDirectory,"独立运行");
  string name=@"Local\ModelDock."+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Store.Root.ToUpperInvariant())))[..16];
  using var gate=new Mutex(true,name,out bool first);using var show=new EventWaitHandle(false,EventResetMode.AutoReset,name+".Show");
  if(!first){show.Set();return 0;}
  try{
   var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
   app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/ModelDock;component/Theme.xaml",UriKind.Relative)});
   var shell=new Shell(check?args:null);app.MainWindow=shell;
   var handler=ThreadPool.RegisterWaitForSingleObject(show,(_,_)=>{if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.InvokeAsync(shell.Restore);},null,Timeout.Infinite,false);
   app.SessionEnding+=(_,_)=>shell.EndSession();
   try{return app.Run(shell);}finally{handler.Unregister(null);}
  }catch(Exception ex){
   Store.Error(ex);if(!check)MessageBox.Show(ex.GetBaseException().Message+"\n日志目录："+Store.Logs,"ModelDock",MessageBoxButton.OK,MessageBoxImage.Error);
   return 1;
  }finally{gate.ReleaseMutex();}
 }
}
