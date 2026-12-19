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
 ComboBox DraftOptions(RunPlan p){
  var options=new ComboBox{MaxDropDownHeight=250};
  void Add(string key,string label,string? missing=null){
   var option=new ComboBoxItem{Content=label+(missing==null?"":" · "+missing),Tag=key,IsEnabled=missing==null};
   if(missing!=null){option.ToolTip=missing;ToolTipService.SetShowOnDisabled(option,true);}
   options.Items.Add(option);
   if(key==p.Draft)options.SelectedItem=option;
  }
  var tune=Tuning(p);
  bool ready=tune?.Supported(p.Engine)==true;
  Add("auto",ready?"自动（推荐 "+StartupAdvisor.DecodeName(tune!.Recommended)+"）":"自动");
  Add("off","关闭");
  if(p.Engine.Kind=="Gufo"){
   if(tune==null){
    // Keep manual selection available for custom names. No speculative default
    // is inferred from a family name alone.
    var family=GufoTuning.FamilyOf(p.Model);
    if(family is GufoTuning.Qwen4 or GufoTuning.Flash)Add("mtp","MTP");
    if(family!=null)Add("dflash2","DFlash 2（手动）");
   }else{
    if(tune.Family is GufoTuning.Qwen4 or GufoTuning.Flash)
     Add("mtp","MTP",tune.Family==GufoTuning.Flash&&tune.Mtp==null?"缺少配套权重":null);
    Add("dflash2","DFlash 2",!ready?"请检查版本":tune.D2==null?"缺少匹配草稿":null);
   }
  }else if(p.Engine.Kind=="Basalt"){
   Add("mtp","MTP");Add("dflash2","DFlash 2");
  }else if(p.Engine.Kind=="Strata")Add("mtp","MTP",p.Model.Mtp==null?"缺少配套权重":null);
  if(options.SelectedIndex<0)options.SelectedIndex=0;
  return options;
 }
 void AdvancedOptions(){
  if(draft is not RunPlan p)return;
  var port=new TextBox{Text=p.Port.ToString()};var alias=new TextBox{Text=p.Alias};
  var max=new TextBox{Text=(p.OutputOverride>0?p.OutputOverride.Value:p.MaxTokens).ToString(),MaxLength=7};
  var gpu=new TextBox{Text=p.Gpu.ToString()};
  var parallelism=new TextBox{Text=p.Parallel.ToString()};
  var temp=new TextBox{Text=p.Temperature.ToString("0.##")};
  var fit=new CheckBox{Content="按剩余上下文缩短超长输出请求",IsChecked=p.Fit,IsEnabled=p.Engine.Kind is "Basalt" or "Strata",
    ToolTip="同时作用于外部调用。关闭时，请求超出剩余上下文可能报错。"};
  bool gufo=p.Engine.Kind=="Gufo";
  var kv=Dropdown(ModelCapabilities.CacheFormats(p).Select(x=>x.ToUpperInvariant()).ToArray(),p.KV.ToUpperInvariant());
  kv.IsEnabled=kv.Items.Count>1;
  var draftBox=DraftOptions(p);
  var automatic=new CheckBox{Content="自动分配每路上下文的 25%",IsChecked=p.OutputOverride==0};
  var output=new StackPanel();
  automatic.At(output);
  max.Margin=new(0,8,0,0);max.At(output);
  var preview=T("",12,Muted).At(output);preview.TextWrapping=TextWrapping.Wrap;preview.Margin=new(0,6,0,0);
  void ShowBudget(){
   bool auto=automatic.IsChecked==true;
   max.IsEnabled=!auto;
   int cap=TokenBudget.Automatic(p.ContextK*1024);
   bool clipped=!auto&&p.OutputOverride>p.MaxTokens&&max.Text==p.OutputOverride.Value.ToString();
   bool invalid=!auto&&!clipped&&(!int.TryParse(max.Text,out cap)||cap<=0||cap>=p.ContextK*1024);
   preview.Foreground=invalid?Red:Muted;
   preview.Text=clipped?$"手动上限超过当前窗口，暂时缩至 {p.MaxTokens:N0} 个 token，放大窗口后恢复。":
    invalid?$"请输入 1 到 {p.ContextK*1024-1} 之间的整数。":
    $"每路 {p.ContextK}K，思考和正文合计最多 {cap:N0} 个 token。若用满，输入与历史可占约 {TokenBudget.Size(p.ContextK*1024-cap)}。"+
    (gufo?"同时设置 GUFO 服务默认值，重载后生效。":"外部 Agent 的输出由客户端设置。");
  }
  string manual=max.Text;
  automatic.Click+=(_,_)=>{
   if(automatic.IsChecked==true){manual=max.Text;max.Text=TokenBudget.Automatic(p.ContextK*1024).ToString();}
   else max.Text=manual;
   ShowBudget();
  };
  max.TextChanged+=(_,_)=>ShowBudget();ShowBudget();
  var items=new List<(string,FrameworkElement)>{("对话输出上限",output)};
  if(fit.IsEnabled)items.Add(("自动适配输出",fit));
  items.AddRange([("温度  0 – 2",temp),("本机端口",port),("模型 ID",alias),("GPU 编号",gpu),("并发  1 – 64",parallelism),("KV 缓存",kv)]);
  if(gufo){kv.IsEnabled=false;gpu.IsEnabled=false;}
  if(p.Engine.Kind!="llama.cpp")items.Add(("推测解码",draftBox));
  if(Tuning(p) is {} tune){
   var panel=new StackPanel();
   T(tune.Supported(p.Engine)?tune.Message+"。"+tune.Notes:"当前版本未核实，请先检查 GUFO 更新。",12,Muted).At(panel).TextWrapping=TextWrapping.Wrap;
   if(tune.D2==null&&tune.Supported(p.Engine)){
    var link=B("获取 DFlash 2 草稿 ↗",()=>Open(tune.FileUrl),"Link").At(panel);
    link.HorizontalAlignment=HorizontalAlignment.Left;link.ToolTip="下载到主模型目录，再回模型仓库点「重新扫描」";
   }
   items.Add(("配置建议",panel));
  }
  if(!Ask("高级参数",items.ToArray(),"应用参数",()=>
    int.TryParse(port.Text,out int a)&&a is >0 and <=65535&&int.TryParse(gpu.Text,out int b)&&b is >=0 and <64&&
    int.TryParse(parallelism.Text,out int count)&&count is >0 and <=64&&
    (automatic.IsChecked==true||int.TryParse(max.Text,out int v)&&v>0&&(v<p.ContextK*1024||v==p.OutputOverride))&&double.TryParse(temp.Text,out double t)&&t is >=0 and <=2&&
    System.Text.RegularExpressions.Regex.IsMatch(alias.Text,@"\A[a-zA-Z0-9_.-]{1,100}\z")))return;
  var target=ProfileTarget;
  if(draft!=p||target!=ProfileTarget||closing){Notice("当前方案已变化，请重新应用参数");return;}
  var next=p with{Alias=alias.Text,Port=int.Parse(port.Text),Gpu=int.Parse(gpu.Text),Parallel=int.Parse(parallelism.Text),
    KV=((string)kv.SelectedItem).ToLowerInvariant(),Draft=(string)((ComboBoxItem)draftBox.SelectedItem).Tag,OutputOverride=automatic.IsChecked==true?0:int.Parse(max.Text),Temperature=double.Parse(temp.Text),Fit=fit.IsChecked==true};
  SetPlan(next,target,editing:true);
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
