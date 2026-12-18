using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell {
 Task<string?> ShowVoice(CancellationToken ct){
  if(ct.IsCancellationRequested)return Task.FromResult<string?>(null);
  var config=settings.Voice;
  string? response=null;
  using var life=CancellationTokenSource.CreateLinkedTokenSource(ct);
  var token=life.Token;
  var window=new Window{Title="语音输入",Owner=this,Width=490,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
   WindowStartupLocation=WindowStartupLocation.CenterOwner,Style=(Style)FindResource("Surface"),ShowInTaskbar=false};
  var hostPanel=new StackPanel{Margin=new(22,20,22,18)};window.Content=hostPanel;
  var top=Columns(0,-1,0).At(hostPanel);
  Badge(config.Cloud?"云端 API":"本地识别",config.Cloud?Blue:Accent,config.Cloud?"#E7EFFE":"#E1F5EF").At(top);
  var source=config.Cloud?config.Endpoint:Path.GetFileName(config.Weights);
  var meta=T(source,12,Muted).At(top,1);meta.ToolTip=source;meta.Margin=new(12,0,9,0);
  var edit=B("语音设置",()=>{window.Close();settingTab=3;Navigate(7);},"Link").At(top,2);
  var box=SurfaceCard(hostPanel,new(16,23,16,20));box.Margin=new(0,15,0,18);
  var center=new StackPanel();box.Child=center;
  var icon=T("\uE720",26,Accent);icon.FontFamily=new("Segoe MDL2 Assets");icon.HorizontalAlignment=HorizontalAlignment.Center;icon.At(center);
  var title=T("准备录音",19,Ink,true).At(center);title.HorizontalAlignment=HorizontalAlignment.Center;title.Margin=new(0,12,0,15);
  var level=new Meter{Height=7,Width=249,Color=Accent}.At(center);
  var note=T("最长 3 分钟   ·   转成文字后可编辑再发送",12,Muted).At(center);note.TextAlignment=TextAlignment.Center;note.TextWrapping=TextWrapping.Wrap;note.Margin=new(0,14,0,0);note.MaxWidth=380;
  var controls=Columns(0,-1,0,0).At(hostPanel);
  var wave=B("选择 WAV 文件",()=>{},"Link").At(controls);
  var cancel=B("取消",window.Close).At(controls,2);cancel.IsCancel=true;
  var go=B("开始录音",()=>{},"Primary").At(controls,3);go.MinWidth=126;go.Margin=new(10,0,0,0);
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
  var watch=new Stopwatch();
  Microphone? mic=null;bool busy=false;
  var issue=config.Issue();
  if(issue!=null){
   title.Text="先选择语音识别方式";note.Text=issue;wave.IsEnabled=false;go.Content="去设置";level.Visibility=Visibility.Collapsed;
  }
  void Reset(string message){
   timer.Stop();mic?.Dispose();mic=null;busy=false;
   title.Text="请重试";note.Foreground=Red;note.Text=message;go.Content="开始录音";go.IsEnabled=wave.IsEnabled=edit.IsEnabled=true;
  }
  async Task ConvertAudio(byte[] bytes){
   busy=true;go.IsEnabled=wave.IsEnabled=edit.IsEnabled=false;level.Set(0);
   if(config.Cloud&&MessageBox.Show(window,"确认将本次录音发送到以下转写服务？\n"+VoiceOptions.Address(config.Endpoint).AbsoluteUri+
    "\n录音只用于此次转写，正文不会自动发送给聊天模型。","云端转写",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK){
    Reset("未上传录音");return;
   }
   title.Text="正在转写…";note.Foreground=Muted;note.Text="完成后文字将插入输入框";
   try{
    var text=await Task.Run(()=>VoiceService.Transcribe(config,bytes,token),token);
    if(!token.IsCancellationRequested){response=text;window.DialogResult=true;}
   }catch(Exception ex){if(!token.IsCancellationRequested)Reset(ex.Message);}
  }
  async Task Finish(){
   if(mic==null||busy)return;
   timer.Stop();
   try{var bytes=mic.Finish();mic=null;await ConvertAudio(bytes);}catch(Exception ex){Reset(ex.Message);}
  }
  wave.Click+=async(_,_)=>{
   var pick=new OpenFileDialog{Filter="WAV 音频|*.wav",Title="选择要转写的 WAV 音频"};
   if(pick.ShowDialog(window)!=true)return;
   try{
    if(new FileInfo(pick.FileName).Length>24000000)throw new IOException("请选择 24 MB 以内的 WAV 录音");
    busy=true;go.IsEnabled=wave.IsEnabled=edit.IsEnabled=false;
    var bytes=await File.ReadAllBytesAsync(pick.FileName,token);
    if(!token.IsCancellationRequested)await ConvertAudio(bytes);
   }catch(Exception ex){if(!token.IsCancellationRequested)Reset(ex.Message);}
  };
  go.Click+=async(_,_)=>{
   if(busy)return;
   if(issue!=null){window.Close();settingTab=3;Navigate(7);return;}
   if(mic!=null){await Finish();return;}
   try{
    mic=new Microphone();watch.Restart();timer.Start();wave.IsEnabled=edit.IsEnabled=false;
    note.Text="正在使用系统默认麦克风   ·   取消可丢弃录音";note.Foreground=Muted;go.Content="结束并转写";
   }catch(Exception ex){Reset(ex.Message);}
  };
  timer.Tick+=async(_,_)=>{
   if(mic==null)return;
   title.Text="录音中   "+watch.Elapsed.ToString(@"mm\:ss");level.Set(mic.Level());
   if(watch.Elapsed.TotalSeconds>=180)await Finish();
  };
  window.Closed+=(_,_)=>{life.Cancel();timer.Stop();mic?.Dispose();mic=null;};
  using var reg=ct.Register(()=>Dispatcher.InvokeAsync(()=>{if(window.IsVisible)window.Close();}));
  window.ShowDialog();
  return Task.FromResult(response);
 }
}
