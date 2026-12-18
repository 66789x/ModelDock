using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path=System.Windows.Shapes.Path;
using static ModelDock.Ui;

namespace ModelDock;

public partial class Shell {
 const string PowerLine="M12 2V12 M6.2 5.5 A9 9 0 1 0 17.8 5.5";
 static Path LineIcon(string data,double size,Brush brush)=>new(){
  Data=Geometry.Parse(data),Stroke=brush,StrokeThickness=1.65,StrokeStartLineCap=PenLineCap.Round,
  StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Width=size,Height=size,
  Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center
 };
 Button ExitButton(){
  var button=B("直接退出",Exit,"StopAction");
  var group=new StackPanel{Orientation=Orientation.Horizontal};
  var tone=Paint("#AF3932");
  LineIcon(PowerLine,15,tone).At(group);
  T("直接退出",13,tone,true).At(group).Margin=new(8,0,0,0);
  button.Content=group;button.Padding=new(15,0,15,0);
  button.ToolTip="关闭 ModelDock 和它启动的引擎，不保留在托盘";
  AutomationProperties.SetName(button,"直接退出");
  return button;
 }

 // One static vector illustration, shared between visits. No animation or image assets.
 static readonly Lazy<DrawingBrush> WaveArtwork=new(()=>{
  var art=new DrawingGroup();
  using(var dc=art.Open()){
   dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,710,164));
   for(int row=0;row<=36;row++){
    double t=row/36d;
    var stroke=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0)};
    stroke.GradientStops.Add(new(Color.FromArgb(0,14,144,125),0));
    stroke.GradientStops.Add(new(Color.FromArgb(65,17,164,145),.32));
    stroke.GradientStops.Add(new(Color.FromArgb(145,12,138,123),.75));
    stroke.GradientStops.Add(new(Color.FromArgb(76,70,174,171),1));
    var g=new StreamGeometry();
    using(var line=g.Open()){
     line.BeginFigure(new(0,68+t*68),false,false);
     line.BezierTo(new(115,76+82*t),new(180,155-88*t),new(270,100-23*t),true,true);
     line.BezierTo(new(360,45+42*t),new(380,33+118*t),new(460,111-19*t),true,true);
     line.BezierTo(new(540,189-156*t),new(554,-25+115*t),new(626,36+44*t),true,true);
     line.BezierTo(new(678,82-4*t),new(697,69+74*t),new(710,73+77*t),true,true);
    }
    dc.DrawGeometry(null,new Pen(stroke,1.1),g);
   }
  }
  var brush=new DrawingBrush(art){Stretch=Stretch.Fill};brush.Freeze();return brush;
 });

 void AboutSettings(Panel list){
  string system=RuntimeInformation.OSDescription+"   "+RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
  string runtime=RuntimeInformation.FrameworkDescription+"   "+RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
  var sheet=SurfaceCard(list,new(0));sheet.CornerRadius=new(14);
  var body=new StackPanel();sheet.Child=body;
  var hero=new Grid{Height=164};
  var wash=new LinearGradientBrush(Color.FromRgb(247,252,251),Color.FromRgb(213,244,237),6);
  new Border{Background=wash,CornerRadius=new(13,13,0,0),Child=hero}.At(body);
  var art=Columns(-.36,-.64).At(hero);
  new Border{Background=WaveArtwork.Value,CornerRadius=new(0,13,0,0),IsHitTestVisible=false}.At(art,1);
  var brand=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(36,0,0,0)}.At(hero);
  new Image{Source=SidebarLogo.Source,Width=70,Height=70,Margin=new(0,0,21,0)}.At(brand);
  var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center}.At(brand);
  var name=new StackPanel{Orientation=Orientation.Horizontal}.At(text);
  var word=T("ModelDock",31,Ink,true).At(name);word.FontFamily=new("Segoe UI Variable Display, Segoe UI");word.FontWeight=FontWeights.Bold;
  Badge(AppVersion,Accent,"#D4EFE8").At(name).Margin=new(13,5,0,0);
  T("模型管理器    ·    Windows 便携版",14,Gray).At(text).Margin=new(1,5,0,0);
  Divider(body,0);
  var columns=Columns(-1,1,-1).At(body);columns.Margin=new(0,26,0,28);
  new Border{Background=Line}.At(columns,1);
  StackPanel Section(int col,string title){
   var panel=new StackPanel{Margin=new(32,0,32,0)}.At(columns,col);
   var head=Columns(-1,0).At(panel);head.Height=36;
   T(title,16,Ink,true).At(head);
   if(col==0){
    var copy=B("复制版本信息",()=>Copy($"{Title}\n{system}\n{runtime}"),"Soft").At(head,1);
    copy.Padding=new(11,6,11,6);
   }
   return panel;
  }
  var env=Section(0,"运行环境");
  void Detail(string field,string value,string icon){
   Divider(env,9);
   var row=Columns(28,87,-1).At(env);row.Height=49;
   LineIcon(icon,16,Muted).At(row).HorizontalAlignment=HorizontalAlignment.Left;
   T(field,13,Gray).At(row,1);
   var v=T(value,13,Ink,true).At(row,2);v.HorizontalAlignment=HorizontalAlignment.Right;v.ToolTip=value;
  }
  Detail("操作系统",$"Windows {RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}    ·    Build {Environment.OSVersion.Version.Build}",
   "M2 2H10V10H2Z M14 2H22V10H14Z M2 14H10V22H2Z M14 14H22V22H14Z");
  Detail("运行时",runtime,"M7 6L1 12L7 18 M17 6L23 12L17 18 M14 3L10 21");
  Detail("推理设备",info==null?"检测中":GpuLabel(info.Gpu),icons[2]);

  var shortcuts=Section(2,"快捷访问");
  void Shortcut(string title,string hint,string icon,Action open){
   Divider(shortcuts,9);
   var link=B(title,open,"Link").At(shortcuts);link.HorizontalContentAlignment=HorizontalAlignment.Stretch;
   link.Height=49;link.Padding=new(6,0,10,0);link.ToolTip=hint;AutomationProperties.SetName(link,title);
   var line=Columns(35,-1,20);link.Content=line;
   LineIcon(icon,17,Accent).At(line).HorizontalAlignment=HorizontalAlignment.Left;
   var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center}.At(line,1);
   T(title,13,Ink,true).At(labels);
   T(hint,12,Muted).At(labels).Margin=new(0,3,0,0);
   LineIcon("M6 3L14 11L6 19",11,Muted).At(line,2);
  }
  Shortcut("程序目录",Store.Root,"M2 6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z M2 10H22",()=>OpenFolder(Store.Root));
  Shortcut("配置与记录",Store.Data,icons[7],()=>OpenFolder(Store.Data));
  Shortcut("运行日志","查看本次运行的引擎日志","M2 4H22V20H2Z M6 9L10 12L6 15 M13 15H17",()=>{Navigate(0);if(!LogPanel.IsVisible)ShowLog();});
 }
}
