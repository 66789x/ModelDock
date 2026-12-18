using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using Microsoft.Win32;
using static ModelDock.Ui;
namespace ModelDock;
public partial class Shell {
 static readonly string[] engineKinds=["Basalt","Strata","llama.cpp","Gufo"];
 string engineTab="Basalt";
 string? installing;
 static string BrandName(string kind)=>kind=="Gufo"?"GUFO":kind;
 readonly Dictionary<string,StableRelease> online=[];
 readonly Dictionary<string,string> checkErrors=[];
 readonly Dictionary<string,DateTime> checkedAt=[];
 readonly HashSet<string> checking=[];
 readonly Dictionary<EngineInfo,Button> engineActions=[];
 CancellationTokenSource? install;
 string installText="";
 TextBlock? installLabel;
 readonly Dictionary<string,string> choices=[];
 DateTime nextCheck;
 string Folder(string kind)=>settings.EngineFolders.GetValueOrDefault(kind)??settings.EngineRoot;
 Task<IReadOnlyList<EngineInfo>> DetectEngines(){
  var roots=engineKinds.GroupBy(Folder,StringComparer.OrdinalIgnoreCase).ToArray();
  return Task.Run<IReadOnlyList<EngineInfo>>(()=>roots.SelectMany(g=>host.Discover(g.Key).Where(e=>g.Contains(e.Kind))).ToArray());
 }
 async Task ChangeFolder(string kind,bool reset=false){
  if(install!=null||scan){Notice("正在更新或检测，请稍后再试");return;}
  if(reset)settings.EngineFolders.Remove(kind);
  else{
   var dialog=new OpenFolderDialog{Title="仅更改 "+BrandName(kind)+" 的目录，请选择可信的引擎文件夹",InitialDirectory=Folder(kind)};
   if(dialog.ShowDialog(this)!=true)return;
   var target=dialog.FolderName;
   if(Path.GetPathRoot(target)==target){Notice("请指定引擎文件夹，避免扫描整块磁盘");return;}
   if(install!=null||scan)return;
   if(target.Equals(settings.EngineRoot,StringComparison.OrdinalIgnoreCase))settings.EngineFolders.Remove(kind);
   else settings.EngineFolders[kind]=target;
  }
  Persist();await Refresh();
  Notice($"{BrandName(kind)}  检测到 {detected.Count(e=>e.Kind==kind&&e.Issue==null)} 个完整版本，其他引擎目录不变");
 }
 TaskCompletionSource? installedJob;
 async Task CheckUpdates(string? only=null,bool opening=false){
  if(install!=null)return;
  var targets=engineKinds.Where(x=>(only==null||x==only)&&checking.Add(x)).ToArray();
  if(targets.Length==0)return;
  nextCheck=DateTime.UtcNow.AddMinutes(30);
  foreach(string id in targets)checkErrors.Remove(id);
  if(!opening&&current==2)Navigate(2);
  await Task.WhenAll(targets.Select(async kind=>{
   using var limit=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);limit.CancelAfter(TimeSpan.FromSeconds(20));
   try{online[kind]=await EngineReleases.LatestAsync(kind,limit.Token);checkedAt[kind]=DateTime.Now;}
   catch(Exception ex){checkErrors[kind]=ex is OperationCanceledException?"请求超时":ex.Message;Log(kind+"  "+checkErrors[kind]);}
   finally{checking.Remove(kind);}
  }));
  if(!lifetime.IsCancellationRequested&&current==2)Navigate(2);
 }
 async Task Install(StableRelease release,string asset){
  if(install!=null||closing)return;
  var kind=release.Kind;
  var root=Folder(kind);bool direct=settings.EngineFolders.ContainsKey(kind);
  var job=install=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
  installedJob=new(TaskCreationOptions.RunContinuationsAsynchronously);
  installing=kind;installText="准备下载…";Navigate(2);
  try{
   var progress=new Progress<string>(msg=>{if(install!=job)return;installText=msg;if(installLabel!=null)installLabel.Text=msg;});
   string target=await EngineReleases.InstallAsync(release,asset,root,progress,job.Token,direct);
   Log($"已校验并安装 {target}");
   if(closing)return;
   await Refresh();
   if(lifetime.IsCancellationRequested)return;
   var added=detected.FirstOrDefault(e=>e.Kind==kind&&e.Path.StartsWith(target+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
   Notice(added==null?"文件已解压，未检测到对应版本，请检查引擎目录":
    Unavailable(added) is string reason?BrandName(kind)+" 已下载，"+reason:
    BrandName(kind)+" "+added.Version+" 已加入运行引擎列表，点击「应用」切换");
  }catch(OperationCanceledException){Notice("已取消安装");}catch(Exception ex){Log(ex.Message);Notice(ex.Message);}
  finally{job.Dispose();install=null;installing=null;installedJob?.TrySetResult();installedJob=null;if(!closing&&current==2)Navigate(2);}
 }
 readonly Dictionary<string,TextBlock> cardStatus=[];
 readonly Dictionary<EngineInfo,Border> versionRows=[];
 void UpdateEngineStatus(){
  foreach(var (kind,label) in cardStatus){
   var live=active?.Engine.Kind==kind?active.Engine:null;
   var picked=draft?.Engine.Kind==kind?draft.Engine:null;
   var group=detected.Where(e=>e.Kind==kind).ToArray();
   int complete=group.Count(e=>e.Issue==null);
   label.Text=live!=null?(snap.Ready?"●  运行中  ":"●  "+snap.State+"  ")+live.Version:
    picked!=null?(active==null?"✓  已应用  ":"✓  待重载  ")+picked.Version:
    group.Length==0?"未安装":complete==0?"组件不完整":group[0].Shared?$"共享目录 · {complete} 个版本":
    kind=="Gufo"&&gufoHardwareIssue!=null?"硬件不匹配":$"已检测 {complete} 个版本";
   label.Foreground=live!=null?Blue:picked!=null?Accent:Muted;
   label.ToolTip=label.Text;
  }
  foreach(var (e,btn) in engineActions){
   if(Unavailable(e) is string reason){
    btn.Content=e.Issue==null?"硬件不匹配":"组件不全";btn.IsEnabled=false;btn.ToolTip=reason;
    ToolTipService.SetShowOnDisabled(btn,true);continue;
   }
   bool live=e.Path==active?.Engine.Path,picked=e.Path==draft?.Engine.Path;
   var text=live&&picked?(snap.Ready?"●  运行中":snap.State):picked?(active==null?"✓  已应用":"✓  待重载"):live?"恢复应用":"应用";
   if(btn.Content as string==text)continue;
   btn.Content=text;btn.SetResourceReference(StyleProperty,picked?"Primary":typeof(Button));
   btn.ToolTip=live?"当前服务使用此版本":picked?"查看运行配置":"应用到运行配置，保留正在处理的请求";
   var row=versionRows[e];row.Background=live?Paint("#EFF5FF"):picked?Paint("#E8F7F2"):Brushes.White;
   row.BorderBrush=live?Blue:picked?Accent:Line;row.BorderThickness=new(live||picked?3:0,0,0,live||picked?0:1);
  }
 }
 void PickEngine(EngineInfo e){
  if(e.Path==draft?.Engine.Path){Navigate(0);return;}
  var m=models.FirstOrDefault(x=>x.Path==draft?.Model.Path&&EngineHost.Compatible(x,e))??models.FirstOrDefault(x=>EngineHost.Compatible(x,e));
  if(e.Kind=="Gufo"&&EngineHost.GufoHardwareIssue() is string issue){Notice(issue);return;}
  if(m==null){Notice("请先导入 "+e.Kind+" 兼容模型");library.ShowEngine(e.Kind);Navigate(1);return;}
  if(active?.Engine.Path==e.Path&&models.FirstOrDefault(x=>x.Path==active.Model.Path) is {} running)ChooseModel(running,e,active);
  else ChooseModel(m,e);
  Navigate(0);
 }
 static string Available(StableRelease? release,EngineInfo[] local){
  if(release==null)return "尚未检查";
  if(local.Length==0)return release.Assets.Length>0?"可安装":"暂无安装包";
  var complete=local.FirstOrDefault(e=>e.Issue==null);
  if(complete==null)return "组件不完整";
  return complete.Shared?"共享目录已发现":EngineReleases.Describe(release,complete);
 }
 FrameworkElement EngineView(){
  engineActions.Clear();versionRows.Clear();cardStatus.Clear();installLabel=null;
  var check=B(checking.Count>0?"正在查询…":"检查全部更新",async()=>await CheckUpdates(),"Primary");
  check.IsEnabled=checking.Count==0&&install==null;
  var page=ViewPage("引擎管理",out var list,B("重新检测",async()=>{await Refresh();Notice($"检测到 {detected.Count} 个版本，其中 {detected.Count(e=>e.Issue!=null)} 个组件不完整");}),check);
  var cards=Columns(-1,13,-1,13,-1,13,-1).At(list);
  string[] tints=["#F0EAFF","#E5F6FD","#E7EEFF","#FFF0DD"];
  string[] sub=["NVIDIA  ·  BASALT","Q4 Lite  ·  STRATA","多后端  ·  GGUF","AMD Strix Halo  ·  GGUF"];
  for(int i=0;i<engineKinds.Length;i++){
   string tab=engineKinds[i];bool selected=tab==engineTab;
   var local=detected.Where(e=>e.Kind==tab).ToArray();
   var fill=((SolidColorBrush)Paint(tints[i])).Color;
   var b=B("",()=>{engineTab=tab;Navigate(2);}).At(cards,i*2);
   b.Background=new LinearGradientBrush(fill,Colors.White,40);
   b.BorderBrush=selected?Accent:Line;b.BorderThickness=new(selected?1.8:1);
   b.Padding=new(16,14,16,12);b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
   b.Height=134;b.FontWeight=FontWeights.Normal;
   System.Windows.Automation.AutomationProperties.SetName(b,BrandName(tab)+" 引擎");
   var body=new StackPanel();b.Content=body;
   var heading=Columns(44,-1,0).At(body);PackArt.Mark(tab,42).At(heading);
   T(BrandName(tab),17,Ink,true).At(heading,1).Margin=new(10,0,0,0);
   var remote=online.GetValueOrDefault(tab);
   bool change=Available(remote,local).Contains("更新");
   bool old=draft?.Engine.Kind==tab&&remote!=null&&!change&&local.Length>1&&EngineReleases.Describe(remote,draft.Engine).Contains("更新");
   string tag=installing==tab?"安装中":checking.Contains(tab)?"检查中":checkErrors.ContainsKey(tab)?"需重试":change?"有更新":old?"可切换":"";
   if(tag!="")Badge(tag,change?Paint("#9C510C"):Blue,change?"#FFE5B8":"#E0EBFC").At(heading,2);
   T(sub[i],12,Gray).At(body).Margin=new(1,8,0,9);
   var status=Columns(-1,0).At(body);
   cardStatus[tab]=T("",12,Muted,true).At(status);
   if(selected)T("查看详情",11,Accent,true).At(status,1);
  }
  var kind=engineTab;var group=detected.Where(x=>x.Kind==kind).ToArray();
  ReleasePanel(list,kind,group);VersionPanel(list,kind,group);
  UpdateEngineStatus();return page;
 }
 static bool VariantMatches(EngineInfo e,string asset){
  if(e.Kind is "Basalt" or "Gufo")return true;
  var path=Path.GetFileName(Path.GetDirectoryName(e.Path))?.ToLowerInvariant()??"";
  var variant=asset.Split("-x86_64-").Last().Replace(".tar.gz","");
  if(e.Kind=="Strata")return path.EndsWith(variant,StringComparison.Ordinal);
  if(!asset.Contains("-"+e.Backend.ToLowerInvariant()+"-"))return false;
  if(e.Backend!="CUDA")return true;
  return path.EndsWith("-cuda-"+asset.Split("cuda-").Last().Split('-')[0],StringComparison.Ordinal);
 }
 void ReleasePanel(StackPanel list,string kind,EngineInfo[] group){
  bool busy=checking.Contains(kind),failed=checkErrors.ContainsKey(kind);
  var latest=online.GetValueOrDefault(kind);
  var card=SurfaceCard(list,new(20,15,20,16));card.Margin=new(0,16,0,14);
  var content=new StackPanel();card.Child=content;
  var header=Columns(0,0,-1,0,0).At(content);
  T("官方更新",16,Ink,true).At(header);
  string status=busy?"检查中…":failed?"查询失败":Available(latest,group);
  var versionStatus=new Border{Margin=new(12,0,0,0)}.At(header,1);
  void ShowStatus(string text){
   bool warning=failed||text=="组件不完整",update=text.Contains("更新");
   versionStatus.Child=Badge(text,warning?Red:update?Paint("#99500F"):Accent,warning?"#FFF1E9":update?"#FFF0D6":"#E5F5F0");
  }
  ShowStatus(status);
  string detail=failed?checkErrors[kind]:latest==null?"GitHub   /   Windows x64":kind=="Strata"?$"套件 {latest.Version}   ·   推理 {latest.EngineVersion}   /   Control {latest.ControlVersion}":$"{BrandName(kind)}   {latest.Version}   ·   {checkedAt[kind]:HH:mm} 已检查";
  var desc=T(detail,13,failed?Red:Gray).At(header,2);desc.Margin=new(13,0,6,0);desc.ToolTip=detail+"\n按所选后端和扫描目录中的完整版本比较";
  if(latest!=null&&!failed)B("发行说明  ↗",()=>Open(latest.Url),"Link").At(header,3);
  var check=B(failed?"重试":"检查更新",async()=>await CheckUpdates(kind),"Soft").At(header,4);
  check.Margin=new(8,0,0,0);check.IsEnabled=!busy&&install==null;
  Divider(content);
  if(latest==null||failed||busy||latest.Assets.Length==0){
   T(busy?"正在查询官方 Windows 版本…":failed?"查询失败，已安装版本仍可使用。":latest==null?"检查更新后可在这里安装官方版本。":"本次发布没有受支持的 Windows 安装包。",13,Muted).At(content);
   return;
  }
  var row=Columns(-1,0,0).At(content);
  var assets=latest.Assets;
  bool nvidia=info?.Gpu.Contains("NVIDIA")==true;
  bool amd=info?.Gpu.Contains("AMD")==true||info?.Gpu.Contains("Radeon")==true;
  string pref=nvidia?(kind=="Strata"?"cuda13":"cuda-13"):amd?"vulkan":"cpu";
  string? installedVariant=group.Where(e=>e.Issue==null).Select(e=>assets.FirstOrDefault(a=>VariantMatches(e,a))).FirstOrDefault(a=>a!=null);
  string? initial=assets.FirstOrDefault(v=>v==choices.GetValueOrDefault(kind))??installedVariant??assets.FirstOrDefault(v=>v.Contains(pref));
  const string placeholder="请选择与本机匹配的计算后端";
  if(initial==null&&kind=="Strata"){initial=placeholder;assets=[placeholder,..assets];}
  initial??=assets[0];
  var combo=Dropdown(assets,initial).At(row);combo.Height=35;combo.IsEnabled=install==null;
  var size=T("",12,Gray,true).At(row,1);size.Margin=new(16,0,16,0);
  var action=B("",async()=>{
   if(installing==kind){install?.Cancel();return;}
   if(combo.SelectedItem is string asset)await Install(latest,asset);
  },"Primary").At(row,2);
  action.Height=35;action.MinWidth=114;
  var help=T("",12,Muted).At(content);help.Margin=new(0,10,0,0);
  void UpdateAction(){
   if(combo.SelectedItem is not string asset)return;
   if(asset==placeholder){ShowStatus("请选择后端");action.IsEnabled=false;action.Content="请选择后端";size.Text="";help.Text="请按显卡架构确认版本，HIP 包不能跨架构通用。";return;}
   choices[kind]=asset;combo.ToolTip=asset;
   long bytes=EngineReleases.DownloadBytes(latest,asset);
   size.Text=bytes>0?$"下载约 {bytes/1048576d:N1} MiB":kind=="Basalt"?"含独立环境":"含依赖";
   size.ToolTip="官方安装包的预计下载量，实际磁盘占用取决于安装内容。";
   string target;
   try{target=EngineReleases.InstallFolder(latest,asset,Folder(kind),settings.EngineFolders.ContainsKey(kind));}
   catch(Exception e)when(e is ArgumentException or IOException or NotSupportedException){
    action.Content="不可安装";action.IsEnabled=false;help.Text=e.Message;return;
   }
   bool occupied=Directory.Exists(target)||File.Exists(target);
   var variants=group.Where(e=>VariantMatches(e,asset)||e.Path.StartsWith(target+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)).ToArray();
   var availability=Available(latest,variants);
   ShowStatus(availability);
   bool update=availability.Contains("更新");
   var same=variants.FirstOrDefault(e=>e.Issue==null&&EngineReleases.Describe(latest,e)=="已是最新版");
   bool found=same!=null;
   action.Content=installing==kind?"取消安装":found?same!.Shared?"共享目录已有":"已安装":occupied?"目录已存在":update?"一键更新":"一键安装";
   action.IsEnabled=installing==kind||install==null&&!found&&!occupied;
   action.ToolTip=found?same!.Path:target+"\n下载后将核对 SHA-256，不覆盖旧版本。";
   help.Text=found?same!.Shared?"来自共享目录  "+same.Path:same.Path==draft?.Engine.Path?"当前配置已应用此版本":"本机已有该版本，可在下方管理":occupied?"目标位置已有文件，未检测到完整版本。请检查目录或更改安装位置。":$"独立安装到  {target}   ·   保留原版本与运行配置";
   if(kind=="Strata"&&!found&&!occupied)help.Text="首次使用旧模型需准备本机缓存，建议预留 12 GiB 以上。安装位置  "+target;
   help.ToolTip=help.Text;
   if(installing==kind){installLabel=help;help.Text=installText;help.Foreground=Accent;}
  }
  combo.SelectionChanged+=(_,_)=>UpdateAction();UpdateAction();
 }
 void VersionPanel(StackPanel list,string kind,EngineInfo[] group){
  var body=new StackPanel();SurfaceCard(list,new(20,14,20,15)).Child=body;
  var top=Columns(0,-1,0,0,0).At(body);
  string root=Folder(kind);
  T(DefaultFolders.IsShared(root)?"共享目录版本":"本机版本",16,Ink,true).At(top);
  var folder=T(root,12,Muted).At(top,1);folder.Margin=new(14,0,8,0);folder.ToolTip=root;
  if(settings.EngineFolders.ContainsKey(kind))B("恢复默认",async()=>await ChangeFolder(kind,true),"Link").At(top,2).IsEnabled=install==null;
  B("打开目录  ↗",()=>OpenFolder(root),"Link").At(top,3);
  var change=B("更改目录",async()=>await ChangeFolder(kind)).At(top,4);
  change.IsEnabled=install==null;change.ToolTip="仅更改 "+BrandName(kind)+" 的扫描与安装目录，不移动文件";change.Margin=new(10,0,0,0);
  if(group.Length==0){
   var empty=new StackPanel{Margin=new(0,15,0,12),HorizontalAlignment=HorizontalAlignment.Center}.At(body);
   PackArt.Mark(kind,42).At(empty);
   T("尚未检测到 "+BrandName(kind),14,Ink,true).At(empty).Margin=new(0,6,0,0);
  }else{
   Grid Layout()=>Columns(111,105,-1,90,115);
   var headings=Layout();headings.Margin=new(12,0,12,0);
   int k=0;foreach(var text in new[]{"版本","计算后端","组件与位置","",""})T(text,12,Muted,true).At(headings,k++);
   new Border{Background=Paint("#F3F6F9"),Height=34,Child=headings,CornerRadius=new(6),Margin=new(0,10,0,0)}.At(body);
   var rows=new StackPanel();
   new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=212,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}.At(body);
   foreach(var e in group.OrderByDescending(e=>e.Path==active?.Engine.Path).ThenByDescending(e=>e.Path==draft?.Engine.Path)){
    var row=Layout();row.Margin=new(12,0,12,0);
    versionRows[e]=new Border{Height=53,Child=row,CornerRadius=new(4)}.At(rows);
    T(e.Version,14,Ink,true).At(row).ToolTip=e.Path;
    Badge(e.Backend,Blue,"#EFF4FC").At(row,1).HorizontalAlignment=HorizontalAlignment.Left;
    var note=e.Issue??e.Note;
    var path=T((active?.Engine.Path==e.Path?"●  当前运行    ":"")+(string.IsNullOrWhiteSpace(note)?"":note+"     ")+Path.GetRelativePath(root,e.Path),12,e.Issue!=null?Red:Muted).At(row,2);
    path.ToolTip=note==null?e.Path:note+"\n"+e.Path;path.Margin=new(0,0,8,0);
    B("所在目录",()=>OpenFolder(Path.GetDirectoryName(e.Path)!),"Link").At(row,3);
    var use=B("",()=>PickEngine(e)).At(row,4);use.Height=30;use.Margin=new(8,0,0,0);engineActions.Add(e,use);
   }
  }
  Divider(body,9);
  var foot=Columns(-1,0).At(body);
  string? issue=kind=="Gufo"?EngineHost.GufoHardwareIssue():null;
  string type=kind switch{"Gufo"=>"AMD Radeon 8060S   ·   GGUF","llama.cpp"=>"GGUF   ·   CPU / Vulkan / CUDA","Strata"=>"Q4 Lite   ·   主权重、PLE 与配套词表",_=>"BASALT   ·   CUDA / 并发推理与动态看图"};
  T(issue??type,12,issue==null?Muted:Red).At(foot).ToolTip=issue??type;
  int compatible=models.Count(m=>kind=="Gufo"?GufoModels.Supports(m):m.Kind==kind);
  B($"匹配模型  {compatible}   →",()=>{library.ShowEngine(kind);Navigate(1);},"Link").At(foot,1);
 }
 async void PickEngineRoot(){
  if(install!=null){Notice("请等待当前下载完成");return;}
  var dialog=new OpenFolderDialog{Title="选择可信的推理引擎总目录",InitialDirectory=settings.EngineRoot};
  if(dialog.ShowDialog(this)==true){
   if(Path.GetPathRoot(dialog.FolderName)==dialog.FolderName){Notice("请选择具体文件夹");return;}
   await SetEngineRoot(dialog.FolderName);
  }
 }
 async Task SetEngineRoot(string path){
  if(install!=null){Notice("请等待当前下载完成");return;}
  settings.EngineRoot=path;PersistNow();await Refresh();if(current==7)Navigate(7);
 }
}
