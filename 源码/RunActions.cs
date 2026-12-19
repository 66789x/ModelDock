using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ModelDock.Ui;

namespace ModelDock;

public partial class Shell {
 static readonly Geometry PlayShape=Geometry.Parse("M1,0 L12,6 L1,12 Z");
 static readonly Geometry StopShape=new RectangleGeometry(new Rect(0,0,12,12),2,2);
 WorkloadCaps? ReportedCapabilities(RunPlan plan)=>snap.Ready&&active?.Model.Path==plan.Model.Path&&
  active.Engine==plan.Engine&&active.Port==plan.Port&&active.Alias==plan.Alias?
  ((WorkloadController)workloads).Capabilities:null;
 void BindCapabilities(RunPlan plan){
  var caps=ReportedCapabilities(plan);
  visions=ModelCapabilities.Visions(plan);
  Vision.Set(visions.Select(ModelCapabilities.VisionName).ToArray());
  Vision.IsEnabled=visions.Length>1;
  Vision.Index=Array.IndexOf(visions,plan.Vision);
  efforts=ModelCapabilities.Efforts(plan,caps);
  Thinking.Set(efforts.Select(ModelCapabilities.EffortName).ToArray());
  Thinking.Index=Array.IndexOf(efforts,ModelCapabilities.NormalizeEffort(plan,plan.Effort,caps));
  RenderOptions(plan);
 }
 void RenderOptions(RunPlan? p){
  OutputBudget.IsEnabled=p!=null;
  Thinking.IsEnabled=p!=null&&efforts.Length>1;
  if(p==null){
   OutputBudget.Content="—";OutputBudget.ToolTip=Thinking.ToolTip=BudgetHint.ToolTip=VisionStatus.ToolTip=ThinkingStatus.ToolTip=null;
   BudgetHint.Text=VisionStatus.Text=ThinkingStatus.Text="";
   return;
  }
  bool live=snap.Ready&&active!=null;
  bool same=live&&active!.Model.Path==p.Model.Path&&active.Engine==p.Engine&&active.Port==p.Port&&active.Alias==p.Alias;
  var caps=ReportedCapabilities(p);
  string source=p.FollowCC?ccK==null?$"本地回退 {p.ContextK}K":$"CC · 备用 {TokenBudget.Local(p)}K":"固定窗口";
  string budget=$"{source}   ·   满额输出时可输入约 {TokenBudget.Size(p.ContextK*1024-p.MaxTokens)}";
  bool warning=p.Model.NativeContext is int native&&p.ContextK*1024>native;
  if(warning)budget=$"超过模型标注的 {TokenBudget.Size(p.Model.NativeContext!.Value)}，需引擎支持扩展";
  if(live&&snap.ReportedContext is >0 and int actual&&(actual!=p.ContextK*1024||!same)){
   budget=$"运行中每路 {TokenBudget.Size(actual)}   ·   计划 {p.ContextK}K";
   warning=true;
  }
  OutputBudget.Content=TokenBudget.Summary(p)+"   ›";
  OutputBudget.ToolTip=TokenBudget.Explain(p);
  BudgetHint.Text=budget;BudgetHint.ToolTip=Context.ToolTip+"\n"+OutputBudget.ToolTip;
  BudgetHint.Foreground=warning||p.FollowCC&&ccK==null?Red:Muted;
  bool? vision=live?snap.ImagesEnabled??caps?.Vision:null;
  var device=p.Vision switch{"dynamic"=>"有图时才占用 GPU 编码","gpu"=>"GPU 编码更快","cpu"=>"CPU 编码节省显存",_=>"仅文字"};
  VisionStatus.Text=visions.Length==1&&!live?"未识别到视觉权重，仅文字":
   live&&(!same||active!.Vision!=p.Vision)?$"当前{(vision==true?"已开":vision==false?"已关":"状态未确认")} · 重载后应用选择":
   vision==false?"服务已确认关闭图片理解":vision==true?"服务已确认开启 · "+(p.Vision=="off"?"与配置不符":device):
   live?"服务未报告图片状态":p.Vision=="off"?"已选择关闭 · 仅文字":"已选择开启 · "+device;
  VisionStatus.Foreground=same&&vision.HasValue&&vision.Value!=(p.Vision!="off")?Red:Muted;
  VisionStatus.ToolTip=Vision.ToolTip=ModelCapabilities.VisionHint(p,caps);
  bool server=ModelCapabilities.ServerEffort(p);
  bool pendingDefault=server&&same&&p.Effort=="default"&&active!.Effort!=p.Effort;
  var mode=ModelCapabilities.DefaultEffortName(p,pendingDefault?null:caps);
  string effect=server?live&&(!same||active!.Effort!=p.Effort)?"重载后生效":p.Effort=="default"?
   caps?.DefaultEffort!=null?"服务已报告":"模型模板":"服务默认":"内置对话";
  ThinkingStatus.Text=efforts.Length==1?"未声明可调档位":!efforts.Contains(p.Effort)?"该档不可用，按模型默认":
   (p.Effort=="default"?(mode=="由模板决定"?mode:"默认"+mode)+" · ":"")+effect;
  ThinkingStatus.ToolTip=Thinking.ToolTip=ModelCapabilities.EffortHint(p,pendingDefault?null:caps);
 }

 void SetIdleUnload(bool enabled,int minutes){
  if(settings.IdleUnloadEnabled==enabled&&settings.IdleUnloadMinutes==minutes)return;
  settings.IdleUnloadEnabled=enabled;
  settings.IdleUnloadMinutes=minutes;
  idleWindow.Reset();
  UpdateIdleCheck();
  Persist();Render();
 }
 void UpdateIdleCheck(){
  IdleCheck.IsChecked=settings.IdleUnloadEnabled;
  IdleCheck.Content=$"空闲 {IdleWindow.Duration(settings.IdleUnloadMinutes)}后卸载模型";
 }
 void IdleSettingsRow(Panel general){
  var hours=new TextBox{Text=(settings.IdleUnloadMinutes/60).ToString(),Width=54,MaxLength=3,TextAlignment=TextAlignment.Center,Padding=new(4)};
  var mins=new TextBox{Text=(settings.IdleUnloadMinutes%60).ToString("00"),Width=50,MaxLength=2,TextAlignment=TextAlignment.Center,Padding=new(4)};
  AutomationProperties.SetName(hours,"空闲小时数");
  AutomationProperties.SetName(mins,"空闲分钟数");
  var enabled=Toggle("空闲后自动卸载模型",settings.IdleUnloadEnabled,b=>SetIdleUnload(b,settings.IdleUnloadMinutes));
  Button save=null!;
  save=B("应用",Apply,"Soft");
  save.IsEnabled=false;
  void Changed(object sender,TextChangedEventArgs e)=>save.IsEnabled=true;
  void Apply(){
   if(!int.TryParse(hours.Text,out var h)||!int.TryParse(mins.Text,out var m)||
      h is <0 or >168||m is <0 or >59||h*60+m is <1 or >IdleWindow.MaxMinutes){
    Notice("请设置 1 分钟到 7 天的时长，分钟填 0 至 59");return;
   }
   SetIdleUnload(settings.IdleUnloadEnabled,h*60+m);
   hours.Text=h.ToString();mins.Text=m.ToString("00");save.IsEnabled=false;
   Notice("已保存空闲时长 · "+IdleWindow.Duration(settings.IdleUnloadMinutes));
  }
  foreach(var field in new[]{hours,mins}){
   field.TextChanged+=Changed;
   field.GotKeyboardFocus+=(_,_)=>field.SelectAll();
   field.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Apply();}};
  }
  Divider(general);
  Item(general,"空闲后自动卸载模型","对话和本机 API 请求结束后重新计时，卸载后需手动启动",
    hours,T("小时",13,Gray),mins,T("分钟",13,Gray),save,enabled);
 }
 string RunningHint(){
  if(!settings.IdleUnloadEnabled)return "自动卸载已关闭，模型将保持加载。";
  if(!snap.Ready||snap.Running==null||snap.Queued==null)return "正在确认引擎状态，暂不自动卸载。";
  if(!IdleWindow.IsIdle(snap,workloads.Busy))return "所有请求完成后，重新计算空闲时间。";
  var left=idleWindow.Remaining(Environment.TickCount64,settings.IdleUnloadMinutes);
  if(left==null)return "正在确认空闲状态。";
  if(left<=TimeSpan.FromSeconds(3))return "正在检查是否还有请求。";
  var now=DateTime.Now;
  var due=now.Add(left.Value);
  var time=due.Date==now.Date?due.ToString("HH:mm"):due.ToString("M 月 d 日 HH:mm");
  return $"预计 {time} 自动卸载，收到请求后重新计时。";
 }
 void RenderRunActions(bool running,bool dirty){
  string label=!running?draft!=null?"开始运行":Models.SelectedItem==null?"前往模型库":"添加引擎":
    stopping?"正在停止":starting||!everReady?"取消加载":"立即停止";
  Start.IsEnabled=!stopping&&!closing&&!checkingStop;
  if(StartText.Text!=label||StartIcon.Data==null){
   StartText.Text=label;AutomationProperties.SetName(Start,label);
   StartIcon.Data=running?StopShape:PlayShape;
   Start.SetResourceReference(StyleProperty,running?"StopAction":"Primary");
  }
  string? secondary=!running?(error!=null?knownGood!=null?"恢复上次配置":null:draft!=null?"启动建议":null):
   !everReady?"查看日志":waitForIdle?"取消切换":dirty?"完成后重载":null;
  PlanAction.Visibility=secondary!=null&&!stopping?Visibility.Visible:Visibility.Collapsed;
  PlanAction.IsEnabled=Start.IsEnabled;
  PlanAction.Content=secondary;
  PlanState.Text=error!=null?"请检查配置":stopping?"正在卸载模型":waitForIdle?"等待请求完成":
   dirty?"有配置待应用":running?snap.Ready?"当前方案正在运行":everReady?"正在检查引擎":"正在准备引擎":
   unloadNote!=null?"模型已自动卸载":draft!=null?"准备运行":Models.SelectedItem==null?"尚未选择模型":"需要匹配引擎";
  PlanState.Foreground=error!=null?Red:Accent;
  PlanHint.Text=error??(stopping?"正在释放模型占用的内存和显存。":
   waitForIdle?"队列清空后自动加载新配置，请暂停发送请求。":
   dirty?"当前任务继续使用原配置，完成后可切换到新配置。":
   running&&!everReady?"加载完成后即可对话，取消加载会保留当前方案。":
   running?RunningHint():unloadNote??(draft==null?(Models.SelectedItem==null?"请选择本地模型和对应引擎。":
     detected.Count>0?"查看引擎下拉列表中的适配条件。":"请在引擎管理中安装对应版本。"):
   $"{BrandName(draft.Engine.Kind)}  ·  {draft.ContextK}K 上下文  ·  {draft.Parallel} 路并发"+
   (draft.Engine.Kind=="llama.cpp"?$"\n总上下文预算 {draft.ContextK*draft.Parallel}K，请留意{(draft.Engine.Backend=="CPU"?"内存":"显存")}余量。":
    draft.Engine.Kind=="Basalt"&&draft.Parallel>1?"\n多路共用 KV 缓存，长请求可能排队。":"")));
  if(!running&&error==null&&unloadNote==null&&draft is {Engine.Kind:"Gufo",Draft:"auto"} && Tuning(draft) is {} tune){
   PlanHint.Text+="\n"+(tune.Supported(draft.Engine)?tune.D2!=null?"已匹配 DFlash 2 草稿，启动时自动启用":
    tune.Recommended=="mtp"?"自动使用 MTP，可在启动建议中获取 DFlash 2":"未匹配 DFlash 2，点启动建议查看附件":"版本未核实，沿用引擎默认设置");
  }
  PlanHint.ToolTip=PlanHint.Text;
 }
}
