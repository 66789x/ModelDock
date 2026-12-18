using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
namespace ModelDock;

static class Ui {
 public static Brush Paint(string x){var b=(SolidColorBrush)new BrushConverter().ConvertFrom(x)!;b.Freeze();return b;}
 public static readonly Brush Accent=Paint("#087767"),Ink=Paint("#182331"),Muted=Paint("#627184"),Line=Paint("#DFE5EB"),Red=Paint("#B34C26"),Gray=Paint("#42515A"),Pale=Paint("#DDF2EE"),Blue=Paint("#486DA0");
 public static TextBlock T(string text,double size=13, Brush? color=null,bool bold=false)=>new(){Text=text,FontSize=size,Foreground=color??Ink,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
 public static Button B(string label,Action action,string? key=null){
  var b=new Button{Content=label,VerticalAlignment=VerticalAlignment.Center}; if(key!=null)b.SetResourceReference(FrameworkElement.StyleProperty,key);
  b.Click+=(_,_)=>action(); return b;
 }
 public static T At<T>(this T item,Panel panel,int col=0,int row=0) where T:UIElement{Grid.SetColumn(item,col);Grid.SetRow(item,row);panel.Children.Add(item);return item;}
 public static Grid Columns(params double[] widths){
  var g=new Grid();foreach(double w in widths)g.ColumnDefinitions.Add(new(){Width=w==0?GridLength.Auto:w<0?new(-w,GridUnitType.Star):new(w)});return g;
 }
 public static string Num(double? n,string f="N1")=>n is double d && double.IsFinite(d) && d>=0 ? d.ToString(f,CultureInfo.InvariantCulture):"—";
 public static string Rate(double? n)=>n.HasValue?Num(n)+" tok/s":"—";
 public static string GpuLabel(string s)=>s.Replace("NVIDIA GeForce ","").Replace("AMD Radeon(TM) ","Radeon ");
}

public sealed class Segments:Border{
 readonly UniformGrid group=new(){Rows=1};
 int selected=-1;
 public event Action<int>? Changed;
 public int Index {get=>selected;set{
  selected=value;
  for(int i=0;i<group.Children.Count;i++){
   var b=(Button)group.Children[i];bool active=i==value;
   b.Background=active?Brushes.White:Brushes.Transparent;b.Foreground=active?Ui.Accent:Ui.Gray;
   b.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;b.BorderBrush=active?Ui.Paint("#CBDBD6"):Brushes.Transparent;
  }
 }}
 public Segments(){Background=Ui.Paint("#F0F3F6");CornerRadius=new(7);Padding=new(2);Child=group;}
 public void Set(params string[] values){
  group.Children.Clear();
  for(int i=0;i<values.Length;i++){
   int n=i;var b=Ui.B(values[i],()=>{if(Index!=n){Index=n;Changed?.Invoke(n);}});
   b.VerticalAlignment=VerticalAlignment.Stretch;b.Padding=new(1);b.FontSize=13;group.Children.Add(b);
  }
  Index=0;
 }
}
public sealed class Meter:FrameworkElement {
 public Brush Color{get;set;}=Ui.Accent;
 double p;
 public void Set(double fraction){double v=Math.Clamp(fraction,0,1);if(Math.Abs(v-p)<.0001)return;p=v;InvalidateVisual();}
 static readonly Brush track=Ui.Paint("#E5EBF1");
 protected override void OnRender(DrawingContext dc){
  double h=ActualHeight;
  dc.DrawRoundedRectangle(track,null,new Rect(0,0,ActualWidth,h),h/2,h/2);
  if(p>0)dc.DrawRoundedRectangle(p>.95?Ui.Red:p>.85?Brushes.DarkGoldenrod:Color,null,new Rect(0,0,ActualWidth*p,h),h/2,h/2);
 }
}
public sealed class SpeedGraph:FrameworkElement{
 readonly Queue<(long time,double? value)> samples=new();
 public void Push(double? val){
  long now=Environment.TickCount64;
  samples.Enqueue((now,val));
  while(samples.Count>0 && (now-samples.Peek().time>60000 || samples.Count>124))samples.Dequeue();
  if(IsVisible)InvalidateVisual();
 }
 public void Clear(){samples.Clear();InvalidateVisual();}
 readonly Typeface face=new("Segoe UI");
 readonly Pen grid=new(Ui.Paint("#E9EDE9"),1),trace=new(Ui.Accent,2.5){LineJoin=PenLineJoin.Round};
 readonly LinearGradientBrush shade=new(Color.FromArgb(55,24,157,123),Color.FromArgb(1,24,157,123),90);
 protected override void OnRender(DrawingContext dc){
  double w=ActualWidth-43,h=ActualHeight-35;
  if(w<20||h<18)return;
  double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
  void Text(string s,double x,double y,double alignment=0){
   var ft=new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,face,12,Ui.Muted,dpi);
   dc.DrawText(ft,new Point(x-ft.Width*alignment,y-ft.Height/2));
  }
  double peak=samples.Count==0?0:samples.Max(x=>x.value??0);
  double max=peak<=0?300:Math.Max(3,Math.Ceiling(peak/(peak<60?3:30))*(peak<60?3:30));
  for(int i=0;i<=3;i++){double y=9+i*h/3;dc.DrawLine(grid,new Point(0,y),new Point(w,y));Text((max*(3-i)/3).ToString("0"),ActualWidth,y,1);}
  for(int i=0;i<=4;i++)Text(i==0?"60 秒前":i==4?"现在":(60-i*15).ToString(),i*w/4,h+26,i==0?0:i==4?1:.5);
  if(peak==0&&!samples.Any(x=>x.value!=null)){Text("等待生成 · 最近 60 秒",w*.5,h*.5+9,.5);return;}
  long now=Environment.TickCount64;var pts=new List<Point>();
  void Flush(){
   if(pts.Count<1)return;
   if(pts.Count>1){
    var g=new StreamGeometry();
    using(var ctx=g.Open()){ctx.BeginFigure(pts[0],true,false);ctx.PolyLineTo(pts,true,true);ctx.LineTo(new(pts[^1].X,h+9),false,false);ctx.LineTo(new(pts[0].X,h+9),false,false);}
    g.Freeze();dc.DrawGeometry(shade,null,g);
    var path=new StreamGeometry();using(var line=path.Open()){line.BeginFigure(pts[0],false,false);line.PolyLineTo(pts,true,true);}path.Freeze();dc.DrawGeometry(null,trace,path);
   }
   dc.DrawEllipse(Ui.Accent,new Pen(Brushes.White,1),pts[^1],4,4);pts.Clear();
  }
  long? last=null;
  foreach(var (time,v) in samples){if(last!=null&&time-last>4300)Flush();last=time;if(v==null){Flush();continue;}pts.Add(new(Math.Max(0,w*(1-(now-time)/60000d)),9+h*(1-Math.Min(1,v.Value/max))));}Flush();
 }
}
