using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static ModelDock.Ui;
namespace ModelDock;

public partial class Shell {
 TextBox? console,logQuery;
 Button? resizeLog,holdLog;
 TextBlock? logCount;
 bool pause,expandedLog;
 long logVersion,displayedLogVersion=-1;
 void InitLog(){
  var dock=new DockPanel();LogPanel.Child=dock;
  var tools=Columns(0,-1,0,0,0,0,0).At(dock);DockPanel.SetDock(tools,Dock.Top);
  T("运行日志",14,Ink,true).At(tools);
  logQuery=new TextBox{Height=30,MaxWidth=260,HorizontalAlignment=HorizontalAlignment.Left,Width=230,Margin=new(13,0,10,0),ToolTip="输入文字筛选日志",Padding=new(8,2,8,2),FontSize=12}.At(tools,1);
  var hint=T("筛选日志",12,Muted).At(tools,1);hint.IsHitTestVisible=false;hint.HorizontalAlignment=HorizontalAlignment.Left;hint.Margin=new(23,0,0,0);
  logQuery.TextChanged+=(_,_)=>{hint.Visibility=logQuery.Text.Length==0?Visibility.Visible:Visibility.Collapsed;UpdateLog(true);};
  holdLog=B("暂停",()=>{pause=!pause;holdLog!.Content=pause?"继续":"暂停";UpdateLog();},"Link").At(tools,2);
  B("复制",()=>Copy(console!.SelectionLength>0?console.SelectedText:console.Text),"Link").At(tools,3);
  B("导出",()=>{
   try{Directory.CreateDirectory(Store.Logs);var file=Path.Combine(Store.Logs,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".log");File.WriteAllText(file,console!.Text);Open(Store.Logs);}
   catch(Exception ex){Notice(ex.Message);}
  },"Link").At(tools,4);
  resizeLog=B("展开",()=>ResizeLog(!expandedLog),"Link").At(tools,5);
  B("收起",ShowLog,"Link").At(tools,6);
  logCount=T("",12,Muted).At(dock);DockPanel.SetDock(logCount,Dock.Bottom);
  console=new TextBox{Height=double.NaN,VerticalAlignment=VerticalAlignment.Stretch,IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Top,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new("Consolas, Microsoft YaHei UI"),FontSize=12.5,Padding=new(10,7,10,7),Background=Paint("#F5F8F8"),BorderBrush=Line,Margin=new(0,9,0,7)}.At(dock);
 }
 void ResizeLog(bool expand){
  expandedLog=expand;Grid.SetRow(LogPanel,expand?0:2);Grid.SetRowSpan(LogPanel,expand?3:1);
  resizeLog!.Content=expand?"还原":"展开";
 }
 void ShowLog(){
  if(console==null)InitLog();
  bool show=LogPanel.Visibility!=Visibility.Visible;
  LogPanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
  SlotsCard.Visibility=show?Visibility.Collapsed:Visibility.Visible;
  OpenLog.Content=show?"并发详情  ↑":"运行日志  ↑";
  if(show){logTimer.Start();UpdateLog(true);}
  else{logTimer.Stop();ResizeLog(false);RenderTable();}
 }
 void UpdateLog(bool force=false){
  if(console==null||(!force&&(pause||console.SelectionLength>0||!LogPanel.IsVisible||WindowState==WindowState.Minimized)))return;
  var sequence=System.Threading.Interlocked.Read(ref logVersion);
  if(!force&&sequence==displayedLogVersion)return;
  displayedLogVersion=sequence;
  var entries=logs.ToArray();string q=logQuery!.Text.Trim();
  var hits=q.Length==0?entries:entries.Where(x=>x.Contains(q,StringComparison.OrdinalIgnoreCase)).ToArray();
  console.Text=string.Join(Environment.NewLine,hits);console.ScrollToEnd();
  logCount!.Text=$"{hits.Length:N0} / {entries.Length:N0} 行    ·    最多保留 1,200 行     导出当前筛选结果，分享前请检查隐私";
 }
}
