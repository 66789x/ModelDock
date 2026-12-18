using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using Microsoft.Win32;
using static ModelDock.Ui;
namespace ModelDock;
public partial class Shell {
 bool Ask(string title,(string name,FrameworkElement element)[] args,string primary,Func<bool> validate){
  var dialog=new Window{Owner=this,Title=title,Style=(Style)FindResource("Surface"),WindowStartupLocation=WindowStartupLocation.CenterOwner,
    Width=510,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height*.91,ShowInTaskbar=false};
  var list=new StackPanel{Margin=new(25,20,25,22)};
  T(title,18,Ink,true).At(list);
  foreach(var (label,control) in args){
   var row=Columns(134,-1).At(list);row.Margin=new(0,14,0,0);
   T(label,13,Gray,true).At(row);control.At(row,1);
  }
  var errorLabel=T("",13,Red).At(list);errorLabel.Margin=new(0,6,0,0);
  var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,14,0,0)}.At(list);
  var no=B("取消",()=>dialog.DialogResult=false).At(bar);no.IsCancel=true;no.Width=90;
  var ok=B(primary,()=>{if(validate())dialog.DialogResult=true;else errorLabel.Text="请检查输入内容与可选范围。";},"Primary").At(bar);
  ok.Margin=new(12,0,0,0);ok.MinWidth=100;ok.IsDefault=true;
  dialog.Content=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  if(args[0].element is TextBox tb)dialog.Loaded+=(_,_)=>{tb.Focus();tb.SelectAll();};
  return dialog.ShowDialog()==true;
 }
 static ComboBox Dropdown(string[] values,string current)=>new(){ItemsSource=values,SelectedIndex=Math.Max(0,Array.IndexOf(values,current))};
 async void AdvancedOptions(){
  if(draft is not RunPlan p)return;
  var port=new TextBox{Text=p.Port.ToString()};var alias=new TextBox{Text=p.Alias};
  var max=new TextBox{Text=p.MaxTokens.ToString()};var gpu=new TextBox{Text=p.Gpu.ToString()};
  var parallelism=new TextBox{Text=p.Parallel.ToString()};
  var temp=new TextBox{Text=p.Temperature.ToString("0.##")};
  var fit=new CheckBox{Content="按剩余上下文限制生成长度",IsChecked=p.Fit,IsEnabled=p.Engine.Kind=="Basalt"};
  bool gufo=p.Engine.Kind=="Gufo";
  var kv=Dropdown(p.Engine.Kind switch{"Gufo"=>["AUTO"],"Basalt"=>["INT8","FP16","NVFP4"],"Strata"=>["INT8","FP16"],_=>["INT8","FP16","Q4"]},p.KV.ToUpperInvariant());
  string[] labels=["自动","关闭","MTP","DFlash 2"],keys=["auto","off","mtp","dflash2"];
  var draftBox=Dropdown(labels.Take(p.Engine.Kind switch{"Gufo"=>4,"Basalt"=>4,"Strata"=>3,_=>2}).ToArray(),labels[Math.Max(0,Array.IndexOf(keys,p.Draft))]);
  var items=new List<(string,FrameworkElement)>{("本机端口",port),("模型 ID",alias),("GPU 编号",gpu),("并发  1 – 64",parallelism),("KV 缓存",kv)};
  if(gufo){kv.IsEnabled=false;gpu.IsEnabled=false;}
  if(p.Engine.Kind!="llama.cpp")items.Add(("推测解码",draftBox));
  if(fit.IsEnabled)items.Add(("自动适配输出",fit));
  items.Add(("对话最大输出",max));items.Add(("温度  0 – 2",temp));
  if(!Ask("高级参数",items.ToArray(),"应用参数",()=>
    int.TryParse(port.Text,out int a)&&a is >0 and <=65535&&int.TryParse(gpu.Text,out int b)&&b is >=0 and <64&&
    int.TryParse(parallelism.Text,out int count)&&count is >0 and <=64&&
    int.TryParse(max.Text,out int v)&&v is >0 and <=1048576&&double.TryParse(temp.Text,out double t)&&t is >=0 and <=2&&
    System.Text.RegularExpressions.Regex.IsMatch(alias.Text,@"\A[a-zA-Z0-9_.-]{1,100}\z")))return;
  var id=alias.Text;int nextPort=int.Parse(port.Text);
  ccValues[(id,nextPort)]=await Task.Run(()=>host.ReadContextK(id,nextPort));
  if(draft!=p||closing){Notice("当前方案已变化，请重新应用参数");return;}
  var next=p with{Alias=alias.Text,Port=int.Parse(port.Text),Gpu=int.Parse(gpu.Text),Parallel=int.Parse(parallelism.Text),
    KV=((string)kv.SelectedItem).ToLowerInvariant(),Draft=keys[draftBox.SelectedIndex],MaxTokens=int.Parse(max.Text),Temperature=double.Parse(temp.Text),Fit=fit.IsChecked==true};
  SetPlan(next,next==p?settings.Selected:null);
 }
 Grid ViewPage(string header,out StackPanel list,params Button[] actions){
  var page=new Grid{Margin=new(28,22,28,18)};
  page.RowDefinitions.Add(new(){Height=new(55)});page.RowDefinitions.Add(new());
  var title=T(header,23,Ink,true).At(page);title.VerticalAlignment=VerticalAlignment.Top;title.Margin=new(0,3,0,0);
  var tools=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top}.At(page);
  foreach(var action in actions){action.Height=34;action.Margin=new(12,2,0,0);action.At(tools);}
  list=new StackPanel();
  new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}.At(page,0,1);
  return page;
 }
 static Border SurfaceCard(Panel parent,Thickness padding,int col=0,int row=0){
  var card=new Border{Padding=padding};card.SetResourceReference(StyleProperty,"Card");return card.At(parent,col,row);
 }
 static void Divider(Panel target,double space=12)=>new Border{Height=1,Background=Line,Margin=new(0,space,0,space)}.At(target);
 static Border Badge(string text,Brush color, string fill="#EAF5F1"){
  var label=T(text,12,color,true);label.TextTrimming=TextTrimming.CharacterEllipsis;
  return new(){Background=Paint(fill),Child=label,VerticalAlignment=VerticalAlignment.Center,CornerRadius=new(5),Padding=new(8,4,8,4)};
 }
 static Grid Item(Panel panel,string title,string note,params FrameworkElement[] controls){
  var row=Columns(-1,0).At(panel);row.MinHeight=32;
  var desc=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,14,0)}.At(row);
  T(title,13,Ink,true).At(desc).ToolTip=title;
  if(note.Length>0){var sub=T(note,12,Muted).At(desc);sub.Margin=new(0,4,0,0);sub.ToolTip=note;}
  var stack=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center}.At(row,1);
  foreach(var c in controls){c.Margin=new(10,0,0,0);c.At(stack);}
  return row;
 }
 void Open(string path){try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch(Exception ex){Notice(ex.Message);}}
 void ToggleFloat(){
  if(floating!=null){floating.Close();return;}
  floating=new Floating(settings,()=>{Restore();Navigate(0);},()=>((WorkloadController)workloads).AnswerNow());
  floating.Closed+=(_,_)=>{floating=null;FloatToggle.Content="悬浮监控";Persist();};
  if(test!=null)floating.Opacity=0;
  floating.Show();FloatToggle.Content="隐藏监控";Render();
 }
}
