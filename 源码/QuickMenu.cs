using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Path=System.Windows.Shapes.Path;
using WF=System.Windows.Forms;
using static ModelDock.Ui;

namespace ModelDock;

public partial class Shell {
 QuickMenuWindow? quick;
 Action? refreshQuickMenu;
 System.Drawing.Icon? trayIcon;

 void SetupTray(){
  tray.Text=Title;
  tray.Icon=trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??(System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
  tray.MouseClick+=TrayClick;
  BrandArea.MouseRightButtonUp+=(_,e)=>{e.Handled=true;OpenQuickMenu();};
  tray.Visible=true;
 }
 void TrayClick(object? sender,WF.MouseEventArgs e){
  if(closing||closed)return;
  if(e.Button==WF.MouseButtons.Left){quick?.Close();Restore();}
  if(e.Button==WF.MouseButtons.Right)OpenQuickMenu();
 }
 void ReleaseTray(){
  quick?.Close();tray.Visible=false;tray.Dispose();trayIcon?.Dispose();
 }
 void OpenQuickMenu(){
  if(closing||closed||!IsEnabled)return;
  quick?.Close();
  var menu=quick=new QuickMenuWindow();
#if INTEGRATION_TESTS
  if(test!=null){menu.Opacity=0;menu.Topmost=false;menu.ShowActivated=false;menu.IsHitTestVisible=false;}
#endif
  menu.Closed+=(_,_)=>{if(quick==menu){quick=null;refreshQuickMenu=null;}};
  menu.Content=QuickContents(menu.Close);
  menu.OpenAtCursor();
 }

 // Use the existing engine snapshot and render cycle only while the menu is open.
 FrameworkElement QuickContents(Action close){
  var frame=new Border{Padding=new(11,9,11,14),Background=Brushes.Transparent};
  var shell=new Grid();frame.Child=shell;
  new Border{CornerRadius=new(14),Background=Brushes.White,IsHitTestVisible=false,
    Effect=new DropShadowEffect{BlurRadius=11,ShadowDepth=3,Opacity=.20,Direction=270,Color=Color.FromRgb(19,47,55)}}.At(shell);
  var list=new StackPanel();
  var scroll=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
  new Border{Child=scroll,Background=Brushes.White,BorderBrush=Paint("#D6E2E4"),BorderThickness=new(1),CornerRadius=new(14),Padding=new(7)}.At(shell);
  KeyboardNavigation.SetDirectionalNavigation(list,KeyboardNavigationMode.Cycle);
  KeyboardNavigation.SetTabNavigation(list,KeyboardNavigationMode.Cycle);
  static void Rule(Panel panel)=>new Border{Height=1,Margin=new(9,5,9,5),Background=Line}.At(panel);
  void After(Action act){close();act();}
  void Go(int page){Restore();Navigate(page);}
  Button Row(Panel panel,string name,string path,Action click,FrameworkElement? end=null,Brush? tint=null){
   var btn=B(name,click,"Link").At(panel);
   btn.Height=36;btn.Padding=new(11,0,11,0);btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
   AutomationProperties.SetName(btn,name);
   var body=Columns(17,-1,0);btn.Content=body;
   LineIcon(path,15,tint??Paint("#3E5B63")).At(body);
   T(name,13,tint??Ink).At(body,1).Margin=new(12,0,4,0);
   end?.At(body,2);
   return btn;
  }
  var main=new StackPanel().At(list);
  var choices=new StackPanel{Visibility=Visibility.Collapsed}.At(list);
  var heading=Columns(38,-1,0);
  new Border{Child=heading,Background=Paint("#ECF7F4"),CornerRadius=new(9),Padding=new(11,11,10,11),Margin=new(0,0,0,5)}.At(main);
  heading.RowDefinitions.Add(new(){Height=GridLength.Auto});heading.RowDefinitions.Add(new(){Height=GridLength.Auto});
  var logo=new Image{Source=SidebarLogo.Source,Width=32,Height=32,HorizontalAlignment=HorizontalAlignment.Left}.At(heading);
  Grid.SetRowSpan(logo,2);
  T("ModelDock",15,Ink,true).At(heading,1);
  var state=T("",12,Accent,true).At(heading,2);state.MaxWidth=102;
  var live=T("",12,Gray).At(heading,1,1);live.Margin=new(0,3,0,0);Grid.SetColumnSpan(live,2);

  var arrow=LineIcon("M6 3L14 11L6 19",11,Muted);
  Row(main,"打开主窗口","M2 4H22V20H2Z M2 9H22 M8 9V20",()=>After(Restore));
  Row(main,"模型对话",icons[3],()=>After(()=>Go(3)));
  var amount=T("",12,Muted);
  var report=Row(main,"用量报表",icons[4],()=>After(()=>Go(8)),amount);
  var monitor=Row(main,"悬浮监控","M2 4H22V20H2Z M4 13H8L10 9L13 16L16 12H20",()=>After(ToggleFloat),
    T(floating==null?"显示":"隐藏",12,floating==null?Muted:Accent));
  monitor.ToolTip="显示或隐藏置顶的速度和并发监控条";
  Rule(main);
  var currentPlan=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
  var profile=T(settings.Selected??ProfileLabel(draft),12,Muted).At(currentPlan);profile.MaxWidth=126;
  arrow.At(currentPlan).Margin=new(7,0,0,0);
  void Switch(bool profiles){
   main.Visibility=profiles?Visibility.Collapsed:Visibility.Visible;choices.Visibility=profiles?Visibility.Visible:Visibility.Collapsed;
   scroll.ScrollToTop();
   (profiles?choices:main).MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
  }
  Row(main,"运行方案","M2 7L12 2L22 7L12 12Z M2 12L12 17L22 12 M2 17L12 22L22 17",()=>Switch(true),currentPlan);
  Row(choices,"返回快捷菜单","M15 4L7 12L15 20",()=>Switch(false),null,Accent);
  Rule(choices);
  foreach(var (name,p) in settings.Profiles.OrderByDescending(x=>settings.Favorites.Contains(x.Key))){
   bool pinned=settings.Favorites.Contains(name),chosen=name==settings.Selected;
   var row=Row(choices,name,pinned?"M12 2L15 9L22 10L17 15L18 22L12 18L6 22L7 15L2 10L9 9Z":icons[1],
    ()=>After(()=>{Go(0);UseProfile(name);}),chosen?T("已选择",12,Accent):null,chosen?Accent:null);
   if(pinned&&row.Content is Grid content&&content.Children[0] is Path star)star.Fill=star.Stroke=Paint("#DB991D");
   row.ToolTip=$"{name}\n{p.Model.Name}\n{p.Engine}   ·   {p.ContextK}K   ·   {p.Parallel} 路";
  }
  if(settings.Profiles.Count==0)T("还没有保存的运行方案",13,Muted).At(choices).Margin=new(11,14,0,14);
  Rule(choices);
  Row(choices,"管理方案",icons[7],()=>After(()=>{settingTab=2;Go(7);}));
  var api=T("",12,Muted);
  bool copied=false;
  var copy=Row(main,"复制 API 地址","M8 8H20V21H8Z M4 16V3H15",()=>{
   if((active??draft) is not RunPlan plan)return;
   try{Clipboard.SetText(plan.Url+"/v1");api.Text="已复制";api.Foreground=Accent;copied=true;}
   catch{api.Text="请重试";api.Foreground=Red;copied=true;}
  },api);
  var session=poll;
  var startLabel=StartText.Text;
  bool running=active!=null;
  var service=Row(main,startLabel,running?"M5 5H19V19H5Z":icons[0],()=>After(()=>{
   if(closing||closed)return;
   Go(0);
   if(session==poll&&startLabel==StartText.Text&&Start.IsEnabled)_=StartClick();
  }),null,running?Paint("#9E4E2B"):Accent);
  service.ToolTip=running?"仅停止本次加载的模型，保留管理器":"在运行页加载当前配置";
  Rule(main);
  var footer=Columns(-1,1,-1).At(main);
  Row(footer,"系统设置",icons[7],()=>After(()=>{settingTab=0;Go(7);}));
  new Border{Width=1,Height=18,Background=Line}.At(footer,1);
  var quit=Row(footer,"直接退出",PowerLine,()=>After(Exit),null,Paint("#AE3931"));Grid.SetColumn(quit,2);
  quit.ToolTip="关闭 ModelDock 和它启动的引擎";

  void Update(){
   var plan=active??draft;
   state.Text=active==null?"未启动":snap.Ready&&snap.Running>0?"正在生成":snap.State;
   state.Foreground=active==null?Muted:Accent;
   live.Text=active!=null&&snap.Ready?$"{active.Engine.Kind}   {Rate(snap.Speed)}   并发 {snap.Running?.ToString()??"—"}/{snap.Capacity?.ToString()??"—"}":
     plan==null?"尚未选择模型":plan.Model.Name;
   heading.ToolTip=plan==null?null:plan.Model.Name+"\n"+plan.Engine;
   amount.Text=DailyTotal.Text+" "+DailyUnit.Text;
   report.IsEnabled=historyReady;
   copy.IsEnabled=plan!=null;
   copy.ToolTip=plan?.Url+"/v1";
   if(!copied)api.Text=plan==null?"—":$"端口 {plan.Port}";
   service.IsEnabled=Start.IsEnabled&&poll==session&&startLabel==StartText.Text;
  }
  RefreshUsage();Update();refreshQuickMenu=Update;
  return frame;
 }
}

// The notification icon passes physical screen coordinates. Anchor in that monitor's
// work area and measure the menu in DIPs, including on a secondary display.
internal sealed class QuickMenuWindow:Window {
 [DllImport("user32.dll")]
 static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,int x,int y,int width,int height,uint flags);
 System.Drawing.Point point;
 System.Drawing.Rectangle area;
 IntPtr handle;
 bool placed,dismissing;
 public QuickMenuWindow(){
  Title="ModelDock · 快捷菜单";Style=(Style)FindResource("Surface");
  WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
  Width=304;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.Manual;
  AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;
  PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
  Closing+=(_,_)=>dismissing=true;
  // The taskbar and the owner may briefly take focus during a click. Only
  // dismiss if focus actually stayed outside this menu.
  Deactivated+=async(_,_)=>{
   if(dismissing)return;
   await System.Threading.Tasks.Task.Delay(170);
   if(!dismissing&&IsVisible&&!IsActive)Close();
  };
  Closed+=(_,_)=>{placed=false;};
  SizeChanged+=(_,_)=>{if(placed)Position();};
 }
 public void OpenAtCursor(){
  point=WF.Cursor.Position;
  area=WF.Screen.FromPoint(point).WorkingArea;
  handle=new WindowInteropHelper(this).EnsureHandle();
  SetWindowPos(handle,IntPtr.Zero,point.X,point.Y,0,0,0x15);
  MaxHeight=Math.Max(80,area.Height/VisualTreeHelper.GetDpi(this).DpiScaleY);
  placed=true;Show();
  if(IsVisible){Position();if(ShowActivated)Activate();}
 }
 void Position(){
  var scale=VisualTreeHelper.GetDpi(this);
  var location=Anchor(point,area,(int)Math.Ceiling(ActualWidth*scale.DpiScaleX),(int)Math.Ceiling(ActualHeight*scale.DpiScaleY));
  SetWindowPos(handle,IntPtr.Zero,location.X,location.Y,0,0,0x15);
 }
 internal static System.Drawing.Point Anchor(System.Drawing.Point p,System.Drawing.Rectangle r,int w,int h){
  int x=Math.Clamp(p.X-15,r.Left,Math.Max(r.Left,r.Right-w));
  int y=p.Y+h<=r.Bottom?p.Y-8:p.Y-h+10;
  return new(x,Math.Clamp(y,r.Top,Math.Max(r.Top,r.Bottom-h)));
 }
}
