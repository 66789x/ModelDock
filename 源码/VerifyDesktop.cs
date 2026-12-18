#if INTEGRATION_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModelDock;
public partial class Shell {
 // Encode the shared WPF artwork as ICO directory entries for the Windows app host.
 static void WriteBrandIcon(string path,ImageSource source){
  int[] sizes=[16,20,24,32,40,48,64,96,128,256];
  var frames=new List<byte[]>();
  foreach(var size in sizes){
   var visual=new DrawingVisual();
   using(var g=visual.RenderOpen())g.DrawImage(source,new Rect(0,0,size,size));
   var bitmap=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
   var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
   using var stream=new MemoryStream();png.Save(stream);frames.Add(stream.ToArray());
  }
  using var icon=new BinaryWriter(File.Create(path));
  icon.Write((ushort)0);icon.Write((ushort)1);icon.Write((ushort)frames.Count);
  int offset=6+frames.Count*16;
  for(int i=0;i<frames.Count;i++){
   icon.Write((byte)(sizes[i]%256));icon.Write((byte)(sizes[i]%256));icon.Write((ushort)0);
   icon.Write((ushort)1);icon.Write((ushort)32);icon.Write(frames[i].Length);icon.Write(offset);
   offset+=frames[i].Length;
  }
  foreach(var frame in frames)icon.Write(frame);
 }

 async Task CheckDesktopUi(RunPlan p,string log,Func<FrameworkElement,string,Task> shot){
  static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
  static IEnumerable<DependencyObject> Trees(DependencyObject parent){
   for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
    var child=VisualTreeHelper.GetChild(parent,i);
    yield return child;
    foreach(var node in Trees(child))yield return node;
   }
  }
  static Button Find(DependencyObject obj,string text)=>Trees(obj).OfType<Button>().Single(x=>x.Content as string==text||AutomationProperties.GetName(x)==text);
  static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  Need(CaptionLogo.Source==SidebarLogo.Source&&CaptionLogo.Width<SidebarLogo.Width,"caption branding");
  WriteBrandIcon(Path.Combine(Path.GetDirectoryName(log)!,"ModelDock.ico"),SidebarLogo.Source);
  Navigate(7);Frame.UpdateLayout();Click(Find(Page,"关于"));await shot(Frame,"关于");
  Need(Trees(Page).OfType<Image>().Any(i=>i.Source==SidebarLogo.Source),"about image");
  Need(Find(Page,"直接退出").ToolTip!=null,"exit action");
  Click(Find(Page,"运行日志"));Need(current==0&&LogPanel.Visibility==Visibility.Visible,"log link");
  ShowLog();settingTab=0;Navigate(7);await shot(Frame,"系统设置");
  File.AppendAllText(log,"PASS caption / sidebar / about / direct exit / log link\n");

  settings.Selected="日常使用";settings.Profiles["日常使用"]=p;settings.Favorites.Add("日常使用");
  int closedMenus=0;
  void Place(FrameworkElement element,double width){
   element.Measure(new Size(width,double.PositiveInfinity));
   element.Arrange(new Rect(0,0,width,element.DesiredSize.Height));element.UpdateLayout();
  }
  var panel=QuickContents(()=>closedMenus++);
  Place(panel,304);await shot(panel,"托盘-未启动");
  Need(Find(panel,"开始运行").IsEnabled,"start action");
  active=p;everReady=true;snap=new("正在生成",true,96.5,Running:1,Capacity:4,Queued:0);
  Render();
  Need(!Find(panel,"开始运行").IsEnabled,"stale start action");
  panel=QuickContents(()=>closedMenus++);
  Place(panel,304);await shot(panel,"托盘-正在运行");
  Need(Find(panel,"立即停止").IsEnabled&&Find(panel,"复制 API 地址").IsEnabled,"tray running actions");
  Click(Find(panel,"运行方案"));Place(panel,304);await shot(panel,"托盘-方案");
  Need(Find(panel,"日常使用").Visibility==Visibility.Visible,"profile");
  Click(Find(panel,"返回快捷菜单"));Place(panel,304);
  Need(Find(panel,"系统设置").IsEnabled&&Find(panel,"直接退出").IsEnabled&&closedMenus==0,"menu footer");
  active=null;everReady=false;refreshQuickMenu=null;
  foreach(var bounds in new[]{new System.Drawing.Rectangle(0,0,1920,1040),new(-2560,-100,2560,1440)}){
   foreach(var point in new[]{bounds.Location,new System.Drawing.Point(bounds.Right-1,bounds.Bottom+3)}){
    var pos=QuickMenuWindow.Anchor(point,bounds,456,648);
    Need(bounds.Contains(new System.Drawing.Rectangle(pos.X,pos.Y,456,648)),"screen bounds");
   }
  }
  File.AppendAllText(log,"PASS quick panel / status / profiles / start guard / bounds\n");
  var floating=new Floating(settings,()=>{},()=>{});
  var menu=floating.ContextMenu!;
  Place(menu,228);await shot(menu,"悬浮监控菜单");
  var expand=(MenuItem)menu.Items[2];
  Need(expand.Template?.FindName("Row",expand) is Border,"menu style");
  expand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Need(floating.Width==494,"expand details");
  floating.Close();
  Navigate(1);Frame.UpdateLayout();
  var local=Trees(Page).OfType<FrameworkElement>().Select(x=>x.ContextMenu).FirstOrDefault(m=>m!=null);
  Need(local!=null,"local menu");
  Place(local!,242);await shot(local!,"本地模型菜单");
  Need(local!.Items.OfType<MenuItem>().First().Template.FindName("Row",local.Items.OfType<MenuItem>().First()) is Border,"library style");
  File.AppendAllText(log,"PASS monitor menu / expand / library menu\n");
  Hide();
  TrayClick(tray,new(System.Windows.Forms.MouseButtons.Right,1,0,0,0));
  Need(!IsVisible&&quick is { IsVisible:true,ShowInTaskbar:false },"tray opens independently");
  var body=(FrameworkElement)quick!.Content;
  await shot(body,"隐藏窗口-托盘");
  Click(Find(body,"运行方案"));body.UpdateLayout();
  Need(Find(body,"日常使用").IsVisible,"hidden profiles");
  Click(Find(body,"返回快捷菜单"));body.UpdateLayout();
  Need(Find(body,"系统设置").IsVisible,"return to main tray menu");
  quick.Close();Need(quick==null&&refreshQuickMenu==null&&!IsVisible,"hidden cleanup");
  File.AppendAllText(log,"PASS hidden shell / tray right-click handler / profiles / return / disposal\n");
 }
}
#endif
