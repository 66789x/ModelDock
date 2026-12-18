using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static ModelDock.Ui;
namespace ModelDock;

public partial class Shell{
 readonly UsageLedger usage;
 int period;
 bool historyReady;
 long visibleRevision=-1;
 DateTime visibleDate;
 DateTimeOffset renderedAt;
 UsageQuantity CountOf(long? value)=>new(value,settings.UsageUnit);
 UsageQuantity TotalOf(UsageEntry entry)=>new(entry.Tokens,settings.UsageUnit,entry.Limited);
 string UsageDetails(UsageEntry entry)=>
  $"总用量  {TotalOf(entry).Detail}\n输入  {CountOf(entry.Input).Detail}\n生成  {CountOf(entry.Output).Detail}";
 string CacheDetails(UsageEntry entry)=>
  $"缓存命中  {CountOf(entry.Cached).Detail}\n可统计输入  {CountOf(entry.PairedInput).Detail}";
 static DateTimeOffset FromPeriod(int p,DateTimeOffset now)=>p switch{1=>now.AddHours(-24),2=>new(now.LocalDateTime.Date.AddDays(-6)),_=>new(now.LocalDateTime.Date)};
 void RefreshUsage(){
  if(!historyReady)return;
  var now=DateTimeOffset.Now;
  bool changed=visibleRevision!=usage.Revision||visibleDate!=now.LocalDateTime.Date;
  if(changed){
   visibleRevision=usage.Revision;visibleDate=now.LocalDateTime.Date;
   var today=UsageEntry.Combine(usage.Between(FromPeriod(0,now),now));
   var amount=TotalOf(today);
   DailyTotal.Text=amount.Number;
   DailyUnit.Text=amount.Unit;
   DailyUsage.ToolTip=UsageDetails(today);
   DailyCache.Text=today.Rate;
   DailyCache.ToolTip=CacheDetails(today);
  }
  if(current==8&&IsVisible&&WindowState!=WindowState.Minimized&&
   ((now-renderedAt).TotalSeconds>=60||reported!=usage.Revision&&(now-renderedAt).TotalSeconds>=4)){
   double offset=(Page.Content is Grid g&&g.Children.OfType<ScrollViewer>().FirstOrDefault() is {} v)?v.VerticalOffset:0;
   var next=UsageView();Page.Content=next;
   next.Children.OfType<ScrollViewer>().First().ScrollToVerticalOffset(offset);
  }
 }
 long reported;
 Grid UsageView(){
  var now=renderedAt=DateTimeOffset.Now;reported=usage.Revision;
  var from=FromPeriod(period,now);
  var data=usage.Between(from,now);var total=UsageEntry.Combine(data);
  var export=B("导出明细",()=>ExportUsage(data));export.IsEnabled=data.Length>0;
  var page=ViewPage("用量报表",out var list,B("刷新",()=>Navigate(8)),export,B("返回运行模型",()=>Navigate(0),"Soft"));
  var nav=Columns(0,0,0,-1,0,0).At(list);nav.Margin=new(0,0,0,14);
  string[] intervals=["今天","近 24 小时","近 7 天"];
  for(int i=0;i<3;i++){
   int p=i;var button=B(intervals[i],()=>{period=p;Navigate(8);},p==period?"Primary":null).At(nav,i);
   button.Margin=new(0,0,9,0);button.Height=32;button.MinWidth=82;
  }
  var range=T($"{from:MM/dd HH:mm}   —   {now:MM/dd HH:mm}    ·    本机时间",12,Muted).At(nav,3);
  range.Margin=new(8,0,12,0);
  T("显示单位",12,Gray,true).At(nav,4).Margin=new(0,0,10,0);
  var units=new Segments{Height=34,Width=234,ToolTip="1 M = 1,000,000 tokens。自动模式下，单项满 100 万时显示 M。"};
  units.Set("自动","Token","M（百万）");units.Index=(int)settings.UsageUnit;
  units.Changed+=i=>{
   settings.UsageUnit=(TokenUnit)i;Persist();
   visibleRevision=-1;
   Navigate(8);
  };
  units.At(nav,5);
  var stats=Columns(-1,13,-1,13,-1,13,-1).At(list);
  void Value(int col,string label,string value,string unit,string hint,string fill,Brush tone,string detail){
   var card=SurfaceCard(stats,new(18,14,14,15),col);var box=new StackPanel();card.Child=box;
   card.ToolTip=detail;
   card.Background=new LinearGradientBrush(((SolidColorBrush)Paint(fill)).Color,Colors.White,50);
   T(label,13,Gray,true).At(box);
   var amount=T(value,27,tone,true);amount.FontFamily=new("Segoe UI Variable Display, Segoe UI");amount.VerticalAlignment=VerticalAlignment.Center;
   if(unit.Length!=0)amount.Inlines.Add(new System.Windows.Documents.Run("  "+unit){FontSize=unit=="M"?17:13});
   new Viewbox{StretchDirection=StretchDirection.DownOnly,Height=43,Child=amount,HorizontalAlignment=HorizontalAlignment.Left}.At(box);
   new Viewbox{StretchDirection=StretchDirection.DownOnly,Height=17,Child=T(hint,12,Muted),HorizontalAlignment=HorizontalAlignment.Left}.At(box);
  }
  var all=TotalOf(total);var prompt=CountOf(total.Input);var generated=CountOf(total.Output);
  Value(0,"总用量",all.Number,all.Unit,total.Requests.HasValue?$"{total.Requests:N0} 次请求":"部分引擎未上报请求数","#DAF5EC",Accent,UsageDetails(total));
  Value(2,"输入",prompt.Number,prompt.Unit,"包含复用的上下文","#E8EFFE",Blue,"输入  "+prompt.Detail);
  Value(4,"生成",generated.Number,generated.Unit,"模型生成的内容","#F0ECFF",Paint("#7053A5"),"生成  "+generated.Detail);
  Value(6,"缓存命中率",total.Rate,"",$"命中 {CountOf(total.Cached).Compact}  /  {CountOf(total.PairedInput).Compact}","#FFF1DC",Paint("#A55A10"),CacheDetails(total));
  var graph=SurfaceCard(list,new(20,15,20,14));graph.Margin=new(0,15,0,15);
  var stack=new StackPanel();graph.Child=stack;
  var head=Columns(-1,0,0).At(stack);
  T(period==2?"每日用量":"分时用量",15,Ink,true).At(head);
  var input=Paint("#85A9E8");var output=Paint("#13947D");
  T("●  输入",12,Blue,true).At(head,1).Margin=new(12,0,18,0);
  T("●  生成",12,Accent,true).At(head,2);
  int count=period==2?7:24;
  var byTime=data.GroupBy(x=>period==2?(x.At.LocalDateTime.Date-from.LocalDateTime.Date).Days:
    period==1?(int)Math.Min(23,Math.Floor((x.At-from).TotalHours)):x.At.LocalDateTime.Hour)
     .ToDictionary(g=>g.Key,g=>UsageEntry.Combine(g));
  var peak=Math.Max(1,byTime.Values.Select(b=>b.Tokens).DefaultIfEmpty().Max());
  var chart=Columns(Enumerable.Repeat(-1d,count).ToArray());chart.Margin=new(0,15,0,0);
  var area=new Grid().At(stack);
  chart.At(area);
  for(int i=0;i<count;i++){
   var col=new StackPanel{Background=Brushes.Transparent}.At(chart,i);
   var bars=new Grid{Height=103,Width=period==2?42:18}.At(col);
   new Border{CornerRadius=new(4),Background=Paint("#F3F6F9")}.At(bars);
   var time=period==2?from.LocalDateTime.AddDays(i):from.AddHours(i).LocalDateTime;
   var t=T(time.ToString(period==2?"MM/dd":period==1?"HH:mm":"HH"),period==1?10:11,Muted).At(col);
   t.HorizontalAlignment=HorizontalAlignment.Center;t.Margin=new(0,7,0,0);
   if(byTime.TryGetValue(i,out var bucket)){
    var pair=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom}.At(bars);
    double scale=103d/peak;
    new Border{Height=(bucket.Output??0)*scale,Background=output,CornerRadius=new(3,3,0,0)}.At(pair);
    new Border{Height=(bucket.Input??bucket.Evaluated??0)*scale,Background=input,CornerRadius=new(0,0,3,3)}.At(pair);
    col.ToolTip=$"{time:MM/dd HH:mm}    命中率 {bucket.Rate}\n{UsageDetails(bucket)}";
   }
  }
  if(data.Length==0)new Border{Background=Paint("#F3FFFFFF"),Padding=new(18,8,18,8),Child=T("暂无记录，完成推理后自动统计",13,Gray,true),CornerRadius=new(8),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}.At(area);
  var body=new StackPanel();SurfaceCard(list,new(20,15,20,15)).Child=body;
  var header=Columns(-1,0).At(body);T("模型明细",15,Ink,true).At(header);
  var source=string.Join("   /   ",data.Select(x=>x.Scope).Distinct());
  var subtitle=T(source.Length>0?source:"仅统计 ModelDock 启动的服务",12,Muted).At(header,1);subtitle.ToolTip=subtitle.Text;subtitle.MaxWidth=720;
  Grid Row()=>Columns(-2.3,-1.48,-.78,-.78,-.78,-.78);
  var headings=Row();headings.Margin=new(11,0,11,0);
  int k=0;foreach(var title in new[]{"模型包","推理引擎","输入","生成","缓存命中","总用量"}){
   var label=T(title,12,Muted,true).At(headings,k);if(k++>=2)label.HorizontalAlignment=HorizontalAlignment.Right;
  }
  new Border{Background=Paint("#F3F6F9"),Height=35,Child=headings,CornerRadius=new(6),Margin=new(0,12,0,0)}.At(body);
  foreach(var summary in data.GroupBy(x=>(x.Model,x.Engine)).Select(x=>UsageEntry.Combine(x)).OrderByDescending(x=>x.Tokens)){
   var line=Row();line.Margin=new(11,0,11,0);
   new Border{Child=line,Height=44,BorderBrush=Line,BorderThickness=new(0,0,0,1)}.At(body);
   string[] values=[summary.Model,summary.Engine,CountOf(summary.Input).Compact,CountOf(summary.Output).Compact,summary.Rate,TotalOf(summary).Compact];
   string requests=summary.Requests?.ToString("N0")??"—";
   line.ToolTip=$"{summary.Model}    {summary.Engine}\n{UsageDetails(summary)}\n{CacheDetails(summary)}\n请求 {requests}    最近 {summary.At:MM/dd HH:mm}";
   for(int i=0;i<values.Length;i++){
    var label=T(values[i],13,i==5?Accent:Gray,i is 0 or 5);
    if(i>=2)new Viewbox{Child=label,Margin=new(5,0,0,0),StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Right}.At(line,i);
    else label.At(line,i).Margin=new(0,0,9,0);
   }
  }
  var note=T("总用量 = 输入 + 生成     ·     命中率按可统计的输入加权     ·     — 表示无数据     ·     ≥ 表示仅有部分计数",12,Muted).At(body);
  note.Margin=new(0,13,0,0);
  return page;
 }
 void ExportUsage(UsageEntry[] data){
  var dialog=new SaveFileDialog{Filter="CSV 文件|*.csv",FileName=$"ModelDock-用量-{DateTime.Now:yyyyMMdd-HHmm}.csv"};
  if(dialog.ShowDialog(this)!=true)return;
  try{
   using(var writer=new StreamWriter(dialog.FileName,false,new UTF8Encoding(true)))WriteUsage(writer,data);
   Notice("已导出用量明细");
  }catch(Exception e){Notice("导出失败  "+e.Message);}
 }
 static void WriteUsage(TextWriter writer,UsageEntry[] data){
  static string Field(string s){
   if(s.TrimStart() is [ '=' or '+' or '-' or '@', .. ])s="'"+s;
   return "\""+s.Replace("\"","\"\"")+"\"";
  }
  writer.WriteLine("采样时间,模型包,推理引擎,输入含缓存,生成,命中,可统计输入,请求数,总用量,计数不完整,范围");
  foreach(var x in data.OrderBy(x=>x.At))
   writer.WriteLine($"{x.At:O},{Field(x.Model)},{Field(x.Engine)},{x.Input},{x.Output},{x.Cached},{x.PairedInput},{x.Requests},{x.Tokens},{x.Limited},{Field(x.Scope)}");
 }
}
