#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Controls;
namespace ModelDock;
public partial class Shell{
 void CheckContextProfiles(RunPlan original){
  object? TagAt(int index)=>((ComboBoxItem)Profiles.Items[index]).Tag;
  if(settings.Profiles.Count!=0||Profiles.Items.Count!=3||
   TagAt(0) is not ContextProfile {ContextK:128,Label:"默认方案 · 128K"}||
   TagAt(1) is not ContextProfile {ContextK:256,Label:"常用方案 · 256K"}||TagAt(2)!=null)
   throw new Exception("built-in profiles");
  var custom=original with{ContextK=64,FollowCC=false,LocalContextK=null,MaxTokens=3333,OutputOverride=3333};
  SetPlan(custom with{FollowCC=true},null);
  if(Profiles.SelectedIndex!=2)throw new Exception("dynamic context marked as a fixed preset");
  Profiles.SelectedIndex=1;
  if(draft!=custom with{ContextK=256}||settings.Selected!=null||Context.SelectedItem as string!="256K")
   throw new Exception("common context profile changed unrelated parameters");
  Profiles.SelectedIndex=0;
  if(draft!=custom with{ContextK=128}||settings.Profiles.Count!=0||settings.Selected!=null||Context.SelectedItem as string!="128K")
   throw new Exception("default profile wrote user data or changed unrelated parameters");
  Context.SelectedIndex=Array.IndexOf(kChoices,256)+1;
  if(Profiles.SelectedIndex!=1)throw new Exception("manual context edit did not update profile");
  Context.SelectedIndex=Array.IndexOf(kChoices,64)+1;
  if(Profiles.SelectedIndex!=2||draft!=custom)throw new Exception("custom context lost");
  const string duplicate="默认方案 · 128K";
  settings.Profiles.Add(duplicate,custom);
  SetPlan(custom,duplicate);
  if(Profiles.SelectedIndex!=3||TagAt(3) as string!=duplicate)throw new Exception("saved profile shadowed by preset");
  Profiles.SelectedIndex=0;
  if(settings.Selected!=null||settings.Profiles[duplicate]!=custom||draft!=custom with{ContextK=128})
   throw new Exception("preset modified same-name user profile");
  Profiles.SelectedIndex=3;
  if(settings.Selected!=duplicate||draft!=custom)throw new Exception("saved profile did not restore");
  settings.Profiles.Remove(duplicate);SetPlan(original,null);
 }
 async Task Verify(string[] args){
  int status=0;
  string dir=Path.GetFullPath(args[1]);Directory.CreateDirectory(dir);
  try{
   Width=1360;Height=860;
   if(args.Contains("--compact")){Width=1030;Height=670;}
   var log=Path.Combine(dir,"checks.txt");
   File.WriteAllText(log,$"{models.Count} models {engines.Count} engines\n"+string.Join("\n",models.Select(x=>x.Name+" "+x.Path))+"\n"+string.Join("\n",engines)+"\n"+draft+"\n");
   if(args.Contains("--idle")){
    var proc=System.Diagnostics.Process.GetCurrentProcess();
    WatchPaths();await Task.Delay(6500);
    var start=proc.TotalProcessorTime;var clock=System.Diagnostics.Stopwatch.StartNew();
    for(int i=0;i<(args.Contains("--minute")?6:30);i++){
     await Task.Delay(10000);proc.Refresh();
     File.AppendAllText(log,$"{clock.Elapsed.TotalSeconds:F1}s cpu={(proc.TotalProcessorTime-start).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100:F3}% WS={proc.WorkingSet64/1048576d:F2} privateBytes={proc.PrivateMemorySize64/1048576d:F2}\n");
    }
    return;
   }
   async Task Shot(FrameworkElement page,string name){
    await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
    await Task.Delay(240);
    page.UpdateLayout();
    var bmp=new RenderTargetBitmap((int)Math.Ceiling(page.ActualWidth),(int)Math.Ceiling(page.ActualHeight),96,96,PixelFormats.Pbgra32);
    bmp.Render(page);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
    using var stream=File.Create(Path.Combine(dir,name+".png"));enc.Save(stream);
   }
   if(args.Contains("--portable")){
    await VerifyPortable(log,Shot);return;
   }
   if(models.Count==0||engines.Count==0||draft==null)throw new Exception(error??"未发现配置");
   if(args.Contains("--idle-live")){
    await VerifyUnload(log,Shot);return;
   }
   if(args.Contains("--usage-units")){
    await CheckUsageUnits(draft,log,Shot);return;
   }
   if(args.Contains("--desktop-ui")){
    await CheckDesktopUi(draft,log,Shot);return;
   }
   if(args.Contains("--checks"))CheckIdle(log);
   if(args.Contains("--live")){
    using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(260));
    var ct=limit.Token;
    void Record(string s)=>File.AppendAllText(log,$"{DateTime.Now:T}  {s}\n");
    var selected=engines.First(e=>e.Kind=="Basalt"&&e.Version==(args.Contains("--legacy")?"0.7.3":"0.8.0"));
    ChooseModel(models.First(m=>m.Kind=="Basalt"),selected);
    SetPlan(draft! with {Port=19887,Parallel=4,ContextK=256,FollowCC=false,Vision="dynamic"},null);
    Record($"Plan {draft}");
    try{
     await StartClick();
     bool captured=false;
     while(!snap.Ready&&active!=null){
      await Task.Delay(200,ct);
      if(!captured&&snap.Load is >0 and <100&&!snap.Ready){
       if(!LoadPanel.IsVisible||LoadBar.IsIndeterminate)throw new Exception("missing load indicator");
       await Shot(Frame,"加载实测");captured=true;
      }
     }
     Record("Progress sample "+captured);
     if(!snap.Ready||active==null)throw new Exception(error??"引擎未就绪");
     Record(snap.ToString());
     var p=active;
     Task<CompletionStats> Send(int index)=>LocalCompletions.StreamAsync(p.Port,p.Alias,[new PromptTurn("user",$"Write a 4000 word article about the history of city planning in country number {index}. Do not stop early.")],"none",640,0,true,null,ct);
     var warm=await Send(0);
     if(args.Contains("--measure")){
      for(int rep=0;rep<2;rep++){
       foreach(var mode in rep==0?new[]{0,1,2}:new[]{2,1,0}){
        poll?.Cancel();
        await ((EngineHost)host).ResetProbe(p);
        if(mode>0){
         poll=new();_=Monitor(poll.Token);
        }
        if(mode==2)ToggleFloat();
        await Task.Delay(1400,ct);
        for(int i=1;i<=4;i++){
         var result=await LocalCompletions.StreamAsync(p.Port,p.Alias,[new PromptTurn("user",$"Topic {i}: Write a long English story about science and engineering, at least 5000 words, continuing until the maximum output.")],"none",384,0,true,null,ct);
         Record($"BENCH {rep} {mode} {i} {result.Generated} {result.GenerateMs:F1} {result.ElapsedMs:F2} {result.Cached}");
        }
        if(floating!=null)ToggleFloat();
       }
      }
      poll=new();_=Monitor(poll.Token);
     }
     var batch=Task.WhenAll(Enumerable.Range(1,5).Select(Send));bool shot=false;int max=0;double peak=0;
     while(!batch.IsCompleted){
      await Task.Delay(250,ct);
      if(snap.Running>max||snap.Speed>peak){
       Record(snap.ToString());max=Math.Max(max,snap.Running??0);peak=Math.Max(peak,snap.Speed??0);
      }
      if(!shot&&snap.Speed>150&&snap.Running==4){shot=true;await Shot(Frame,"运行实测");}
     }
     var done=await batch;
     foreach(var c in done)Record(c.ToString());
     if(peak==0||max<2)throw new Exception("未采集到多路监控读数");
     await Task.Delay(1500,ct);Record(snap.ToString());await Shot(Frame,"完成实测");
     await StartClick();
     while(active!=null)await Task.Delay(300,ct);
     if(host.Alive)throw new Exception("引擎仍在运行");
     if(!args.Contains("--measure")){
      var results=done.Append(warm).ToArray();
      var saved=UsageEntry.Combine(usage.Between(DateTimeOffset.Now.AddMinutes(-10),DateTimeOffset.Now));
      Record("Ledger "+saved);Record($"Responses {results.Sum(x=>x.Prompt)} / {results.Sum(x=>x.Generated)} / {results.Sum(x=>x.Cached)}");
      History.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));await Shot(Frame,"报表实测");
      if(current!=8||saved.Output!=results.Sum(x=>x.Generated)||saved.Requests!=results.Length||saved.Input!=results.Sum(x=>x.Prompt)||saved.Cached!=results.Sum(x=>x.Cached))throw new Exception("报表与实机回包不一致");
     }
     Record("PASS · graceful stop");
    }finally{
     if(active!=null)await Stop();
     File.WriteAllLines(Path.Combine(dir,"engine.log"),logs);
    }
    return;
   }
   if(args.Contains("--voice"))await CheckSpeech(log);
   for(int i=0;i<8;i++){
    Navigate(i);
    await Shot(Frame,i+"-"+pages[i]);
   }
   Navigate(1);library.ShowSearch();await Task.Delay(2400);await Shot(Frame,"在线搜索");
   settingTab=1;Navigate(7);await Shot(Frame,"设置-模型库");
   settingTab=2;Navigate(7);await Shot(Frame,"设置-方案");
   settingTab=3;Navigate(7);await Shot(Frame,"语音输入");
   settings.Voice=settings.Voice with{Cloud=true};Navigate(7);await Shot(Frame,"云端选项");
   settings.Voice=settings.Voice with{Cloud=false};
   if(args.Contains("--updates")){
    Navigate(2);await CheckUpdates();await Shot(Frame,"引擎-云端");
    File.AppendAllText(log,string.Join("\n",online.Select(p=>p.Key+"  "+p.Value.Version))+"\n");
    engineTab="Strata";Navigate(2);await Shot(Frame,"Strata");
    engineTab="Gufo";Navigate(2);await Shot(Frame,"GUFO");
    engineTab="llama.cpp";Navigate(2);await Shot(Frame,"llama");
    if(online.Count!=4)throw new Exception("查询失败 "+string.Join(",",checkErrors));
   }
   Navigate(0);
   var original=draft!;
   if(args.Contains("--checks")){
    CheckLedger(original,log);
    var custom=Directory.CreateDirectory(Path.Combine(Store.Data,"engine-test")).FullName;
    settings.EngineFolders["Strata"]=custom;
    var isolated=await DetectEngines();settings.EngineFolders.Remove("Strata");
    if(!isolated.SequenceEqual(engines.Where(x=>x.Kind!="Strata")))throw new Exception("engine override leaked");
    if(VariantMatches(new("Strata","0.1.0","test-hip-rdna2","HIP"),"strata-q4-lite-0.1.0-windows-x86_64-hip-rdna3.tar.gz"))throw new Exception("HIP cross-match");
    engineTab="Basalt";Navigate(2);
    var other=engines.First(e=>e.Kind=="Basalt"&&e.Path!=original.Engine.Path);
    if(!engineActions[original.Engine].Content.ToString()!.Contains("已应用"))throw new Exception("engine status");
    active=original;snap=new("加载中",Load:36.8);Render();engineActions[other].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(draft?.Engine!=other||active!=original||LoadBar.IsIndeterminate||LoadBar.Value!=36.8)throw new Exception("draft isolation");
    await Shot(Frame,"加载展示");
    Navigate(2);engineActions[original.Engine].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(draft!=original)throw new Exception("restore live engine");
    snap=new("准备模型缓存");Render();if(!LoadBar.IsIndeterminate)throw new Exception("fake progress");active=null;snap=new("未启动");Render();
    History.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));if(current!=8)throw new Exception("report route");
    await Shot(Frame,"报表空白");Navigate(0);
    File.AppendAllText(log,"PASS engine override / HIP variant / applied status / restore / loading / report route\n");
   }
   if(args.Contains("--checks")){
    var blackwell=new Hardware.Info("NVIDIA GeForce RTX 5070 Ti","621.47","test",16,1,64,16,53,0,false,null,null,null,null,88);
    if(PreferredBasalt(blackwell)?.Kind!="Basalt"||PreferredBasalt(blackwell with{Shared=true})!=null||
       PreferredBasalt(blackwell with{Driver="570.1"})!=null||PreferredBasalt(blackwell with{Gpu="NVIDIA RTX 4070"})!=null||
       PreferredBasalt(blackwell,"not installed")!=null)throw new Exception("Basalt device or model guard");
    CheckContextProfiles(original);
    void ClickStar()=>Star.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    var custom=original with{Parallel=1,ContextK=64,FollowCC=false,LocalContextK=null,Vision="off",MaxTokens=4096,OutputOverride=4096};
    SetPlan(custom,null);ClickStar();
    string firstName=settings.Selected??throw new Exception("missing automatic name");
    if(settings.Profiles[firstName]!=custom||!settings.Favorites.Contains(firstName)||Star.Content as string!="★"||
     Profiles.SelectedIndex!=0||Profiles.Items.Count!=4)throw new Exception("one click favorite");
    Edit(plan=>plan with{Parallel=1});
    if(settings.Selected!=firstName)throw new Exception("unchanged edit lost star");
    Store.Save(settings);
    var savedProfile=Store.Load();
    if(!savedProfile.Favorites.Contains(firstName)||savedProfile.Selected!=firstName||savedProfile.Profiles[firstName]!=custom)
     throw new Exception("one click favorite not persisted");
    ClickStar();
    if(settings.Favorites.Count!=0||settings.Profiles.Count!=1)throw new Exception("unstar lost plan");
    Profiles.SelectedIndex=2;ClickStar();
    if(settings.Selected!=firstName||settings.Profiles.Count!=1||settings.Favorites.Count!=1)throw new Exception("unstar / reuse");
    SetPlan(custom,null);ClickStar();
    if(settings.Selected!=firstName||settings.Favorites.Count!=1||settings.Profiles.Count!=1)throw new Exception("repeat star duplicated plan");
    Edit(plan=>plan with{MaxTokens=8192,OutputOverride=8192});
    if(settings.Selected!=null||Star.Content as string!="☆")throw new Exception("change did not detach");
    ClickStar();
    if(settings.Selected==firstName||settings.Profiles.Count!=2||settings.Profiles[firstName]!=custom||
       settings.Profiles[settings.Selected!].MaxTokens!=8192||settings.Favorites.Count!=2)throw new Exception("duplicate name or lost options");
    settings.Favorites.Clear();settings.Profiles.Clear();SetPlan(original,null);
    File.AppendAllText(log,"PASS GPU preference / context profiles / direct star / reselect / persistence / duplicate protection\n");
   }
   settings.Profiles["我的日常 · 4 路"]=original;
   SetPlan(original,"我的日常 · 4 路");ToggleFavorite("我的日常 · 4 路");Toast.Visibility=Visibility.Collapsed;
   ChangeAndRestore();
   void ChangeAndRestore(){
    var other=models.First(m=>m.Kind=="llama.cpp");ChooseModel(other);
    if(settings.Favorites.Count!=1||((ComboBoxItem)Profiles.Items[0]).Tag as string!="我的日常 · 4 路")throw new Exception("global starred list");
    Profiles.SelectedIndex=0;
    if(draft!.Model.Path!=original.Model.Path||Star.Content as string!="★")throw new Exception("favorite selection");
   }
   await Shot(Frame,"收藏方案");File.AppendAllText(log,"PASS global favorites switch\n");
   if(args.Contains("--checks")){
    Store.Save(settings);
    if(!Store.Load().Favorites.Contains("我的日常 · 4 路"))throw new Exception("favorite not persisted");
    Star.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(settings.Favorites.Count!=0||!settings.Profiles.ContainsKey("我的日常 · 4 路"))throw new Exception("unstar changed original");
    Star.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(settings.Favorites.Count!=1)throw new Exception("favorite button");
    Fold.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    Navigate(7);await Shot(Frame,"折叠侧栏");
    var left=SettingsNav.TranslatePoint(new Point(SettingsNav.ActualWidth,SettingsNav.ActualHeight/2),Frame);
    var right=Fold.TranslatePoint(new Point(0,Fold.ActualHeight/2),Frame);
    if(SideColumn.Width.Value!=74||FoldDirection.ScaleX!=1||left.X>right.X||Math.Abs(left.Y-right.Y)>1)throw new Exception("collapsed footer");
    SettingsNav.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(current!=7||!settings.Narrow)throw new Exception("settings / fold overlap");
    Fold.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(FoldDirection.ScaleX!=-1||settings.Narrow)throw new Exception("expand direction");
    File.AppendAllText(log,"PASS collapsed footer hit areas / one row / chevron direction\n");
    foreach(var id in new[]{0,1,2,3,4,5,6,7,0}){
      links[id].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
      if(current!=id)throw new Exception(pages[id]);
    }
    OpenLog.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    Log("filter-marker");logQuery!.Text="filter-marker";UpdateLog(true);
    if(console?.Text.Contains("filter-marker")!=true||console.Text.Contains("ModelDock"))throw new Exception("filter");
    logQuery.Text="";ShowLog();
    foreach(var kind in engineKinds){
     library.ShowEngine(kind);if(library.PreferredEngine!=kind)throw new Exception("engine filter "+kind);
    }
    library.ShowEngine("");
    Navigate(5);
    await Dispatcher.InvokeAsync(()=>Frame.UpdateLayout(),DispatcherPriority.ApplicationIdle);
    System.Windows.Controls.Button? FindButton(DependencyObject obj,string label){
     if(obj is System.Windows.Controls.Button b&&b.Content as string==label)return b;
     for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
      if(FindButton(VisualTreeHelper.GetChild(obj,i),label) is { } child)return child;
     return null;
    }
    var apply=FindButton(Page,"应用到运行页")??throw new Exception("no advice button");
    apply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    if(current!=0||draft!.FollowCC||active!=null||settings.Profiles["我的日常 · 4 路"]!=original)throw new Exception("apply advice");
    SetPlan(original,"我的日常 · 4 路");Toast.Visibility=Visibility.Collapsed;
    File.AppendAllText(log,"PASS saved star / unstar / collapse / 8 pages / logs / 4 engine filters / apply advice\n");
   }
   ShowLog();await Shot(Frame,"日志");ResizeLog(true);await Shot(Frame,"日志-展开");ShowLog();
   if(LogPanel.IsVisible||!SlotsCard.IsVisible)throw new Exception("恢复并发详情失败");
   foreach(var e in engines){var m=models.FirstOrDefault(x=>x.Kind==e.Kind);if(m==null)continue;ChooseModel(m,e);EngineHost.Validate(draft!);}
   ChooseModel(models.First(m=>m.Kind=="Basalt"),engines.First(e=>e.Kind=="Basalt"));
   active=draft;snap=new("正在生成",true,326.8,209.7,3,4,0,.48,15128,[new(0,"回答中",25000,395,262144,118.5,.48),new(1,"思考中",115300,2,262144,106.3,1.26),new(2,"回答中",52000,430,262144,102.8,.72)]);
   RecordSpeed(snap,DateTimeOffset.Now);RefreshChart(true);Render();
   await Shot(Frame,"模拟生成");
   var popup=new Floating(settings,()=>{},()=>{});popup.Update(active,snap,VramLabel.Text,true);popup.Opacity=0;popup.Show();
   await Shot((FrameworkElement)popup.Content,"悬浮");popup.Close();
   active=null;
   if(args.Contains("--checks")){
    var initial=draft!;
    ccValues[(initial.Alias,initial.Port)]=128;
    SetPlan(initial with{FollowCC=true},null);
    if(Context.SelectedItem as string!="跟随 CC Switch · 128K"||draft!.ContextK!=128)throw new Exception("CC Switch label");
    Context.SelectedIndex=Array.IndexOf(kChoices,64)+1;
    if(draft!.FollowCC||draft.ContextK!=64||Context.ToolTip is not string tip||!tip.Contains("固定为 64K"))throw new Exception("CC Switch fixed context");
    SetPlan(initial with {Alias="other-alias",Port=19889,FollowCC=true,ContextK=1024},null);
    await Shot(Frame,"CC Switch-未匹配");
    SetPlan(initial with {Alias="other-alias",Port=19889,FollowCC=true,ContextK=32},null);
    if(draft!.ContextK!=32||Context.SelectedItem as string!="跟随 CC Switch · 暂用 32K")throw new Exception("CC Switch cross profile");
    File.AppendAllText(log,"PASS CC Switch label / fixed length / local fallback\n");
    if(ResolveEngine(initial.Engine with{Path="offline"},engines)!=initial.Engine)throw new Exception("legacy path migration");
    File.AppendAllText(log,"PASS CC isolation + legacy engine resolution\n");
    var broken=Path.Combine(Store.Data,"设置.json");saveTimer.Stop();Store.Save(settings);Store.Save(settings);
    File.WriteAllText(broken,"invalid");
    var restored=Store.Load();Store.Save(restored);
    if(restored.Last?.Port!=19889||!Directory.GetFiles(Store.Data,"*.invalid").Any())throw new Exception("backup not recovered");
    File.WriteAllText(broken,"invalid");File.WriteAllText(broken+".bak","invalid");
    Store.Save(Store.Load());if(File.ReadAllText(broken)!="invalid")throw new Exception("lost original");
    File.AppendAllText(log,"PASS corrupted settings recovery + preservation\n");
    var root=Directory.CreateDirectory(Path.Combine(Store.Data,"watch")).FullName;
    var b=Directory.CreateDirectory(Path.Combine(Store.Data,"file")).FullName;
    var single=Path.Combine(b,"Tiny-2B.Q4_K_M.gguf");
    void WriteTestModel(string path){
     using var data=File.Create(path);data.Write("GGUF\x03\0\0\0"u8);data.SetLength(65536);
    }
    WriteTestModel(single);WriteTestModel(Path.Combine(b,"Other-3B.gguf"));
    settings.Roots=[root,single];library.SetRoots(settings.Roots);WatchPaths();await Refresh();
    if(models.Count!=1||models[0].Path!=single)throw new Exception("single import");
    WriteTestModel(Path.Combine(root,"Tiny-1B.Q4_0.gguf"));await Task.Delay(3600);
    if(models.Count!=2)throw new Exception("watcher missed "+models.Count);
    StopWatching();
    File.AppendAllText(log,"PASS single-file scope + automatic discovery\n");
   }
   File.AppendAllText(log,"OK");
  }catch(Exception e){File.WriteAllText(Path.Combine(dir,"failure.txt"),e.ToString());status=1;}
  finally{closed=true;Application.Current.Shutdown(status);}
 }
}
#endif
