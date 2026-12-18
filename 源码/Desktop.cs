using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ModelDock;
public partial class Shell {
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int length);
 static void RoundWindow(Window window){
  if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)||window.WindowState!=WindowState.Normal)return;
  var handle=new WindowInteropHelper(window).Handle;
  int round=2;if(handle!=IntPtr.Zero)DwmSetWindowAttribute(handle,33,ref round,sizeof(int));
 }

 readonly List<FileSystemWatcher> watchers=[];
 readonly DispatcherTimer settle=new(){Interval=TimeSpan.FromSeconds(2.5)};
 int scheduled;
 void StopWatching(){
  settle.Stop();settle.Tick-=PathsChanged;
  foreach(var watcher in watchers)watcher.Dispose();
  watchers.Clear();
 }
 async void PathsChanged(object? sender,EventArgs args){
  if(starting||stopping||library.ActiveDownloads>0||waitForIdle||closing||Models.IsDropDownOpen||Engines.IsDropDownOpen||Profiles.IsDropDownOpen)return;
  settle.Stop();
  if(!lifetime.IsCancellationRequested)await Refresh();
 }
 void WatchPaths(){
  StopWatching();
  if(!settings.WatchModels)return;
  settle.Tick+=PathsChanged;
  void Schedule(){
   if(lifetime.IsCancellationRequested||System.Threading.Interlocked.Exchange(ref scheduled,1)!=0)return;
   Dispatcher.InvokeAsync(()=>{
    System.Threading.Interlocked.Exchange(ref scheduled,0);
    if(lifetime.IsCancellationRequested||!settings.WatchModels)return;
    settle.Stop();settle.Start();
   },DispatcherPriority.Background);
  }
  bool Weight(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".gguf" or ".strata" or ".basalt";
  foreach(string source in settings.Roots.Distinct(StringComparer.OrdinalIgnoreCase)){
   FileSystemWatcher? watch=null;
   try{
    bool single=Weight(source)&&!Directory.Exists(source);
    var root=single?Path.GetDirectoryName(source):source;
    if(string.IsNullOrEmpty(root)||!Directory.Exists(root))continue;
    watch=new FileSystemWatcher(root,single?Path.GetFileName(source):"*"){
      IncludeSubdirectories=!single,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite
    };
    void Detect(object o,FileSystemEventArgs e){
     if(Weight(e.FullPath)||e is RenamedEventArgs rename&&Weight(rename.OldFullPath)||
       !single&&e.ChangeType!=WatcherChangeTypes.Changed&&
       (e.ChangeType==WatcherChangeTypes.Deleted&&!Path.HasExtension(e.FullPath)||Directory.Exists(e.FullPath)))Schedule();
    }
    watch.Created+=Detect;watch.Deleted+=Detect;watch.Renamed+=Detect;watch.Changed+=Detect;
    watch.Error+=(_,_)=>Schedule();watch.EnableRaisingEvents=true;
    watchers.Add(watch);
   }catch(Exception ex){watch?.Dispose();Log("自动扫描不可用  "+source+"  "+ex.Message);}
  }
 }
}
