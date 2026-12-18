using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ModelDock.Ui;
namespace ModelDock;

internal sealed class Floating:Window{
 readonly StackPanel detail=new(){Margin=new(17,0,17,10),Visibility=Visibility.Collapsed};
 readonly TextBlock speed=T("—",22,Accent,true),busy=T("—",17,Ink,true),queue=T("—",17,Ink,true);
 readonly TextBlock status=T("已停止",14,Muted),engine=T("",14,Muted),memory=T("",14,Muted);
 readonly StackPanel rows=new();
 readonly Button answer,toggle;
 readonly Settings settings;
 public Floating(Settings config,Action restore,Action answerNow){
  settings=config;
  Style=(Style)FindResource("Surface");Title="ModelDock · 悬浮监控";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;
  WindowStartupLocation=WindowStartupLocation.Manual;ShowInTaskbar=false;Topmost=true;ShowActivated=false;
  Width=418;SizeToContent=SizeToContent.Height;
  var root=new StackPanel();Content=new Border{Child=root,BorderBrush=Paint("#CCDAD4"),Background=Brushes.White,BorderThickness=new(1),CornerRadius=new(13)};
  var line=Columns(22,146,1,54,-1,1,51,42,35).At(root);line.Height=57;line.Margin=new(12,0,10,0);
  new System.Windows.Shapes.Ellipse{Width=9,Height=9,Fill=Accent}.At(line);
  new Viewbox{Child=speed,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(5,0,7,0)}.At(line,1);
  foreach(int pos in new[]{2,5})new Border{Background=Line,Height=23,Width=1}.At(line,pos);
  T("并发",14,Muted).At(line,3).HorizontalAlignment=HorizontalAlignment.Center;
  busy.At(line,4);T("排队",14,Muted).At(line,6).HorizontalAlignment=HorizontalAlignment.Center;
  queue.At(line,7);
  toggle=B("⌄",ToggleDetails,"Link").At(line,8);
  toggle.ToolTip="展开 / 收起。右键查看更多操作";
  detail.At(root);
  new Border{Height=1,Background=Line}.At(detail);
  var top=Columns(-1,0).At(detail);top.Height=48;status.At(top);engine.At(top,1);
  rows.At(detail);var foot=Columns(-1,0,0).At(detail);foot.Height=47;
  memory.At(foot);answer=B("对话 · 现在回答",answerNow,"Soft").At(foot,1);answer.Visibility=Visibility.Collapsed;
  B("打开运行页  ›",restore,"Link").At(foot,2).Margin=new(12,0,0,0);
  var menu=ContextMenu=new ContextMenu();
  menu.SetResourceReference(StyleProperty,"DockContextMenu");
  MenuItem Add(string label,string glyph){
   var icon=T(glyph,14,Accent);icon.FontFamily=new("Segoe MDL2 Assets");
   var item=new MenuItem{Header=label,Icon=icon};
   menu.Items.Add(item);return item;
  }
  var home=Add("打开运行页","\uE8A7");
  home.InputGestureText="双击";home.Click+=(_,_)=>restore();
  menu.Items.Add(new Separator());
  var expand=Add("展开详情","\uE70D");expand.Click+=(_,_)=>ToggleDetails();
  var pin=Add("保持置顶","\uE718");pin.IsCheckable=true;pin.IsChecked=Topmost;
  pin.Click+=(_,_)=>Topmost=pin.IsChecked;
  menu.Items.Add(new Separator());
  Add("关闭悬浮监控","\uE711").Click+=(_,_)=>Close();
  menu.Opened+=(_,_)=>{
   bool open=detail.Visibility==Visibility.Visible;
   expand.Header=open?"收起详情":"展开详情";
   ((TextBlock)expand.Icon).Text=open?"\uE70E":"\uE70D";
   pin.IsChecked=Topmost;
  };
  var screen=SystemParameters.WorkArea;
  Left=config.X??screen.Right-Width-25;Top=config.Y??screen.Top+48;
  Loaded+=(_,_)=>Snap();
  MouseLeftButtonDown+=(_,e)=>{
   if(e.ClickCount==2){restore();return;}
   if(e.ButtonState==MouseButtonState.Pressed){DragMove();Snap();}
  };
 }
 void ToggleDetails(){
  bool open=detail.Visibility!=Visibility.Visible;
  detail.Visibility=open?Visibility.Visible:Visibility.Collapsed;
  Width=open?494:418;toggle.Content=open?"︿":"⌄";UpdateLayout();Snap();
 }
 void Snap(){
  var s=SystemParameters.WorkArea;
  Left=Math.Clamp(Left,s.Left,Math.Max(s.Left,s.Right-ActualWidth));Top=Math.Clamp(Top,s.Top,Math.Max(s.Top,s.Bottom-ActualHeight));
  if(Left-s.Left<10)Left=s.Left;if(s.Right-Left-ActualWidth<10)Left=s.Right-ActualWidth;
  settings.X=Left;settings.Y=Top;
 }
 public void Update(RunPlan? active, Snapshot data,string vram,bool canAnswer){
  speed.Text=data.Ready&&data.Running==0&&data.Previous!=null?"上次 "+Rate(data.Previous):active==null?"已停止":data.Speed==null?data.State:Rate(data.Speed);
  speed.FontSize=speed.Text.StartsWith("上次")?16:21;
  busy.Text=(data.Running?.ToString()??"—")+" / "+(data.Capacity?.ToString()??"—");queue.Text=data.Queued?.ToString()??"—";
  status.Text=active?.Model.Family??"尚未加载模型";engine.Text=active?.Engine.ToString()??"";
  rows.Children.Clear();
  foreach(var s in (data.Slots??[]).Take(8)){
   var line=Columns(46,-1,120,110).At(rows);line.Height=42;
   T((s.Id+1).ToString("00"),14,Muted,true).At(line);T(s.Stage,15,s.Stage.Contains("思考")?Blue:Accent,true).At(line,1);
   T(Rate(s.Rate),15,Gray,true).At(line,2);T($"{(s.Prompt+s.Generated)/1024d:N1}K",14,Gray).At(line,3).HorizontalAlignment=HorizontalAlignment.Right;
  }
  memory.Text="显存   "+vram;answer.Visibility=canAnswer?Visibility.Visible:Visibility.Collapsed;
 }
}
