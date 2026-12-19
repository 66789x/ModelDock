using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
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
