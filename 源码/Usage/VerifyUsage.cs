#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace ModelDock;
public partial class Shell {
 async Task CheckUsageUnits(RunPlan plan,string log,Func<FrameworkElement,string,Task> shot){
  static void Need(bool ok,string label){if(!ok)throw new Exception(label);}
  static System.Collections.Generic.IEnumerable<DependencyObject> Descend(DependencyObject parent){
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
    var child=VisualTreeHelper.GetChild(parent,i);
    yield return child;
    foreach(var nested in Descend(child))yield return nested;
   }
  }
  void Click(string title){
   Frame.UpdateLayout();
   var b=Descend(Page).OfType<Button>().Single(x=>x.Content as string==title);
   b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Frame.UpdateLayout();
  }
  bool HasText(string text)=>Descend(Page).OfType<TextBlock>().Any(t=>t.Text==text);
  Need(settings.UsageUnit==TokenUnit.Auto,"default unit");
  Need(CountOf(null).Compact=="—"&&CountOf(0).Compact=="0"&&CountOf(999999).Compact=="999,999","auto low");
  Need(CountOf(1000000).Compact=="1.00 M"&&CountOf(1267890).Compact=="1.27 M","auto millions");
  Need(new UsageQuantity(1999999,TokenUnit.Auto,true).Compact=="≥ 1.99 M","limited rounding");
  Need(new UsageQuantity(1,TokenUnit.Millions).Compact=="0.000001 M","one token");
  Need(new UsageQuantity(999999,TokenUnit.Millions).Compact=="0.999999 M","below one million");
  Need(new UsageQuantity(null,TokenUnit.Millions).Detail=="—","missing");
  Need(new UsageQuantity(1000000,TokenUnit.Tokens).Compact=="1,000,000","force tokens");
  File.AppendAllText(log,"PASS auto threshold / tiny values / lower bounds / raw counts\n");
  var now=DateTimeOffset.Now;
  usage.Begin();
  usage.Observe(plan,new(11_977_678,349_324,8_987_654,1_000_123,true,"test","本机 API"),now);
  usage.End();usage.Begin();
  usage.Observe(plan with{Model=plan.Model with{Name="Qwen4  ·  Q4"}},new(18000,676,3456,3,true,"test","本机 API"),now);
  usage.End();
  var revision=usage.Revision;
  Navigate(8);await shot(Frame,"报表-自动");
  Need(DailyTotal.Text=="12.35"&&DailyUnit.Text=="M"&&HasText("12.33 M")&&HasText("18,676"),"auto labels");
  Need(DailyUsage.ToolTip.ToString()!.Contains("12,345,678 tokens"),"exact hover");
  Click("Token");await shot(Frame,"报表-Token");
  Need(DailyTotal.Text=="12,345,678"&&DailyUnit.Text=="tokens"&&HasText("12,327,002"),"tokens labels");
  Click("近 7 天");Click("M（百万）");await shot(Frame,"报表-百万");
  Need(period==2&&DailyUnit.Text=="M"&&HasText("0.018676 M")&&HasText("0.000676 M"),"mixed data");
  Need(usage.Revision==revision,"unit changed ledger");
  var csv=new StringWriter();
  WriteUsage(csv,usage.Between(now,now));
  Need(csv.ToString().Contains(",11977678,349324,8987654,11977678,1000123,12327002,"),"exact CSV");
  PersistNow();Need(Store.Load().UsageUnit==TokenUnit.Millions,"settings reload");
  Click("近 24 小时");Click("刷新");
  Need(HasText("0.018676 M")&&period==1,"period and refresh retain unit");
  Click("返回运行模型");await shot(Frame,"今日用量");
  Need(current==0&&DailyTotal.Text=="12.35"&&DailyUnit.Text=="M","daily unit");
  Navigate(8);Click("自动");Need(settings.UsageUnit==TokenUnit.Auto,"back to auto");
  File.AppendAllText(log,"PASS switch / chart and table / exact hover and CSV / same revision / persistence\n");
  active=plan;everReady=true;snap=new("已就绪",true,0,Running:0,Capacity:4,Queued:0);
  Navigate(7);Click("关于");await shot(Frame,"关于");
  Need(settingTab==4&&HasText(AppVersion)&&TitleVersion.Text==AppVersion&&Title=="ModelDock 模型管理器 "+AppVersion,"about version");
  Need(CaptionBrand.TranslatePoint(new Point(CaptionBrand.ActualWidth,0),Frame).X<MiniStatus.TranslatePoint(new Point(0,0),Frame).X,"caption overlap");
  active=null;everReady=false;
  File.AppendAllText(log,"PASS about / title version / title margins\n");
 }
 static void CheckLedger(RunPlan plan,string log){
  var home=Directory.CreateDirectory(Path.Combine(Store.Data,"ledger-test")).FullName;
  void Warn(string s)=>throw new Exception(s);
  var x=new UsageLedger(home,Warn);
  DateTimeOffset now=new(DateTime.Now.Date.AddHours(12));
  var a=now.AddHours(-18);var b=now.AddHours(-1);
  var item=new CompletionStats(60,15,12,0,0,0,0,"stop");
  UsageTotals Count(long? i,long? o,long? c,long? r,long? e=null)=>new(i,o,c,r,true,"test","test",e);
  void Check(DateTimeOffset start,long tokens,string rate){
   var result=UsageEntry.Combine(x.Between(start,now));
   if(result.Tokens!=tokens||result.Rate!=rate)throw new Exception("Usage "+result+" expected "+tokens+" / "+rate);
  }
  x.Begin();x.Observe(plan,Count(0,0,0,0),a);x.Reply(plan,item,a);
  Check(a,72,"25%");
  x.Observe(plan,Count(100,20,60,2),a);x.Reply(plan,item,a);
  x.Observe(plan,Count(100,20,60,2),a);x.Observe(plan,null,a);
  x.Observe(plan,Count(140,24,70,3),b);
  Check(FromPeriod(0,now),44,"25%");Check(FromPeriod(1,now),164,"50%");
  x.Begin();x.Reply(plan,item,b);
  x.Close();x=new(home,Warn);x.Read(now.LocalDateTime);
  Check(FromPeriod(0,now),116,"25%");
  x.Begin();x.Observe(plan,Count(null,2,null,null,100),now);
  Check(now,102,"—");x.Observe(plan,Count(160,10,40,null,120),now);
  Check(now,170,"25%");x.Observe(plan,Count(10,2,0,null,10),now);Check(now,182,"23.5%");
  x.Close();
  File.AppendAllText(log,"PASS daily / rolling / weighted cache / restart / duplicate / source upgrade / reset / partial metrics\n");
 }
}
#endif
