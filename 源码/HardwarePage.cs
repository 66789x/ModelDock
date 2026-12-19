using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell {
 readonly List<Action<Hardware.Info>> readings=[];
 static string MemorySize(double? gib)=>gib switch{
  null=>"未上报",
  >0 and <1=>$"{gib*1024:0.#} MiB",
  _=>$"{gib:0.##} GiB"
 };
 static string MemoryPair(double? used,double? limit)=>limit is not >0
  ?used.HasValue?MemorySize(used)+" 已用":"未上报"
  :used.HasValue?MemorySize(used)+"  /  "+MemorySize(limit):"占用未上报  /  "+MemorySize(limit);
 void UpdateDeviceMeters(Hardware.Info i){
  GpuName.Text=GpuLabel(i.Gpu);GpuName.ToolTip=i.Gpu;
  static string Compact(double? used,double? limit){
   if(limit is not >0)return used.HasValue?MemorySize(used):"—";
   if(limit<1)return (used.HasValue?$"{used*1024:0}":"—")+$" / {limit*1024:0} MiB";
   return (used.HasValue?$"{used:0.#}":"—")+$" / {limit:0.#} GiB";
  }
  bool dynamicOnly=i.Shared&&i.Vram<=0;
  double? cap=dynamicOnly?i.SharedLimit:i.Vram,used=dynamicOnly?i.SharedUsed:i.Vused;
  VramTitle.Text=dynamicOnly?"共享":i.Shared?"预留":"显存";
  VramLabel.Text=Compact(used,cap);
  VramLabel.ToolTip=(i.Shared?"预留显存  ":"专用显存  ")+MemoryPair(i.Vused,i.Vram)
   +(i.Shared?"\n动态共享  "+MemoryPair(i.SharedUsed,i.SharedLimit)+"\n共享额度来自系统内存。":"");
  VramBar.Set(cap>0&&used.HasValue?used.Value/cap.Value:0);
  RamLabel.Text=i.Ram>0?Compact(i.Used,i.Ram):"—";
  RamLabel.ToolTip="Windows 已用 / 总量  "+MemoryPair(i.Ram>0?i.Used:null,i.Ram)+"\n物理安装  "+MemorySize(i.InstalledRam);
  RamBar.Set(i.Ram>0?i.Used/i.Ram:0);
  InstalledRamLabel.Text="已安装内存  "+MemorySize(i.InstalledRam);
  InstalledRamLabel.Visibility=i.Shared||i.InstalledRam-i.Ram>=1?Visibility.Visible:Visibility.Collapsed;
 }
 void RefreshHardware(){
  if(info==null)return;
  foreach(var repaint in readings)repaint(info);
 }
 static Image DeviceIcon(bool gpu){
  var shape=new DrawingGroup();
  using(var d=shape.Open()){
   var a=Paint(gpu?"#27BFA4":"#8079E9");
   var b=Paint(gpu?"#007165":"#435FC6");
   var fade=new LinearGradientBrush(((SolidColorBrush)a).Color,((SolidColorBrush)b).Color,53);
   var edge=new Pen(b,2){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
   var thin=new Pen(Paint("#ABFFFFFF"),.85);
   if(gpu){
    d.DrawRoundedRectangle(Paint("#E5B56B"),null,new Rect(12,34,31,5),1,1);
    d.DrawRoundedRectangle(fade,null,new Rect(3,4,65,31),5,5);
    d.DrawLine(edge,new(2,1),new(2,38));d.DrawLine(edge,new(2,1),new(8,1));
    foreach(int x in new[]{21,50}){
     d.DrawEllipse(Paint("#16063346"),thin,new(x,19.5),11.3,11.3);
     for(int n=0;n<7;n++){
      d.PushTransform(new RotateTransform(n*360d/7,x,19.5));d.DrawEllipse(Paint("#C3FFFFFF"),null,new(x+2,14),1.45,3.2);d.Pop();
     }
     d.DrawEllipse(Brushes.White,null,new(x,19.5),2.5,2.5);
    }
   }else{
    for(int i=8;i<39;i+=6){
     d.DrawLine(edge,new(1,i),new(45,i));d.DrawLine(edge,new(i,1),new(i,45));
    }
    d.DrawRoundedRectangle(fade,null,new Rect(4,4,38,38),6,6);
    d.DrawRoundedRectangle(Paint("#32FFFFFF"),thin,new Rect(10,10,26,26),4,4);
    d.DrawRoundedRectangle(Paint("#BFFFFFFF"),null,new Rect(14,14,18,18),3,3);
   }
  }
  shape.Freeze();
  return new Image{Source=new DrawingImage(shape),Width=gpu?54:38,Height=38,Stretch=Stretch.Uniform};
 }
 FrameworkElement HardwareView(){
  var page=ViewPage("硬件监控",out var list,B("性能对比",()=>Navigate(4)),B("模型仓库",()=>Navigate(1),"Primary"));
  readings.Clear();
  var grid=Columns(-1,16,-1).At(list);grid.Margin=new(0,0,0,16);
  string Unit(double? v,string suffix,string fmt="N0")=>v.HasValue?Num(v,fmt)+suffix:"—";
  void Value(Panel p,int col,string name,Func<Hardware.Info,string> format,Brush? color=null){
   var stack=new StackPanel().At(p,col);
   T(name,12,Muted).At(stack);
   var label=T("—",19,color??Ink,true).At(stack);
   label.Margin=new(0,4,0,0);readings.Add(i=>label.Text=format(i));
  }
  void Device(bool gpu){
   var card=SurfaceCard(grid,new(0),gpu?0:2);var body=new StackPanel();card.Child=body;
   var heading=Columns(59,-1);
   new Border{Child=heading,Padding=new(19,17,17,17),CornerRadius=new(11,11,0,0),Background=new LinearGradientBrush(((SolidColorBrush)Paint(gpu?"#E3F6F1":"#ECEFFE")).Color,Colors.White,18)}.At(body);
   DeviceIcon(gpu).At(heading);
   var labels=new StackPanel{Margin=new(12,0,0,0)}.At(heading,1);
   var title=T(gpu?info?.Gpu??"检测中":info?.Cpu??"检测中",15,Ink,true).At(labels);
   title.ToolTip=title.Text;
   T(gpu?$"GPU {info?.Index}    /    驱动  {info?.Driver}":$"CPU    /    {Environment.ProcessorCount} 个逻辑处理器",12,Muted).At(labels).Margin=new(0,4,0,0);
   var content=new StackPanel{Margin=new(20,13,20,20)}.At(body);
   var stats=Columns(-1,-1,-1).At(content);
   bool showShared=gpu&&info?.Shared==true;
   if(gpu&&!showShared){
    Value(stats,0,"GPU 利用率",i=>Unit(i.GpuLoad,"%"),Accent);
    Value(stats,1,"温度",i=>Unit(i.Temp," °C"));
    Value(stats,2,"功耗",i=>Unit(i.Watts," W"));
   }else if(!gpu){
    Value(stats,0,"CPU 利用率",i=>Unit(i.CpuLoad,"%"),Blue);
    Value(stats,1,"当前可用",i=>i.Ram>0?Unit(i.Ram-i.Used," GiB","N1"):"—");
    Value(stats,2,"提交余量",i=>Unit(i.CommitLeft," GiB","N1"));
    stats.ToolTip="提交余量是 Windows 可用的提交额度，含分页文件";
   }
   void MemoryRow(string title,Func<Hardware.Info,double?> usage,Func<Hardware.Info,double?> limit,Brush color){
    var row=Columns(-1,0).At(content);
    T(title,13,Gray,true).At(row);
    var label=T("—",14,Ink,true).At(row,1);
    var bar=new Meter{Height=8,Color=color,Margin=new(0,10,0,10)}.At(content);
    readings.Add(i=>{
     var used=usage(i);var capacity=limit(i);
     label.Text=MemoryPair(used,capacity);
     bar.Visibility=capacity>0&&used.HasValue?Visibility.Visible:Visibility.Hidden;
     bar.Set(capacity>0&&used.HasValue?used.Value/capacity.Value:0);
    });
   }
   if(!showShared)Divider(content,15);
   if(gpu){
    MemoryRow(showShared?"预留显存 · 已用 / 总量":"专用显存 · 已用 / 总量",i=>i.Vused,i=>i.Vram,Accent);
    if(showShared){
     Divider(content,8);
     MemoryRow("动态共享 · 已用 / 上限",i=>i.SharedUsed,i=>i.SharedLimit,Blue);
    }
    T(showShared?"动态共享按需使用系统内存，额度不计入额外容量。":"整卡占用，含桌面和其他程序",12,Muted).At(content);
   }else{
    MemoryRow("系统内存 · 已用 / 总量",i=>i.Ram>0?i.Used:null,i=>i.Ram,Paint("#598FF0"));
    var physical=T("—",13,Gray,true).At(content);
    var caption=T("—",12,Muted).At(content);caption.Margin=new(0,5,0,0);
    readings.Add(i=>{
     physical.Text="物理安装  "+MemorySize(i.InstalledRam)+(i.Ram>0&&i.InstalledRam>=i.Ram?
      "    ·    硬件等预留  "+MemorySize(i.InstalledRam-i.Ram):"");
     caption.Text=i.Commit>0?$"系统提交上限  {i.Commit:N1} GiB    ·    含分页文件":"系统提交上限未上报";
    });
   }
  }
  Device(true);Device(false);
  StartupSuggestions(list);
  var storage=Sheet(list,"模型存储","\uEDA2",Blue,"#EAF2FF",settings.Roots.Length+" 个扫描位置");
  if(settings.Roots.Length==0)Item(storage,"暂无扫描位置","",B("添加目录",library.ImportFolders,"Soft"));
  int index=0;
  foreach(var root in settings.Roots){
   if(index++!=0)Divider(storage);
   var row=Columns(0,-1,-1.05,0).At(storage);
   var path=File.Exists(root)?Path.GetDirectoryName(root)!:root;
   var volume=Path.GetPathRoot(path);
   Badge(volume?.TrimEnd('\\')??"—",Gray,"#F0F4F7").At(row);
   var label=T(root,13,Ink,true).At(row,1);label.ToolTip=root;label.Margin=new(12,0,18,0);
   var capacity=new StackPanel{Margin=new(0,0,20,0)}.At(row,2);
   try{
    var disk=new DriveInfo(volume!);var available=disk.AvailableFreeSpace;var total=disk.TotalSize;
    var split=Columns(-1,0).At(capacity);
    T($"可用  {available/1073741824d:N1} GiB",12,Gray).At(split);
    T($"总计  {total/1073741824d:N1} GiB",12,Muted).At(split,1);
    var diskBar=new Meter{Height=6,Color=Blue,Margin=new(0,7,0,0)}.At(capacity);
    if(total>0)diskBar.Set(1-(double)available/total);
   }catch{T("未读取到容量",12,Muted).At(capacity);}
   B("打开目录  ↗",()=>OpenFolder(path),"Link").At(row,3);
  }
  RefreshHardware();return page;
 }

 ModelPack? PreferredBasalt(Hardware.Info? device,string? family=null){
  if(!StartupAdvisor.PreferBasalt(device)||!engines.Any(e=>e.Kind=="Basalt"&&e.Backend=="CUDA"))return null;
  return models.Where(m=>m.Kind=="Basalt"&&(family==null||m.Family.Equals(family,StringComparison.OrdinalIgnoreCase)))
   .OrderByDescending(m=>m.Variant.Contains("SC117",StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
 }
 void StartupSuggestions(Panel list){
  var advice=Sheet(list,"启动建议","\uEA80",Accent,"#E6F6F1","只填入配置，不自动启动");
  if(draft is not RunPlan selected){
   Item(advice,"先选择本地模型和对应引擎","将按当前硬件余量提供起步配置",B("去选模型",()=>Navigate(1),"Soft"));
   return;
  }
  if(selected.Engine.Kind!="Basalt"&&info?.Index==selected.Gpu&&!string.IsNullOrWhiteSpace(selected.Model.Family)
     &&PreferredBasalt(info,selected.Model.Family) is ModelPack local){
   Item(advice,"本机优先试用 Basalt",local.Name+"   ·   匹配当前显卡，需切换模型包",B("切到 Basalt",()=>{
    if(draft!=selected||PreferredBasalt(info,selected.Model.Family)!=local){Navigate(5);return;}
    ChooseModel(local);Navigate(0);
   },"Soft"));
   Divider(advice,12);
  }
  var header=Columns(-1,0,12,0).At(advice);
  var title=T($"{selected.Model.Family}   /   {BrandName(selected.Engine.Kind)}  {selected.Engine.Version}   ·   {selected.Engine.Backend}",14,Ink,true).At(header);
  title.ToolTip=selected.Model.Path;
  var state=T("",12,Accent,true).At(header,1);
  var tune=Tuning(selected);
  var section=Columns(-1,1,-1,1,-1,1,-1,1,-1).At(advice);section.Margin=new(0,13,0,0);
  var values=new TextBlock[5];
  var detail=new TextBlock[5];
  for(int i=0;i<values.Length;i++){
   if(i!=0)new Border{Background=Line}.At(section,i*2-1);
   var column=new StackPanel{Margin=new(i==0?0:18,0,9,0)}.At(section,i*2);
   values[i]=T("—",14,Accent,true).At(column);
   detail[i]=T("—",12,Muted).At(column);detail[i].Margin=new(0,5,0,0);
  }
  Divider(advice,13);
  var capacity=T("",12,Gray).At(advice);
  capacity.ToolTip="模型包按扫描索引统计主权重、分卷及 PLE、视觉、MTP 等附件，不含外置分词器。磁盘大小与实际显存占用不同。";
  var reason=T("",12,Muted).At(advice);reason.Margin=new(0,6,0,0);
  reason.TextWrapping=TextWrapping.Wrap;
  if(tune!=null){
   Divider(advice,10);
   var row=Columns(-1,0,0).At(advice);
   bool supported=tune.Supported(selected.Engine);
   var explanation=supported?tune.Message+"。"+tune.Notes:$"当前版本未核实推测解码支持，请检查 GUFO 更新。{tune.Notes}";
   var prompt=T(explanation,12,Gray).At(row);prompt.TextWrapping=TextWrapping.Wrap;
   var source=B("实测说明 ↗",()=>Open(tune.Evidence),"Link").At(row,1);
   source.ToolTip="查看 GUFO 的测试条件和不同任务表现，实际速度以本机测试为准";
   if(supported&&tune.D2==null){
    var get=B("获取草稿 ↗",()=>Open(tune.FileUrl),"Link").At(row,2);
    get.ToolTip="打开 Hugging Face 文件页，下载到主模型旁，然后在模型仓库点「重新扫描」";
    var instructions=T($"将 {tune.D2Name} 放入主模型目录后重新扫描。",12,Muted).At(advice);
    instructions.TextWrapping=TextWrapping.Wrap;
   }
  }else if(StartupAdvisor.BasaltReference(selected)||selected.Engine.Kind=="Strata"&&
    selected.Model.Family.Equals("Qwen4-35B-A3B",StringComparison.OrdinalIgnoreCase)){
   bool basalt=selected.Engine.Kind=="Basalt";
   string url=basalt?"https://github.com/jesdga95/basalt/blob/v0.8.0/docs/models/qwen4-35b-a3b.md":"https://github.com/Niko1221/Strata/blob/main/docs/QWEN4_35B.md";
   var row=Columns(-1,0).At(advice);
   T(basalt?StartupAdvisor.PreferNvfp4(selected,info)?
    selected.Engine.Version=="0.8.0"?"长上下文下选 NVFP4 KV 可减少显存占用，精度优先可选 INT8。单卡有配套草稿时自动使用 DFlash 2。":
    "0.7.2 和 0.7.3 在 5090 Laptop 上有 INT8 超时反馈，优先使用 NVFP4 KV。":
    "优先 INT8 KV。单卡有配套草稿时自动使用 DFlash 2，适合代码和工具调用。":
    selected.Model.Mtp==null?"没有配套 MTP 权重，使用普通生成。":"使用 INT8 KV 和配套的自动 MTP。",12,Gray).At(row).TextWrapping=TextWrapping.Wrap;
   B("实测说明 ↗",()=>Open(url),"Link").At(row,1);
  }
  Button apply=null!;
  string? gufoIssue=selected.Engine.Kind=="Gufo"?gufoHardwareIssue:null;
  StartAdvice? last=null;
  apply=B("应用到运行页",Apply,"Soft").At(header,3);
  void Update(Hardware.Info? device){
   if(draft!=selected)return;
   var verdict=StartupAdvisor.Evaluate(device,selected,knownGood,active,gufoIssue,tune);
   if(device!=null){
    string gpu=device.Shared||selected.Engine.Kind=="Gufo"?"共享内存只计一次":selected.Engine.Backend=="CPU"?"CPU 后端":
        device.Vused.HasValue&&device.Vram>0?$"显存可用 {Math.Max(0,device.Vram-device.Vused.Value):N1} GiB":"显存可用量未上报";
    string weight=selected.Model.Bytes>0?$"{selected.Model.Bytes/1073741824d:N2} GiB":"未上报";
    capacity.Text=$"整包 {weight}（含附件）     ·     {gpu}     ·     系统可用 {Math.Max(0,device.Ram-device.Used):N1} GiB     ·     提交余量 {device.CommitLeft:N1} GiB";
   }
   if(last==verdict)return;
   last=verdict;
   var p=verdict.Candidate;
   apply.Content=p!=null?"应用到运行页":verdict.ChangeEngine?"更换引擎":"刷新建议";
   state.Text=verdict.Label;
   state.Foreground=verdict.Warning?Paint("#A45D13"):Accent;
   reason.Text=verdict.Reason;
   reason.Foreground=verdict.Warning?Paint("#A45D13"):Muted;
   reason.ToolTip="保守预算先留出 4 GiB 物理内存、2 GiB 提交余量和 2 GiB 独立显存，再与整包大小比较。实际峰值随量化、映射、KV 和卸载方式变化。";
   string[] labels=["并发","每路上下文","图片理解","KV 缓存","推测解码"];
   string[] SettingsOf(RunPlan plan)=>[$"{plan.Parallel} 路",$"{plan.ContextK}K",StartupAdvisor.VisionName(plan.Vision),StartupAdvisor.CacheName(plan.KV),
    plan.Engine.Kind=="llama.cpp"?"—":plan.Draft=="auto"&&tune?.Supported(plan.Engine)==true?DecodeLabel(plan):StartupAdvisor.DecodeName(plan.Draft)];
   var before=SettingsOf(selected);var after=p!=null?SettingsOf(p):null;
   for(int i=0;i<values.Length;i++){
    values[i].Text=labels[i]+"    "+(after?[i]??"—");
    detail[i].Text="当前    "+before[i];
   }
  }
  void Apply(){
   if(draft!=selected){Navigate(5);Notice("已按新选择刷新启动建议");return;}
   if(last?.ChangeEngine==true){
    engineTab=PreferredBasalt(info,selected.Model.Family)!=null?"Basalt":info?.Shared==true&&EngineHost.GufoHardwareIssue()==null?"Gufo":"llama.cpp";Navigate(2);return;
   }
   // Read only local counters and metadata. Do not launch, move files or mutate existing profiles.
   try{
    var device=hardware.Read(selected.Gpu);
    if(selected.Engine.Kind=="Gufo")gufoIssue=EngineHost.GufoHardwareIssue();
    if(selected.Engine.Kind=="Gufo"&&GufoTuning.Inspect(selected.Model)!=tune){
     Notice("模型附件已变化，正在重新扫描，请稍后再应用建议");
     _=Refresh();return;
    }
    Update(device);
    if(last?.Candidate is not RunPlan candidate){Notice(last?.Reason??"未取得可用的启动建议");return;}
    // Keep automatic fallback active if the user later adds or removes the drafter.
    if(selected.Draft=="auto"&&tune?.Supported(selected.Engine)==true&&candidate.Draft==tune.Recommended)
     candidate=candidate with{Draft="auto"};
    StartupAdvisor.Validate(candidate);
    SetPlan(candidate,null);Navigate(0);
    Notice("已按当前余量填入配置，未改动已保存方案或正在运行的模型");
   }catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException){
    Notice("无法应用建议，"+e.Message);
   }
  }
  readings.Add(i=>Update(i));Update(info);
 }
}
