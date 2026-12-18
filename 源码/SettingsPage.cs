using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell {
 int settingTab;
 static StackPanel Sheet(Panel parent,string header,string glyph,Brush tone,string fill,string? annotation=null){
  var card=SurfaceCard(parent,new(20,16,20,18));card.Margin=new(0,0,0,16);
  var body=new StackPanel();card.Child=body;
  var top=Columns(0,-1,0).At(body);
  var mark=T(glyph,15,tone);mark.FontFamily=new("Segoe MDL2 Assets");mark.HorizontalAlignment=HorizontalAlignment.Center;
  new Border{Background=Paint(fill),Child=mark,Width=30,Height=30,CornerRadius=new(8)}.At(top);
  T(header,15,Ink,true).At(top,1).Margin=new(10,0,0,0);
  if(annotation!=null)T(annotation,12,Muted).At(top,2);
  Divider(body,13);return body;
 }
 CheckBox Toggle(string label,bool initial,Action<bool> set){
  var x=new CheckBox{IsChecked=initial,VerticalAlignment=VerticalAlignment.Center,Style=(Style)FindResource("Switch"),ToolTip=label};
  System.Windows.Automation.AutomationProperties.SetName(x,label);
  x.Click+=(_,_)=>{set(x.IsChecked==true);Persist();};return x;
 }
 FrameworkElement SettingsView(){
  var page=ViewPage("系统设置",out var list,ExitButton());
  var tabs=new StackPanel{Orientation=Orientation.Horizontal};
  new Border{BorderBrush=Line,BorderThickness=new(0,0,0,1),Child=tabs,Margin=new(0,0,0,17)}.At(list);
  string[] labels=["常规","模型库","我的方案","语音输入","关于"];
  for(int i=0;i<labels.Length;i++){
   int index=i;bool currentTab=settingTab==i;
   var link=B(labels[i],()=>{settingTab=index;Navigate(7);},"Link");
   link.MinWidth=86;link.Height=35;link.Foreground=currentTab?Accent:Gray;link.FontSize=14;
   link.FontWeight=currentTab?FontWeights.SemiBold:FontWeights.Normal;
   new Border{Child=link,BorderThickness=new(0,0,0,2),BorderBrush=currentTab?Accent:Brushes.Transparent,Margin=new(0,0,10,0)}.At(tabs);
  }
  if(settingTab==0){
   var general=Sheet(list,"启动与窗口","\uE737",Accent,"#E5F6F1");
   Item(general,"关闭窗口时最小化到托盘","保留正在运行的模型和下载任务",Toggle("最小化到托盘",settings.Tray,b=>{settings.Tray=b;ApplySide();}));
   Divider(general);
   Item(general,"启动时显示悬浮监控","记住悬浮条在屏幕上的位置",Toggle("启动时显示悬浮监控",settings.Mini,b=>settings.Mini=b));
   IdleSettingsRow(general);
   var files=Sheet(list,"程序位置","\uE8B7",Blue,"#EBF2FC");
   var resetEngines=B("恢复默认",async()=>await SetEngineRoot(DefaultFolders.Engines),"Link");
   resetEngines.Visibility=settings.EngineRoot.Equals(DefaultFolders.Engines,StringComparison.OrdinalIgnoreCase)?Visibility.Collapsed:Visibility.Visible;
   Item(files,"默认引擎总目录",settings.EngineRoot,B("打开",()=>OpenFolder(settings.EngineRoot),"Link"),resetEngines,B("更改总目录",PickEngineRoot));
   Divider(files);
   Item(files,"模型与下载",library.DownloadFolder,B("模型库设置  →",()=>{settingTab=1;Navigate(7);},"Soft"));
   Divider(files);
   Item(files,"配置与记录",Store.Data,B("打开目录",()=>OpenFolder(Store.Data)));
   Divider(files);
   var cache=Store.Temp;
   var size=T("正在统计…",13,Ink,true);
   size.ToolTip=cache;
   size.Loaded+=async(_,_)=>{
    try{size.Text=LibraryController.Size(await Task.Run(()=>Store.CacheSize(cache)));}
    catch(Exception e)when(e is IOException or UnauthorizedAccessException){size.Text="暂时无法统计";}
   };
   Item(files,"本机运行缓存","统计本机缓存目录内的文件大小。模型、引擎目录和显存另计。",size,B("打开缓存",()=>OpenFolder(cache)));
   var footer=Columns(-1,0).At(list);footer.Margin=new(5,1,5,0);
   T("ModelDock   "+AppVersion,12,Muted).At(footer);
   T("本机模式     127.0.0.1",12,Accent,true).At(footer,1);
  }else if(settingTab==1){
   var locations=Sheet(list,"扫描位置","\uE8B7",Accent,"#E2F6F1","移除位置会保留原文件");
   Item(locations,"自动发现模型","启动时扫描所有位置。开启后文件发生变化时也会刷新。",Toggle("文件变化后自动扫描",settings.WatchModels,b=>{settings.WatchModels=b;WatchPaths();if(b)_=Refresh();}));
   Divider(locations);
   library.LocationSettings().At(locations);
   var downloads=Sheet(list,"下载位置","\uE896",Blue,"#EAF2FF");
   var destination=library.DownloadFolder;
   var resetDownloads=B("恢复默认",()=>{library.SetDownloadFolder("");Navigate(7);Notice("新下载使用程序旁的 models 目录，已有文件保留原位");},"Link");
   resetDownloads.Visibility=destination.Equals(DefaultFolders.Models,StringComparison.OrdinalIgnoreCase)?Visibility.Collapsed:Visibility.Visible;
   Item(downloads,"新模型保存到",destination,B("打开",()=>OpenFolder(destination),"Link"),resetDownloads,B("更改目录",()=>{
    var dialog=new OpenFolderDialog{Title="选择模型下载目录",InitialDirectory=destination};
    if(dialog.ShowDialog(this)!=true)return;
    try{library.SetDownloadFolder(dialog.FolderName);Navigate(7);Notice("已更新下载位置，已存在的文件保留原位");}catch(Exception e){Notice(e.Message);}
   }));
   var online=Sheet(list,"模型仓库","\uE774",Paint("#7254BB"),"#F1ECFD","访问密钥");
   Credentials(online);
  }else if(settingTab==3){VoiceSettings(list);
  }else if(settingTab==4){AboutSettings(list);
  }else{
   var profiles=Sheet(list,"运行方案","\uE8F1",Accent,"#E4F5F0",settings.Profiles.Count+" 个方案");
   if(settings.Profiles.Count==0){
    var empty=new StackPanel{Margin=new(0,38,0,46),HorizontalAlignment=HorizontalAlignment.Center}.At(profiles);
    T("保存常用配置，下次直接切换",15,Ink,true).At(empty);
    var b=B("去运行页另存为方案",()=>Navigate(0),"Soft").At(empty);b.HorizontalAlignment=HorizontalAlignment.Center;b.Margin=new(0,18,0,0);
   }
   int n=0;
   foreach(var pair in settings.Profiles.OrderByDescending(p=>settings.Favorites.Contains(p.Key))){
    if(n++>0)Divider(profiles);
    var p=pair.Value;
    bool pinned=settings.Favorites.Contains(pair.Key);
    var favorite=B(pinned?"★":"☆",()=>ToggleFavorite(pair.Key),"Link");favorite.FontFamily=new("Segoe UI Symbol");favorite.FontSize=19;favorite.Foreground=pinned?Gold:Ochre;favorite.ToolTip=pinned?"取消收藏":"收藏";
    Item(profiles,pair.Key,$"{p.Model.Name}   /   {p.Engine}   /   {p.ContextK}K   /   {p.Parallel} 路",favorite,B("重命名",()=>RenameProfile(pair.Key),"Link"),B("应用",()=>{UseProfile(pair.Key);Navigate(0);},"Soft"),B("移除",()=>{
     if(Confirm("移除方案「"+pair.Key+"」？模型文件会保留。")){settings.Profiles.Remove(pair.Key);settings.Favorites.Remove(pair.Key);if(settings.Selected==pair.Key)settings.Selected=null;if(draft!=null)SetPlan(draft,settings.Selected);Persist();Navigate(7);}
    }));
   }
  }
  return page;
 }
 void OpenFolder(string path){
  if(!Directory.Exists(path)){Notice("找不到该目录");return;}
  Open(path);
 }
}
