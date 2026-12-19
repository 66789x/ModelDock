using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Shapes;
using Path=System.IO.Path;
using WF=System.Windows.Forms;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell:Window {
 readonly string[]? test;
 readonly Settings settings=Store.Load();
 readonly EngineHost host=new();
 readonly IdleWindow idleWindow=new();
 string? unloadNote;
 readonly Hardware hardware=new();
 Hardware.Info? info;
 Dictionary<string,GufoTuning> gufoFiles=new(StringComparer.OrdinalIgnoreCase);
 GufoTuning? Tuning(RunPlan plan)=>plan.Engine.Kind=="Gufo"?gufoFiles.GetValueOrDefault(plan.Model.Path):null;
 string DecodeLabel(RunPlan plan){
  if(plan.Draft!="auto")return StartupAdvisor.DecodeName(plan.Draft);
  var tune=Tuning(plan);
  return tune?.Supported(plan.Engine)==true?"自动 · "+StartupAdvisor.DecodeName(tune.Recommended):"自动推测";
 }
 readonly LibraryController library;
 readonly IWorkloads workloads;
 readonly CancellationTokenSource lifetime=new();
 readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(3.5)};
 readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromSeconds(.6)};
 readonly DispatcherTimer logTimer=new(){Interval=TimeSpan.FromMilliseconds(400)};
 readonly ConcurrentQueue<string> logs=new();
 readonly List<Button> links=[];
 readonly string[] pages=["运行模型","模型仓库","引擎管理","模型对话","性能对比","硬件监控","下载任务","系统设置"];
 readonly string[] icons=["M5 3L20 12L5 21Z","M12 3 22 8 12 13 2 8Z M2 12l10 5 10-5 M2 16l10 5 10-5","M4 5h16v14H4Z M8 9h8v6H8Z M8 2v3 M16 2v3 M8 19v3 M16 19v3 M1 9h3 M1 15h3 M20 9h3 M20 15h3","M5 3H19Q22 3 22 7V14Q22 17 19 17H11L5 21V17Q2 17 2 14V6Q2 3 5 3Z M7 10H8 M12 10H13 M17 10H18","M2 21H22 M4 18V11H7V18 M11 18V3H14V18 M18 18V8H21V18","M3 4h18v13H3Z M7 21h10 M12 17v4","M12 3v12 M7 10l5 5 5-5 M4 16v5h16v-5","M3 6h5 M12 6h9 M3 12h10 M17 12h4 M3 18h4 M11 18h10 M8 4v4h4V4Z M13 10v4h4v-4Z M7 16v4h4v-4Z"];
 readonly WF.NotifyIcon tray=new();
 int current;
 bool closing,closed,changing,starting,stopping,waitForIdle;
 IReadOnlyList<ModelPack> models=[];
 IReadOnlyList<EngineInfo> engines=[];
 RunPlan? draft,active,pending,knownGood;
 bool RestorePrior(){
  if(knownGood==null)return false;
  var old=models.FirstOrDefault(x=>x.Path==knownGood.Model.Path);
  var version=engines.FirstOrDefault(x=>x.Path==knownGood.Engine.Path&&old!=null&&EngineHost.Compatible(old,x));
  if(old==null||version==null)return false;
  ChooseModel(old,version,knownGood);Notice("已恢复上次成功的配置，点击「开始运行」即可加载");return true;
 }
 Snapshot snap=new("未启动");
 readonly Dictionary<(string alias,int port),int?> ccValues=[];
 readonly Dictionary<(string alias,int port),string> ccNotes=[];
 int ccRevision;
 int? ccK=>draft==null?null:ccValues.GetValueOrDefault((draft.Alias,draft.Port));
 string? error;
 int[] kChoices=[128,256,512,1024,64,32,16,8,4];
 string[] efforts=["default"];
 int[] parallel=[1,2,4,8];
 string[] visions=["off","dynamic","gpu"];
 CancellationTokenSource? poll;
 Floating? floating;
 static readonly string AppVersion="V"+typeof(Shell).Assembly.GetName().Version!.ToString(3);
 public Shell(string[]? check){
  test=check;
  usage=new UsageLedger(Store.Data,Log);
  speeds=new SpeedHistory(Store.Data,Log);
  InitializeComponent();
  SetupSpeedChart();
  // Startup and health checks may take longer than one polling interval.
  var loadTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
  loadTimer.Tick+=(_,_)=>UpdateLoadTime();
  LoadPanel.IsVisibleChanged+=(_,_)=>{
   loadTimer.IsEnabled=LoadPanel.IsVisible;
   if(LoadPanel.IsVisible)UpdateLoadTime();
  };
  TitleVersion.Text=AppVersion;
  Title="ModelDock 模型管理器 "+AppVersion;
  SourceInitialized+=(_,_)=>RoundWindow(this);
  if(check!=null){WindowStartupLocation=WindowStartupLocation.Manual;Left=-30000;Top=-30000;ShowInTaskbar=false;ShowActivated=false;Opacity=0;}
  CopyUrl.MouseRightButtonUp+=(_,_)=>Copy((active??draft)?.Url+"/v1/messages");
  var area=SystemParameters.WorkArea;
  MinWidth=Math.Min(MinWidth,area.Width);MinHeight=Math.Min(MinHeight,area.Height);
  Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);
  SizeChanged+=(_,_)=>FitWindow();
  StateChanged+=(_,_)=>{Maximize.Content=WindowState==WindowState.Maximized?"\uE923":"\uE922";FitWindow();RoundWindow(this);};
  CloseTop.Click+=(_,_)=>{if(settings.Tray)Hide();else Exit();};
  IsVisibleChanged+=(_,_)=>{if(IsVisible&&current==0)RenderTable();};
  Minimize.Click+=(_,_)=>WindowState=WindowState.Minimized;
  Maximize.Click+=(_,_)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
  Closing+=(_,e)=>{if(!closed){e.Cancel=true;Dispatcher.InvokeAsync(Exit);}};
  Closed+=(_,_)=>EndSession();
  library=new LibraryController(Store.Data);
  workloads=new WorkloadController(Store.Data){VoiceInput=ShowVoice,DeviceLabel=()=>info==null?"本机":GpuLabel(info.Gpu)+$"   /   驱动 {info.Driver}"};
  if(test==null)((WorkloadController)workloads).CapabilitiesChanged+=()=>{if(draft!=null)BindCapabilities(draft);};
  ((WorkloadController)workloads).Completed+=(plan,stats)=>{
   if(plan.Engine.Path==active?.Engine.Path&&plan.Model.Path==active.Model.Path&&plan.Port==active.Port){
    idleWindow.Reset();
    var at=DateTimeOffset.Now;
    RecordShortReply(stats,at);
    usage.Reply(plan,stats,at);RefreshUsage();
   }
  };
  library.SetRoots(settings.Roots);
  ((LibraryController)library).TrialReady+=path=>trialPath=path;
  library.GoSearch+=()=>Navigate(1);
  library.SelectPack+=m=>{
   if(library.PreferredEngine is string kind){
    var engine=engines.FirstOrDefault(e=>e.Kind==kind&&EngineHost.Compatible(m,e));
    if(engine==null){
     engineTab=kind;Navigate(2);
     var found=detected.FirstOrDefault(e=>e.Kind==kind);
     Notice(found==null?"需要安装与模型匹配的 "+BrandName(kind):Unavailable(found)??"此模型与已检测到的引擎不匹配");return;
    }
    var prior=settings.Recent.FirstOrDefault(p=>p.Model.Path==m.Path&&p.Engine.Kind==kind);
    ChooseModel(m,ResolveEngine(prior?.Engine,engines)??engine);
   }else ChooseModel(m);
   Navigate(0);
  };
  library.RootsChanged+=s=>{
   settings.Roots=s;scanning?.Cancel();
   PersistNow();WatchPaths();if(current==5)Navigate(5);
  };
  library.Rescan+=async()=>await Refresh();
  workloads.GoRun+=()=>Navigate(0);
  workloads.SavePlan+=SaveBenchmark;
  host.Log+=Log;
  for(int i=0;i<pages.Length;i++){
   int id=i;

   Button b=i==7?SettingsNav:new Button();
   if(i!=7){b.Margin=new(11,0,11,5);b.Height=41;b.At(Navigation);}
   b.SetResourceReference(StyleProperty,"Link"); b.HorizontalContentAlignment=HorizontalAlignment.Left;
   b.Padding=new(13,0,11,0);b.ToolTip=pages[i];b.Click+=(_,_)=>{if(id==2&&current!=2)engineTab=(active??draft)?.Engine.Kind??engineTab;Navigate(id);};links.Add(b);
  }
  MiniStatus.Click+=(_,_)=>Navigate(0);
  Fold.Click+=(_,_)=>{settings.Narrow=!settings.Narrow;ApplySide();Persist();};
  ApplySide();
  EnterChat.Click+=(_,_)=>Navigate(3);History.Click+=(_,_)=>Navigate(8);
  FloatToggle.Click+=(_,_)=>ToggleFloat();
  Advanced.Click+=(_,_)=>AdvancedOptions();SaveAs.Click+=(_,_)=>SaveDraft();
  Star.Click+=(_,_)=>StarCurrent();
  RenamePreset.Click+=(_,_)=>BeginProfileEdit();
  DeletePreset.Click+=(_,_)=>{if(ProfileTarget is string key)RemoveProfile(key,true);};
  UpdatePreset.Click+=(_,_)=>SaveProfileChanges();
  SaveProfileEdit.Click+=(_,_)=>SaveProfileChanges();
  CancelProfileEdit.Click+=(_,_)=>CancelProfileChanges();
  UndoDelete.Click+=(_,_)=>RestoreDeletedProfile();
  ProfileNameBox.PreviewKeyDown+=(_,e)=>{
   if(e.Key==Key.Enter){e.Handled=true;SaveProfileChanges();}
   else if(e.Key==Key.Escape){e.Handled=true;CancelProfileChanges();}
  };
  CopyId.Click+=(_,_)=>Copy((active??draft)?.Alias);CopyUrl.Click+=(_,_)=>Copy((active??draft)?.Url+"/v1");
  OpenLog.Click+=(_,_)=>ShowLog();
  PreviewKeyDown+=(_,e)=>{
   if(current==0&&e.Key==Key.Escape&&LogPanel.Visibility==Visibility.Visible){ShowLog();e.Handled=true;}
   if(current==0&&e.Key==Key.L&&Keyboard.Modifiers==ModifierKeys.Control){ShowLog();e.Handled=true;}
  };
  OpenLog.ToolTip="展开或收起日志  Ctrl + L";
  Start.Click+=async(_,_)=>await StartClick();
  PlanAction.Click+=(_,_)=>PlanClick();
  IdleCheck.Click+=(_,_)=>SetIdleUnload(IdleCheck.IsChecked==true,settings.IdleUnloadMinutes);
  IdleSettings.Click+=(_,_)=>{settingTab=0;Navigate(7);};
  UpdateIdleCheck();
  Concurrency.Set("1","2","4","8");Thinking.Set("默认");
  if(settings.Last==null)ClearSelection();
  Concurrency.Changed+=n=>Edit(p=>p with{Parallel=parallel[n]});
  Thinking.Changed+=n=>Edit(p=>p with{Effort=efforts[n]});
  Vision.Changed+=n=>Edit(p=>p with{Vision=visions[n]});
  Context.SelectionChanged+=(_,_)=>{
   int n=Context.SelectedIndex;
   if(changing||n<0||draft==null)return;
   if(n==0){
    var key=(draft.Alias,draft.Port);
    ccValues.Remove(key);ccNotes.Remove(key);
    SetPlan(draft with{FollowCC=true},ProfileTarget,editing:true);
   }else Edit(p=>TokenBudget.Fixed(p,kChoices[n-1]));
  };
  OutputBudget.Click+=(_,_)=>AdvancedOptions();
  Models.SelectionChanged+=(_,_)=>{if(!changing&&Models.SelectedItem is ModelPack m)ChooseModel(m,editing:editSnapshot!=null);};
  Engines.SelectionChanged+=(_,_)=>{
   if(changing||Engines.SelectedItem is not ComboBoxItem {Tag:EngineInfo e, IsEnabled:true})return;
   if(Models.SelectedItem is ModelPack m)ChooseModel(m,e,editing:editSnapshot!=null);
   else{
    changing=true;Engines.SelectedIndex=-1;changing=false;
    PickEngine(e);
   }
  };
  Profiles.SelectionChanged+=(_,_)=>{if(!changing&&Profiles.SelectedIndex>=0)ChooseProfile(Profiles.SelectedIndex);};
  toastTimer.Tick+=(_,_)=>DismissNotice();
  saveTimer.Tick+=(_,_)=>{saveTimer.Stop();PersistNow();};
  logTimer.Tick+=(_,_)=>UpdateLog();
  Loaded+=async(_,_)=>{
   if(test==null){
    SetupTray();WatchPaths();
    bool save=settings.LayoutVersion==0;
    try{
     if(Environment.ProcessPath is string exe&&Path.GetFileName(exe).Equals("ModelDock.exe",StringComparison.OrdinalIgnoreCase))
      save|=PortableSetup.CreateShortcut(settings,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),exe);
    }catch(Exception e){Log("未能创建桌面快捷方式，"+e.Message);}
    if(save)PersistNow();
   }
   History.IsEnabled=false;
   await Task.Run(()=>{usage.Read(DateTime.Now);speeds.Read(DateTimeOffset.Now);});
   if(closing||closed)return;
   historyReady=History.IsEnabled=true;
   RefreshChart(true);
#if INTEGRATION_TESTS
   if(test?.Contains("--portable")==true)await DeviceLoop(once:true);
   else
#endif
   _=DeviceLoop();
   await Refresh();
   #if INTEGRATION_TESTS
   if(test!=null){await Verify(test);return;}
#endif
   if(settings.Mini&&floating==null)ToggleFloat();
   if(Store.Warning!=null){Log(Store.Warning);Notice(Store.Warning);}
   if(Environment.GetCommandLineArgs().Skip(1).Contains("--library"))Navigate(1);
  };
  Log("已打开 ModelDock。外部服务不会被接管，启动时仅允许本机访问。");
 }
 void FitWindow(){
  Frame.Margin=WindowState==WindowState.Maximized?new Thickness(SystemParameters.WindowResizeBorderThickness.Left+SystemParameters.WindowNonClientFrameThickness.Left):new(0);
  var scale=Math.Clamp(Math.Min((ActualWidth-Frame.Margin.Left*2)/1306,(ActualHeight-40-Frame.Margin.Left*2)/804),.5,1);
  Client.LayoutTransform=scale>=.999?Transform.Identity:new ScaleTransform(scale,scale);
 }
 void ApplySide(){
  bool narrow=settings.Narrow;
  SideColumn.Width=new(narrow?74:182);Brand.Visibility=DevicePanel.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
  SettingsNav.Margin=new(narrow?8:12,0,0,0);
  SettingsNav.Padding=narrow?new(8,4,8,4):new(7,4,7,4);
  Fold.Margin=new(0,0,narrow?3:12,0);
  Fold.Width=narrow?27:36;
  FoldDirection.ScaleX=narrow?1:-1;
  string foldLabel=narrow?"展开侧栏":"收起侧栏";
  Fold.ToolTip=foldLabel;
  System.Windows.Automation.AutomationProperties.SetName(Fold,foldLabel);
  for(int i=0;i<links.Count;i++){
   var b=links[i];var on=i==current||i==0&&current==8;var color=on?Paint("#056D61"):Ink;
   var wrap=new StackPanel{Orientation=Orientation.Horizontal};
   new System.Windows.Shapes.Path{Data=Geometry.Parse(icons[i]),Width=18,Height=17,Stretch=Stretch.Uniform,StrokeThickness=1.55,Stroke=color,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center}.At(wrap);
   if(!narrow){var label=T(pages[i],14,color,on);label.Margin=new(13,0,0,0);label.At(wrap);}
   b.Content=wrap;b.Background=on?Pale:Brushes.Transparent;
  }
  CloseTop.ToolTip=settings.Tray?"隐藏到托盘，保留运行状态":"退出 ModelDock";
 }
 void Navigate(int id){
  current=id;ApplySide();
  if(id==2&&test==null&&install==null&&checking.Count==0&&DateTime.UtcNow>=nextCheck){
   nextCheck=DateTime.UtcNow.AddMinutes(30);_=CheckUpdates(opening:true);
  }
  if(id==0&&LogPanel.Visibility==Visibility.Visible)logTimer.Start();else logTimer.Stop();
  Page.Content=id switch{1=>library.View,2=>EngineView(),3=>workloads.Chat,4=>workloads.Bench,5=>HardwareView(),6=>library.Downloads,7=>SettingsView(),8=>UsageView(),_=>RunPage};
  Render();
 }
 public void Restore(){Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
 void Copy(string? s){
  if(string.IsNullOrWhiteSpace(s))return;
  try{Clipboard.SetText(s);Notice(s.Length>90?"已复制到剪贴板":"已复制  "+s);}catch{Notice("剪贴板正忙，稍后再试");}
 }
 void DismissNotice(){
  toastTimer.Stop();Toast.Visibility=Visibility.Collapsed;
  deletedProfile=null;UndoDelete.Visibility=Visibility.Collapsed;Toast.IsHitTestVisible=false;
 }
 void Notice(string text){
  DismissNotice();ToastText.Text=text;Toast.Visibility=Visibility.Visible;
  if(text.Length>38){Toast.IsHitTestVisible=true;ToastText.ToolTip=text;}
  else ToastText.ToolTip=null;
  toastTimer.Interval=TimeSpan.FromSeconds(3.5);toastTimer.Start();
 }
 bool Confirm(string s)=>MessageBox.Show(this,s,"ModelDock",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
 void Persist(){saveTimer.Stop();saveTimer.Start();}
 void PersistNow(){try{Store.Save(settings);}catch(Exception e){Log(e.Message);Notice("设置未能保存，请检查目录权限");}}
 public void EndSession(){
  if(lifetime.IsCancellationRequested)return;
  StopWatching();logTimer.Stop();saveTimer.Stop();lifetime.Cancel();poll?.Cancel();workloads.Cancel();ReleaseTray();(library as IDisposable)?.Dispose();
  chartTimer.Stop();if(historyReady)speeds.Close();
  usage.Close();floating?.Close();host.Dispose();hardware.Dispose();
 }
 async void Exit(){
  if(closed||closing)return;
  if(stopping){Notice("正在回收引擎，请稍后退出");return;}
  if(active!=null||voiceDownload!=null||install!=null||library.ActiveDownloads>0||workloads.Busy||((WorkloadController)workloads).HasConversation||((WorkloadController)workloads).HasDraft){
   bool hidden=!IsVisible;
   if(hidden||WindowState==WindowState.Minimized)Restore();
   if(!Confirm("退出会停止本程序启动的推理、暂停下载，并结束本次对话，未保存的聊天内容和草稿将丢失。确定退出？")){
    if(hidden)Hide();
    return;
   }
  }
  closing=true;
  if(install!=null){
   var waiting=installedJob?.Task;install.Cancel();
   if(waiting!=null)await waiting;
  }
  if(active!=null)await Stop();
  PersistNow();closed=true;Close();
 }
 async Task DeviceLoop(bool once=false){
  while(!lifetime.IsCancellationRequested)try{
   if(IsVisible&&WindowState!=WindowState.Minimized||floating?.IsVisible==true||info==null){
    var gpu=(active??draft)?.Gpu??0;
    bool changed=info==null||info.Index!=gpu;
    var reading=await Task.Run(()=>hardware.Read(gpu));
    if(lifetime.IsCancellationRequested)return;
    if(gpu!=((active??draft)?.Gpu??0))continue;
    info=reading;
    if(changed)library.SetDevice(info.Gpu,info.Ram,info.SeparateVram);
    RefreshUsage();UpdateDeviceMeters(info);
    if(current==5){if(changed)Navigate(5);else RefreshHardware();}
   }
   if(once)return;
   await Task.Delay(current==5||info?.CpuLoad==null&&IsVisible?1400:active==null?4000:1800,lifetime.Token);
  }catch(OperationCanceledException){return;}catch(Exception ex){Log(ex.Message);return;}
 }

 bool rescan;
 Task refreshTask=Task.CompletedTask;
 bool scan=>!refreshTask.IsCompleted;
 CancellationTokenSource? scanning;
 string? trialPath;
 Task Refresh(){
  if(scan)rescan=true;
  else refreshTask=RefreshLoop();
  return refreshTask;
 }
 async Task RefreshLoop(){
  await Task.Yield();
  do{
   rescan=false;
   if(closing||lifetime.IsCancellationRequested)return;
   using var job=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
   scanning=job;
   try{await RefreshOnce(job.Token);}
   catch(OperationCanceledException)when(job.IsCancellationRequested){}
   catch(Exception e){Failure(e);}
   finally{scanning=null;changing=false;}
  }while(rescan);
 }
 async Task RefreshOnce(CancellationToken ct){
   var roots=settings.Roots;
   if(settings.WatchModels&&test==null&&(watchers.Count!=roots.Length||watchers.Any(w=>!w.EnableRaisingEvents)))WatchPaths();
   var lookup=DetectEngines();
   var list=await library.ScanAsync(roots,ct);
   var foundEngines=await lookup;
   var recommendations=foundEngines.Any(e=>e.Kind=="Gufo"&&e.Issue==null)
    ?await Task.Run(()=>GufoTuning.Scan(list,ct),ct):null;
   ct.ThrowIfCancellationRequested();
   if(closing||rescan||roots!=settings.Roots)return;
   gufoFiles=recommendations??new(StringComparer.OrdinalIgnoreCase);
   UpdateDiscoveredEngines(foundEngines);
   models=list;
   var saved=draft??settings.Last;
   var selected=(Models.SelectedItem as ModelPack)?.Path??saved?.Model.Path;
   var pick=models.FirstOrDefault(m=>m.Path.Equals(selected,StringComparison.OrdinalIgnoreCase));
   changing=true;Models.ItemsSource=models;changing=false;
   // Discovering a package is not consent to apply it. Restore only a real, matching
   // selection, or a model the user explicitly selected before installing its engine.
   if(pick!=null&&draft!=null&&draft.Model==pick&&engines.Contains(draft.Engine)){
    changing=true;Models.SelectedItem=pick;
    BindEngines(pick,draft.Engine);changing=false;
    Render();
    if(draft.FollowCC)await RefreshCc(draft);
   }else if(pick!=null&&(saved==null||engines.Any(e=>e.Path.Equals(saved.Engine.Path,StringComparison.OrdinalIgnoreCase)
        && EngineHost.Compatible(pick,e)))){
    ChooseModel(pick,null,saved,ProfileTarget??settings.Selected,editing:modifiedProfile!=null||editSnapshot!=null);
   }else ClearSelection();
   Log($"识别到 {list.Count} 套模型包、{engines.Count} 个引擎版本。");
   if(current is 2 or 5)Navigate(current);
   if(trialPath!=null&&!rescan){
    string prefix=Path.GetFullPath(trialPath).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
    trialPath=null;
    var found=models.Where(x=>x.Path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToList();
    if(found.Count==1&&active==null&&!starting&&!stopping&&!closing&&engines.Any(e=>EngineHost.Compatible(found[0],e))&&!ExternalEngine()){
     ChooseModel(found[0]);Navigate(0);
     if(draft!=null)await Launch(draft);
    }else Notice("已下载，因服务忙碌或未能确定兼容组合，已跳过试运行。");
   }
 }
 void ClearSelection(ModelPack? selected=null){
  changing=true;
  bool stale=settings.Last!=null||settings.Selected!=null;
  draft=null;settings.Last=null;settings.Selected=null;modifiedProfile=null;editSnapshot=null;
  if(waitForIdle){pending=null;waitForIdle=false;Notice("切换所需的文件已移出索引，已取消切换");}
  Models.SelectedItem=selected;Models.ToolTip=selected?.Path;
  BindEngines(selected,null);BindProfiles(null,null);
  Context.ItemsSource=null;Context.ToolTip=null;Vision.ToolTip=null;
  ccRevision++;
  System.Windows.Automation.AutomationProperties.SetHelpText(Context,"");
  Vision.IsEnabled=false;Vision.Index=Concurrency.Index=Thinking.Index=-1;
  changing=false;
  if(stale)Persist();
  Render();
 }
 static bool ExternalEngine(){
  foreach(var name in new[]{"basalt","llama-server","strata","strata-q4-lite","gufo"}){
   var procs=Process.GetProcessesByName(name);
   foreach(var proc in procs)proc.Dispose();
   if(procs.Length>0)return true;
  }
  return false;
 }
 static EngineInfo? ResolveEngine(EngineInfo? old,IEnumerable<EngineInfo> options){
  if(old==null)return null;
  return options.FirstOrDefault(x=>x.Kind==old.Kind&&x.Path.Equals(old.Path,StringComparison.OrdinalIgnoreCase))
    ??options.FirstOrDefault(x=>x.Kind==old.Kind&&x.Version==old.Version&&x.Backend==old.Backend);
 }
 void ChooseModel(ModelPack m,EngineInfo? preferred=null,RunPlan? saved=null,string? title=null,bool editing=false){
  var matches=engines.Where(e=>EngineHost.Compatible(m,e)).ToArray();
  var last=saved??settings.Recent.FirstOrDefault(p=>p.Model.Path==m.Path&&(preferred==null||p.Engine.Path==preferred.Path));
  var pick=preferred??ResolveEngine(last?.Engine,matches)??
   (info?.Shared==true&&EngineHost.GufoHardwareIssue()==null?matches.FirstOrDefault(e=>e.Kind=="Gufo"):null)??matches.FirstOrDefault(e=>e.Kind==m.Kind)??matches.FirstOrDefault();
  if(editing&&pick==null&&draft!=null){
   changing=true;Models.SelectedItem=draft.Model;changing=false;
   Notice("该模型尚无匹配引擎，已保留正在修改的方案");return;
  }
  changing=true;
  Models.SelectedItem=m;BindEngines(m,pick);
  Models.ToolTip=m.Path;
  changing=false;
  if(pick==null){ClearSelection(m);return;}
  bool ba=m.Kind=="Basalt", q=m.Family.Contains("qwen4",StringComparison.OrdinalIgnoreCase);
  string id=q?"qwen4":System.Text.RegularExpressions.Regex.Replace(m.Family,"[^a-zA-Z0-9._-]+","-").Trim('-');
  if(id.Length==0)id="local";
  var context=draft?.Model.Path==m.Path?FixedProfile(draft)?.ContextK:null;
  var fallback=new RunPlan(m,pick,Alias:id[..Math.Min(100,id.Length)],ContextK:TokenBudget.NativeDefault(m,context??initialContext),
   Vision:ba?"dynamic":m.Vision!=null?pick.Backend=="CPU"?"cpu":"gpu":"off",Fit:pick.Kind is "Basalt" or "Strata",
   Temperature:q&&pick.Kind is "Basalt" or "Strata"?1.0:0.7){OutputOverride=0};
  if(StartupAdvisor.PreferNvfp4(fallback,info))fallback=fallback with{KV="nvfp4"};
  if(pick.Kind=="Gufo")fallback=fallback with{KV="auto",Gpu=0,Fit=false,Vision=m.Vision==null?"off":"dynamic"};
  var plan=last?.Engine.Kind==pick.Kind?last:(draft?.Model.Path==m.Path&&draft.Engine.Kind==pick.Kind?draft:fallback);
  if(saved!=null&&(saved.Engine.Version!=pick.Version||saved.Engine.Backend!=pick.Backend))Notice("原版本未找到，已选相容版本，请在启动前确认");
  SetPlan(plan with{Model=m,Engine=pick},editing?ProfileTarget:title,editing);
 }
 void SetPlan(RunPlan p,string? title,bool editing=false,bool refreshCc=true){
  changing=true;
  if(p.Engine.Kind=="Gufo")p=p with{KV="auto",Gpu=0,Fit=false};
  if(p.Engine.Kind=="llama.cpp")p=p with{Fit=false};
  var formats=ModelCapabilities.CacheFormats(p);
  if(!formats.Contains(p.KV))p=p with{KV=formats[0]};
  p=p with{Vision=ModelCapabilities.NormalizeVision(p,p.Vision),Effort=ModelCapabilities.NormalizeEffort(p,p.Effort,ReportedCapabilities(p))};
  BindCapabilities(p);
  int? match=ccValues.GetValueOrDefault((p.Alias,p.Port));
  p=TokenBudget.Resolve(p,match);
  BindContext(p,match);
  parallel=p.Parallel is 1 or 2 or 4 or 8?[1,2,4,8]:[1,2,4,p.Parallel];
  Concurrency.Set(parallel.Select(i=>i.ToString()).ToArray());Concurrency.Index=Array.IndexOf(parallel,p.Parallel);
  BindProfiles(p,title);
  changing=false;
  CommitDraft(p,title,editing);
  if(p.FollowCC&&refreshCc)_=RefreshCc(p);
 }
 async Task RefreshCc(RunPlan plan){
  if(test!=null||closing)return;
  int revision=++ccRevision;
  var key=(plan.Alias,plan.Port);
  var result=await Task.Run(()=>CcSwitchContext.Read(key.Alias,key.Port));
  if(revision!=ccRevision||closing||draft is not {FollowCC:true} current||(current.Alias,current.Port)!=key)return;
  ccValues[key]=result.ContextK;ccNotes[key]=result.Note;Log(result.Note);
  SetPlan(current,ProfileTarget,editing:true,refreshCc:false);
 }
 void BindContext(RunPlan plan,int? match){
  int local=TokenBudget.Local(plan);
  if(!kChoices.Contains(local))kChoices=kChoices.Append(local).ToArray();
  string label=!plan.FollowCC?"跟随 CC Switch":match is int k?$"跟随 CC Switch · {k}K":$"跟随 CC Switch · 暂用 {local}K";
  Context.FontSize=plan.FollowCC&&match==null?12:13;
  Context.ItemsSource=new[]{label}.Concat(kChoices.Select(k=>k+"K")).ToArray();
  Context.SelectedIndex=plan.FollowCC?0:Array.IndexOf(kChoices,plan.ContextK)+1;
  string hint=plan.FollowCC
   ? ccNotes.GetValueOrDefault((plan.Alias,plan.Port),"选择时和启动前读取 CC Switch 的 DeepSeek Harness 配置。")+
     $"\n按本机端口 {plan.Port} 和模型 ID {plan.Alias} 匹配。无唯一有效值时回退本地 {local}K。\n先选固定长度再选跟随可更改备用值。外部客户端单独配置输出。"
   : $"当前固定为 {plan.ContextK}K，不读取 CC Switch。外部客户端的窗口应与这里一致。\n选择「跟随 CC Switch」后按端口和模型 ID 读取 DeepSeek Harness，找不到时用 {local}K。";
  if(plan.Model.NativeContext is int native&&native<plan.ContextK*1024)
   hint+=$"\n所选长度超过模型标注的 {TokenBudget.Size(native)}，需要引擎支持扩展上下文。";
  Context.ToolTip=hint;
  System.Windows.Automation.AutomationProperties.SetHelpText(Context,hint);
 }
 void Edit(Func<RunPlan,RunPlan> change){
  if(draft==null||changing)return;
  var next=change(draft);
  if(next==draft)return;
  var target=ProfileTarget;
  changing=true;SelectProfile(next,target);
  if(next.FollowCC!=draft.FollowCC||next.ContextK!=draft.ContextK)BindContext(next,ccK);
  changing=false;
  CommitDraft(next,target,editing:true);
 }
 void CommitDraft(RunPlan p,string? title,bool editing){
  error=null;
  if(draft!=p)unloadNote=null;
  draft=p;
  if(!editing)editSnapshot=null;
  modifiedProfile=editing&&title!=null&&settings.Profiles.TryGetValue(title,out var saved)&&!SameProfile(p,saved)?title:null;
  settings.Last=p;settings.Selected=modifiedProfile==null?title:null;
  settings.Recent.RemoveAll(x=>x.Model.Path==p.Model.Path&&x.Engine.Path==p.Engine.Path);
  settings.Recent.Insert(0,p);
  if(settings.Recent.Count>128)settings.Recent.RemoveAt(128);
  if(active!=null&&active.Model.Path==p.Model.Path&&active.Engine==p.Engine&&active.Engine.Kind!="Gufo"){
   var next=active with{Effort=ModelCapabilities.ServerEffort(active)?active.Effort:p.Effort,Temperature=p.Temperature};
   if(active.ContextK==p.ContextK)next=next with{MaxTokens=p.MaxTokens,OutputOverride=p.OutputOverride};
   active=next;
  }
  if(waitForIdle&&pending!=null&&pending!=p){pending=null;waitForIdle=false;Notice("参数已调整，原切换任务已取消");}
  Persist();Render();
 }
 void UseProfile(string name){
  if(!settings.Profiles.TryGetValue(name,out var p))return;
  var m=models.FirstOrDefault(x=>x.Path.Equals(p.Model.Path,StringComparison.OrdinalIgnoreCase));
  var e=ResolveEngine(p.Engine,engines);
  if(p.Engine.Kind=="Gufo"&&gufoHardwareIssue is string message){RebindProfiles();Notice(message);return;}
  if(m==null||e==null||!EngineHost.Compatible(m,e)){RebindProfiles();Notice("方案引用的模型或引擎未找到，请检查目录");return;}
  ChooseModel(m,e,p,name);
 }
 void SaveBenchmark(RunPlan plan,string name){
  var m=models.FirstOrDefault(x=>x.Path.Equals(plan.Model.Path,StringComparison.OrdinalIgnoreCase));
  var candidates=engines.Where(x=>x.Kind==plan.Engine.Kind&&x.Version==plan.Engine.Version&&m!=null&&EngineHost.Compatible(m,x)&&
    (string.IsNullOrEmpty(plan.Engine.Backend)||plan.Engine.Backend.Equals(x.Backend,StringComparison.OrdinalIgnoreCase))).ToArray();
  if(candidates.Length>1){Notice("同一版本有多个后端或副本，请在运行页确认引擎后另存为方案");return;}
  var e=candidates.FirstOrDefault();
  if(m==null||e==null){Notice("找不到测试所用的模型或引擎版本，请先导入");return;}
  SavePreset(plan with{Model=m,Engine=e},name,false);
 }
 void SaveDraft(){if(draft!=null)SavePreset(draft,NewProfileName(draft),true);}
 void SavePreset(RunPlan p,string suggested,bool select){
  var field=new TextBox{Text=suggested,MaxLength=60};
  if(!Ask("保存运行方案",[( "方案名称",field)],"保存",()=>!string.IsNullOrWhiteSpace(field.Text)))return;
  string name=field.Text.Trim();
  if(settings.Profiles.ContainsKey(name)&&!Confirm("覆盖已有的同名方案？"))return;
  settings.Profiles[name]=p;
  if(select)SetPlan(p,name);
  else if(draft!=null)SetPlan(draft,settings.Selected==name&&!SameProfile(draft,p)?null:settings.Selected);
  Persist();Notice("方案已保存");
 }
 static bool Same(RunPlan? p,RunPlan? q){
  if(p==null||q==null)return false;
  var launch=p with{FollowCC=q.FollowCC,LocalContextK=q.LocalContextK,OutputOverride=q.OutputOverride};
  if(p.Engine.Kind!="Gufo")launch=launch with{MaxTokens=q.MaxTokens,Temperature=q.Temperature};
  if(!ModelCapabilities.ServerEffort(p))launch=launch with{Effort=q.Effort};
  return launch==q;
 }
 void Log(string text){
  if(string.IsNullOrWhiteSpace(text))return;
  logs.Enqueue(DateTime.Now.ToString("HH:mm:ss  ")+(text.Length>2048?text[..2048]+"…":text));
  if(logs.Count>1200)while(logs.Count>1100)logs.TryDequeue(out _);
  Interlocked.Increment(ref logVersion);
 }
 void Failure(Exception e){
  error=e.GetBaseException().Message;Log(error);Notice(error);Render();
 }
 async Task StartClick(){
  if(stopping||closing||checkingStop)return;
  if(active==null){
   if(draft==null){Navigate(Models.SelectedItem==null?1:2);return;}
   if(ExternalEngine()&&!Confirm("检测到其他推理引擎。继续加载可能与原服务争用显存。仍然启动吗？"))return;
   await Launch(draft);return;
  }
  if(starting||!everReady){await Stop();return;}
  var session=poll;
  checkingStop=true;Render();
  try{
   var final=await ReadForStop(lifetime.Token);
   if(stopping||closing||poll!=session||active==null)return;
   if(!IdleWindow.IsIdle(final,workloads.Busy)){
    string warning=final.Running>0||final.Queued>0||workloads.Busy
     ?"立即停止会中断当前请求和排队任务。确定停止？":"无法确认引擎是否空闲。仍要立即停止吗？";
    if(!Confirm(warning)||poll!=session||closing)return;
   }
   await Stop(observed:final);
  }finally{checkingStop=false;Render();}
 }
 bool checkingStop;
 void PlanClick(){
  if(stopping||closing||checkingStop)return;
  if(waitForIdle){waitForIdle=false;pending=null;Render();return;}
  if(active==null){
   if(error==null&&draft!=null){Navigate(5);return;}
   if(error==null||!RestorePrior())Navigate(1);return;
  }
  if(!everReady){ShowLog();return;}
  if(draft is not RunPlan next||Same(active,next))return;
  try{
   if(next.Engine.Kind=="Basalt"&&info?.Shared==true){Notice("共享内存设备请选择兼容的 Strata 或 GGUF 模型包，当前服务继续运行");return;}
   EngineHost.Validate(next);
   if(next.Port!=active.Port&&System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==next.Port))
    throw new InvalidOperationException($"端口 {next.Port} 已被占用，原服务继续运行。");
  }catch(Exception e){Failure(e);return;}
  pending=next;waitForIdle=true;idleWindow.Reset();Render();
 }
 async Task Launch(RunPlan p){
  if(closing||active!=null||starting||stopping)return;
  if(p.Engine.Kind=="Basalt"&&info?.Shared==true){Notice("当前设备使用共享显存，请选择兼容的 Strata 或 GGUF 模型包");return;}
  idleWindow.Reset();unloadNote=null;
  usage.Begin();loadingClock.Restart();everReady=false;
  error=null;starting=true;lastLiveRate=null;snap=new("启动中");active=p;Render();
  poll=new CancellationTokenSource();var ct=poll.Token;
  try{
   if(p.FollowCC){
    ++ccRevision;
    var result=await Task.Run(()=>CcSwitchContext.Read(p.Alias,p.Port),ct);
    ct.ThrowIfCancellationRequested();
    ccValues[(p.Alias,p.Port)]=result.ContextK;ccNotes[(p.Alias,p.Port)]=result.Note;Log(result.Note);
    p=TokenBudget.Resolve(p,result.ContextK);active=p;
    if(result.ContextK==null)Notice($"CC Switch 未匹配，已回退本地 {p.ContextK}K");
    if(draft?.FollowCC==true&&p.Alias==draft.Alias&&p.Port==draft.Port)SetPlan(draft,ProfileTarget,editing:true,refreshCc:false);
   }
   Log($"每路上下文 {p.ContextK}K，内置对话输出上限 {p.MaxTokens}，含思考和正文。"+(p.FollowCC?$"CC Switch 备用长度 {TokenBudget.Local(p)}K。":"固定长度。"));
   await Task.Run(()=>host.StartAsync(p,Store.Temp,ct),ct);
   ct.ThrowIfCancellationRequested();
   if(poll==null||poll.Token!=ct)return;
   starting=false;
   Render();_=Monitor(ct);
  }catch(Exception ex){
   if(poll==null||poll.Token!=ct)return;
   starting=false;
   if(ct.IsCancellationRequested)return;
   usage.End();active=null;snap=new("启动失败");poll?.Dispose();poll=null;
   if(!closing)Failure(ex);
  }
 }
 async Task<Snapshot> ReadForStop(CancellationToken ct){
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
  limit.CancelAfter(TimeSpan.FromSeconds(3));
  try{return await Task.Run(()=>host.PollFreshAsync(limit.Token),limit.Token);}
  catch(Exception ex){Log("停止前复核失败，"+ex.Message);return new("监控暂不可用");}
 }
 async Task Monitor(CancellationToken ct){
  int idle=0;
  try{
   while(!ct.IsCancellationRequested&&!closed){
    Snapshot fresh;
    try{fresh=await Task.Run(()=>host.PollAsync(ct),ct);}
    catch(Exception e) when(!ct.IsCancellationRequested){Log(e.Message);fresh=new("监控暂不可用");}
    ct.ThrowIfCancellationRequested();
    if(!host.Alive){
     usage.End();speeds.Flush();RefreshChart(true);active=null;waitForIdle=false;pending=null;poll?.Dispose();poll=null;
     snap=new("已退出");error="引擎意外退出，请打开运行日志检查原因。";Log(error);Render();return;
    }
    snap=fresh;
    var at=DateTimeOffset.Now;
    if(active!=null)usage.Observe(active,fresh.Usage,at);
    if(fresh.Ready){knownGood=active;everReady=true;}
    RecordSpeed(fresh,at);RefreshChart();
    bool expired=ObserveIdle(fresh);
    Render();
    idle=waitForIdle&&IdleWindow.IsIdle(fresh,workloads.Busy)?idle+1:0;
    if(!checkingStop&&!closing&&(expired||idle>=2)){
     var next=pending;
     var final=await ReadForStop(ct);
     ct.ThrowIfCancellationRequested();
     if(closing||stopping||active==null)return;
     if(!checkingStop&&IdleWindow.IsIdle(final,workloads.Busy)){
      if(!expired&&waitForIdle&&pending==next&&next!=null){await Stop(next,final);return;}
      if(expired&&!waitForIdle&&ObserveIdle(final)){
       unloadNote=$"已连续空闲 {IdleWindow.Duration(settings.IdleUnloadMinutes)}，模型已自动卸载。";
       Log(unloadNote);
       await Stop(observed:final);return;
      }
     }else idleWindow.Reset();
     idle=0;
    }
    bool backgroundIdle=(!IsVisible||WindowState==WindowState.Minimized)&&floating==null&&!waitForIdle&&
        snap.Ready&&snap.Running==0&&(snap.Speed is null or 0)&&!workloads.Busy;
    await Task.Delay(backgroundIdle?2000:snap.Ready?980:600,ct);
   }
  }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
  catch(Exception ex){Failure(ex);}
 }
 bool ObserveIdle(Snapshot s)=>idleWindow.Observe(s,workloads.Busy,
  settings.IdleUnloadEnabled&&!waitForIdle&&!starting&&!stopping&&!closing,settings.IdleUnloadMinutes,Environment.TickCount64);
 async Task Stop(RunPlan? next=null,Snapshot? observed=null){
  if(stopping)return;
  stopping=true;pending=null;waitForIdle=false;idleWindow.Reset();
  bool sample=everReady&&host.Alive;
  poll?.Cancel();workloads.Cancel();snap=new("正在停止");Render();
  if(sample&&active!=null)try{
   using var limit=new CancellationTokenSource(800);
   var fresh=observed??await Task.Run(()=>host.PollAsync(limit.Token));
   usage.Observe(active,fresh.Usage,DateTimeOffset.Now);
  }catch(Exception ex){Log("结束前计量不可用  "+ex.Message);}
  try{await Task.Run(host.StopAsync);}
  catch(Exception e){Failure(e);next=null;}
  finally{usage.End();speeds.Flush();RefreshChart(true);starting=false;stopping=false;active=null;poll?.Dispose();poll=null;snap=new("已停止");Render();}
  if(next!=null&&!closing)await Launch(next);
 }

 readonly List<(TextBlock name,TextBlock stage,Ellipse dot,Meter meter,TextBlock use,TextBlock first,TextBlock rate)> slotViews=[];
 static Grid SlotGrid()=>Columns(-.65,-1.07,-2.13,-.94,-1.32);
 void RenderTable(){
  if(TableHead.Children.Count==0){
   var head=SlotGrid().At(TableHead);
   int j=0;foreach(string s in new[]{"槽位","阶段","上下文用量","首 token","单路均速"}){
    var tb=T(s,12,Muted).At(head,j);if(j>=3)tb.HorizontalAlignment=HorizontalAlignment.Right;j++;
   }
  }
  int n=Math.Clamp(snap.Capacity??active?.Parallel??draft?.Parallel??0,0,64);
  if(slotViews.Count!=n){
   Table.Children.Clear();slotViews.Clear();
   for(int i=0;i<n;i++){
    var row=new Border{BorderBrush=Ui.Line,BorderThickness=new(0,1,0,0),Height=33}.At(Table);
    var grid=SlotGrid();row.Child=grid;
    var name=T((i+1).ToString("00"),13,Gray,true).At(grid);
    var stack=new StackPanel{Orientation=Orientation.Horizontal}.At(grid,1);
    var dot=new Ellipse{Width=7,Height=7,Margin=new(1,0,8,0)}.At(stack);
    var stage=T("",13,Muted,true).At(stack);
    var useGrid=Columns(-.8,-1.45).At(grid,2);
    var meter=new Meter{Height=5,Margin=new(0,0,10,0)}.At(useGrid);
    var use=T("",13,Gray).At(useGrid,1);
    var first=T("",13,Gray).At(grid,3);first.HorizontalAlignment=HorizontalAlignment.Right;
    var rate=T("",13,Ink,true).At(grid,4);rate.HorizontalAlignment=HorizontalAlignment.Right;
    slotViews.Add((name,stage,dot,meter,use,first,rate));
   }
  }
  for(int i=0;i<n;i++){
   var v=slotViews[i];var slot=snap.Slots?.FirstOrDefault(s=>s.Id==i);
   bool unknown=snap.Ready&&slot==null&&(snap.Running==null||snap.Running>(snap.Slots?.Length??0));
   var color=slot==null?Muted:slot.Stage.Contains("思考")?Blue:Accent;
   v.dot.Fill=slot==null?Brushes.Silver:color;v.stage.Text=slot?.Stage??(!snap.Ready||unknown?"—":"空闲");v.stage.Foreground=color;
   v.meter.Color=color;v.meter.Set(slot!=null&&slot.Limit>0?(slot.Prompt+slot.Generated)/(double)slot.Limit:0);
   int tokens=slot==null?0:slot.Prompt+slot.Generated;
   string actual=tokens<1024?tokens.ToString():$"{tokens/1024d:0.#}K";
   v.use.Text=slot!=null&&slot.Limit>0?$"{actual} / {slot.Limit/1024d:0.#}K":"—";
   v.use.ToolTip=slot==null?null:$"输入 {slot.Prompt:N0}，已生成 {slot.Generated:N0}";
   v.first.Text=slot?.First is double tt?$"{tt:0.00} s":"—";v.rate.Text=Rate(slot?.Rate);
  }
 }
 readonly Stopwatch loadingClock=new();
 bool everReady;
 bool LoadingModel=>active!=null&&!stopping&&!snap.Ready&&!everReady;
 double? StageProgress=>LoadingModel&&snap.Load is >=0 and <=100?snap.Load:null;
 void UpdateLoadTime(){
  var elapsed=loadingClock.Elapsed;
  LoadTime.Text=$"已用 {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
 }
 void RenderLoading(){
  // Loading replaces only the metrics that don't exist yet. Keep the chart
  // and the report controls visible at the same position throughout startup.
  bool loading=LoadingModel;
  GenerationMetrics.Visibility=loading?Visibility.Collapsed:Visibility.Visible;
  LoadPanel.Visibility=loading?Visibility.Visible:Visibility.Collapsed;
  var percent=StageProgress;
  LoadBar.IsIndeterminate=loading&&!percent.HasValue;
  LoadBar.Value=percent??0;
  if(!loading)return;
  var p=active!;
  LoadStage.Text=snap.State;
  LoadStage.ToolTip=snap.State;
  LoadPercent.Text=percent.HasValue?$"本阶段  {percent:0.#}%":"";
  UpdateLoadTime();
  LoadBar.ToolTip=percent.HasValue?"按引擎上报的当前阶段进度显示。切换阶段时可能从头开始。":"引擎尚未上报百分比，正在等待就绪。";
  System.Windows.Automation.AutomationProperties.SetHelpText(LoadBar,(string)LoadBar.ToolTip);
  LoadNote.Text=$"{BrandName(p.Engine.Kind)}  {p.Engine.Version}    ·    {p.Model.Name}";
  if(!percent.HasValue&&p.Engine.Kind=="Strata")LoadNote.Text+="    ·    首次准备可能较久";
  LoadNote.ToolTip=LoadNote.Text;
 }
 void Render(){
  var now=active??draft;
  ModelPrompt.Visibility=Models.SelectedItem==null?Visibility.Visible:Visibility.Collapsed;
  ModelPrompt.Text=models.Count==0?"在模型仓库添加模型":$"选择模型包（已发现 {models.Count} 套）";
  EnginePrompt.Visibility=Engines.SelectedItem==null?Visibility.Visible:Visibility.Collapsed;
  EnginePrompt.Text=detected.Count==0?"尚未安装引擎":Models.SelectedItem==null?"选择已检测的引擎":"查看引擎适配条件";
  bool running=active!=null,dirty=running&&draft!=null&&!Same(draft,active);
  var state=running?snap.State:error!=null?"需要检查":draft!=null?"准备就绪":"等待选择";
  CurrentState.Text=LoadingModel?"正在加载模型":state;CurrentState.Foreground=error!=null?Red:Accent;
  StateDot.Fill=error!=null?Red:running?Accent:Brushes.DarkGray;
  CurrentHint.Text=dirty?$"当前运行   {active!.Model.Variant}  /  {active.Engine}":
   active?.Engine.Kind=="Gufo"&&host.GufoDraft is string mode?"推测解码 · "+StartupAdvisor.DecodeName(mode):
   running?"":draft?.Engine.Note??"";
  MiniStatus.Visibility=current!=0&&running?Visibility.Visible:Visibility.Collapsed;
  MiniStatusText.Text=$"{active?.Alias}    {state}     {Rate(snap.Speed)}     并发  {snap.Running?.ToString()??"—"} / {snap.Capacity?.ToString()??"—"}";
  RefreshUsage();RenderLoading();
  RenderRunActions(running,dirty);
  refreshQuickMenu?.Invoke();
  UpdateStar();
  Advanced.IsEnabled=SaveAs.IsEnabled=Concurrency.IsEnabled=Context.IsEnabled=draft!=null;
  AdvancedText.Text=draft==null?"—":draft.KV.ToUpperInvariant()+" KV   ·   "+(draft.Engine.Kind=="llama.cpp"?"温度 "+draft.Temperature:DecodeLabel(draft))+"    ﹀";
  RenderOptions(draft);
  Scope.Text=now?.Engine.Kind switch{"llama.cpp"=>"全部请求合计  ·  估算","Basalt" when now.Engine.Version=="0.8.0"=>"全部请求合计  ·  近 2 秒",_=>"全部请求合计"};
  Speed.Text=Num(snap.Speed);Prev.Text=Rate(snap.Previous);Read.Text=snap.Prefill.HasValue?Num(snap.Prefill,"N0")+" tok/s":"—";
  Count.Text=snap.Running?.ToString()??"—";Capacity.Text="/ "+(snap.Capacity?.ToString()??(!running?draft?.Parallel.ToString():null)??"—");
  Queue.Text=snap.Queued?.ToString()??"—";First.Text=Num(snap.First,"0.00");
  CapText.Text=$"启动上限  {now?.Parallel.ToString()??"—"}    /    实际可用  {snap.Capacity?.ToString()??"—"}";
  CopyUrl.Content=now==null?"—":now.Url+"/v1   ⧉";CopyId.Content=now==null?"—":now.Alias+"   ⧉";
  CopyId.IsEnabled=CopyUrl.IsEnabled=now!=null;CopyUrl.ToolTip="复制接口地址。右键复制 Messages 地址";
  ApiDot.Fill=running&&snap.Ready?Accent:Paint("#AFBBBA");
  if(current==0&&IsVisible&&WindowState!=WindowState.Minimized&&SlotsCard.IsVisible)RenderTable();
  var livePlan=active;
  if(livePlan!=null&&snap.Ready){
   if(snap.ImagesEnabled==false)livePlan=livePlan with{Vision="off"};
   if(snap.ReportedContext is >=2048 and int tokens&&tokens<livePlan.ContextK*1024){
    livePlan=livePlan with{ContextK=tokens/1024,MaxTokens=TokenBudget.Limit(tokens,livePlan.OutputOverride??livePlan.MaxTokens)};
   }
  }
  library.SetPlan(livePlan,draft);
  if(current==2)UpdateEngineStatus();
  // Benchmark comparisons must distinguish MTP, DFlash 2 and ordinary generation
  // even when the user selected the same automatic setting in the editor.
  var measured=livePlan is {Engine.Kind:"Gufo",Draft:"auto"}&&host.GufoDraft is string selectedMode?
   livePlan with{Draft=selectedMode}:livePlan;
  workloads.Update(measured,snap);
  floating?.Update(active,snap,VramLabel.Text,(workloads as WorkloadController)?.CanAnswerNow==true);
 }
}
