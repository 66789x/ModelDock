#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace ModelDock;
public partial class Shell {
 void CheckIdle(string log){
  static void Need(bool ok,string reason){if(!ok)throw new Exception(reason);}
  const long four=4*60*60*1000;
  var clock=new IdleWindow();
  var u=new UsageTotals(100,30,10,3,true,"test","test");
  var rest=new Snapshot("已就绪",true,Running:0,Capacity:4,Queued:0,Slots:[],Usage:u);
  bool Due(long time,Snapshot? sample=null,bool busy=false,bool enabled=true)=>clock.Observe(sample??rest,busy,enabled,240,time);
  Need(settings.IdleUnloadEnabled&&settings.IdleUnloadMinutes==240&&IdleCheck.IsChecked==true,"4 h default");
  Need(!Due(0)&&!Due(four-1)&&Due(four),"4 h boundary");
  foreach(var blocked in new[]{rest with{Ready=false},rest with{Running=1},rest with{Queued=1},
    rest with{Queued=null},rest with{Running=null},rest with{Usage=null},rest with{Slots=[new(0,"回答中",6,1,8192,1)]}}){
   clock.Reset();Need(!Due(0)&&!Due(four,blocked)&&!Due(four+1)&&Due(2*four+1),"busy/unknown");
  }
  clock.Reset();Need(!Due(0)&&!Due(four,busy:true)&&!Due(four+1)&&!Due(2*four+1,enabled:false)&&!Due(3*four),"local work / disabled");
  clock.Reset();
  var changed=rest with{Usage=u with{Requests=4}};
  Need(!Due(0)&&!Due(four-1,changed)&&!Due(four,changed)&&Due(2*four-1,changed),"external request reset");
  clock.Reset();
  var llama=rest with{Usage=u with{Requests=null,Complete=false}};
  Need(!Due(0,llama)&&!Due(four,llama with{Usage=llama.Usage! with{Generated=31}}),"llama token counters");
  IdleSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  Frame.UpdateLayout();
  Need(current==7&&settingTab==0,"settings shortcut");
  static System.Collections.Generic.IEnumerable<DependencyObject> Children(DependencyObject parent){
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
    var child=VisualTreeHelper.GetChild(parent,i);
    yield return child;
    foreach(var node in Children(child))yield return node;
   }
  }
  var fields=Children(Page).ToList();
  var hours=fields.OfType<TextBox>().Single(t=>AutomationProperties.GetName(t)=="空闲小时数");
  var minutes=fields.OfType<TextBox>().Single(t=>AutomationProperties.GetName(t)=="空闲分钟数");
  var apply=fields.OfType<Button>().Single(b=>b.Content as string=="应用");
  var toggle=fields.OfType<CheckBox>().Single(b=>AutomationProperties.GetName(b)=="空闲后自动卸载模型");
  Need(hours.Text=="4"&&minutes.Text=="00"&&toggle.IsChecked==true&&!apply.IsEnabled,"settings defaults");
  void TryTime(string h,string m,int expected){
   hours.Text=h;minutes.Text=m;
   Need(apply.IsEnabled,"time edited");
   apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Need(settings.IdleUnloadMinutes==expected,"time validation "+h+"h "+m+"m");
  }
  TryTime("0","00",240);TryTime("0","60",240);TryTime("168","01",240);
  TryTime("168","00",10080);TryTime("0","01",1);TryTime("1","15",75);
  toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
  Navigate(0);
  Need(IdleCheck.IsChecked==false,"settings toggle");
  Store.Save(settings);
  var saved=Store.Load();Need(!saved.IdleUnloadEnabled&&saved.IdleUnloadMinutes==75,"persist settings");
  IdleCheck.IsChecked=true;IdleCheck.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
  Need(settings.IdleUnloadEnabled&&IdleCheck.Content.ToString()!.Contains("1 小时 15 分钟"),"linked checkbox");
  SetIdleUnload(true,240);
  var original=draft!;
  Need(StartText.Text=="开始运行","start label");
  active=original;everReady=true;snap=rest;Render();
  Need(StartText.Text=="立即停止"&&PlanState.Text=="当前方案正在运行"&&!PlanAction.IsVisible,"stop label");
  Edit(x=>x with{Parallel=x.Parallel==4?2:4});
  Need(PlanAction.Content as string=="完成后重载"&&StartText.Text=="立即停止","reload separate");
  PlanClick();Need(waitForIdle&&pending==draft,"pending switch");
  PlanClick();Need(!waitForIdle&&pending==null,"cancel switch");
  active=null;everReady=false;snap=new("未启动");SetPlan(original,null);
  File.AppendAllText(log,"PASS 4h boundary / active / queued / unknown / short external / persistence / one main action / switch cancel\n");
 }

 async Task VerifyUnload(string log,Func<FrameworkElement,string,Task> shot){
  using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(4));
  var ct=budget.Token;
  void Record(string line)=>File.AppendAllText(log,$"{DateTime.Now:HH:mm:ss} {line}\n");
  var engine=engines.First(e=>e.Kind=="Basalt"&&e.Version=="0.8.0");
  ChooseModel(models.First(m=>m.Kind=="Basalt"&&m.Variant.Contains("SC117")),engine);
  SetPlan(draft! with{Port=19887,Parallel=4,ContextK=256,KV="nvfp4",Vision="dynamic",Draft="dflash2",MaxTokens=8192,FollowCC=false},null);
  SetIdleUnload(true,1);
  try{
   Record("Starting 1 minute trial");
   await StartClick();
   while(!snap.Ready&&active!=null)await Task.Delay(250,ct);
   if(active is not RunPlan plan)throw new Exception(error??"start failed");
   Record($"Ready active={snap.Running} queue={snap.Queued} counter={snap.Usage?.Requests}");
   await shot(Frame,"空闲计时");
   await Task.Delay(12000,ct);
   if(idleWindow.Remaining(Environment.TickCount64,1) is not TimeSpan t||t.TotalSeconds>52)
    throw new Exception($"timer not advancing {snap}");
   var reply=await LocalCompletions.StreamAsync(plan.Port,plan.Alias,[new PromptTurn("user","Give one short sentence about spring.")],"none",40,0,false,null,ct);
   long last=Environment.TickCount64;
   Record($"Short API request finished, generated={reply.Generated}");
   while(active!=null){
    await Task.Delay(300,ct);
    if(stopping&&Environment.TickCount64-last<58000)throw new Exception("short request did not restart timer");
   }
   long elapsed=Environment.TickCount64-last;
   if(elapsed<59000||elapsed>85000||host.Alive||unloadNote==null||StartText.Text!="开始运行")throw new Exception($"bad unload {elapsed} {snap}");
   Record($"PASS API reset + real idle unload {elapsed} ms; process ended");
   await shot(Frame,"自动卸载");
  }finally{
   if(active!=null)await Stop();
   File.WriteAllLines(Path.Combine(Path.GetDirectoryName(log)!,"engine.log"),logs);
  }
 }
}
#endif
