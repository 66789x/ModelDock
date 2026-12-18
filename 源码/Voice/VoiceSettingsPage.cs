using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell{
 CancellationTokenSource? voiceDownload;
 TextBlock? voiceStatus;
 string voiceProgress="";
 void VoiceSettings(Panel list){
  var options=settings.Voice;
  var choice=Sheet(list,"语音转文字","\uE720",Accent,"#E2F6F1","转写结果插入对话草稿");
  var method=new Segments{Height=35,Width=235};method.Set("本地识别","云端 API");method.Index=options.Cloud?1:0;
  var languages=new[]{"zh","auto","en","ja","ko","yue"};
  var language=Dropdown(["中文普通话","自动识别","英语","日语","韩语","粤语"],"");
  language.SelectedIndex=Math.Max(0,Array.IndexOf(languages,options.Language));language.Width=164;language.Height=34;
  var row=Columns(0,-1,0,0).At(choice);method.At(row);
  T("识别语言",13,Gray,true).At(row,2).Margin=new(0,0,12,0);language.At(row,3);
  var offline=Sheet(list,"Whisper  ·  本地识别","\uE7F4",Blue,"#EAF2FF","本地 CPU  ·  不上传录音");
  var cloud=Sheet(list,"云端转写","\uE753",Paint("#7254BB"),"#F1ECFD","兼容 /audio/transcriptions");
  void Switch(int target){
   bool c=target==1;
   ((Border)offline.Parent).Visibility=c?Visibility.Collapsed:Visibility.Visible;
   ((Border)cloud.Parent).Visibility=c?Visibility.Visible:Visibility.Collapsed;
  }
  Switch(method.Index);method.Changed+=Switch;
  var app=new TextBox{Text=options.Executable,Height=34};
  var weights=new TextBox{Text=options.Weights,Height=34};
  void Field(Panel panel,string name,FrameworkElement field,Button? action=null){
   var row=Columns(126,-1,0).At(panel);row.Margin=new(0,5,0,9);
   T(name,13,Gray,true).At(row);field.At(row,1);
   if(action!=null){action.Margin=new(12,0,0,0);action.At(row,2);}
  }
  void Browse(TextBox field,string filter){
   var dialog=new OpenFileDialog{Filter=filter,CheckFileExists=true};
   if(dialog.ShowDialog(this)==true)field.Text=dialog.FileName;
  }
  Field(offline,"识别程序",app,B("选择程序",()=>Browse(app,"Whisper CLI|whisper-cli.exe")));
  Field(offline,"语音模型",weights,B("选择模型",()=>Browse(weights,"Whisper 模型|*.bin")));
  Divider(offline);
  string[] choices=VoicePackages.Models.Select(x=>x.Label).Append("仅安装识别程序   ·   保留自选模型").ToArray();
  var selector=Dropdown(choices,choices[1]);selector.Height=34;
  var prepare=B(voiceDownload==null?"下载并配置":"取消下载",async()=>{
   if(voiceDownload!=null){voiceDownload.Cancel();return;}
   var model=VoicePackages.Models.ElementAtOrDefault(selector.SelectedIndex);
   string root=settings.EngineRoot,destination=library.DownloadFolder;
   if(!Confirm("安装 Whisper CPU 组件到 "+Path.Combine(root,"Whisper","b5907")+
     (model==null?"":"\n模型  "+model.Label+"\n保存到  "+Path.Combine(destination,"语音识别"))+"\n校验通过后启用本地识别，原有文件会保留。"))return;
   using var job=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
   voiceDownload=job;
   var original=options with {Weights=weights.Text.Trim(),Language=languages[language.SelectedIndex]};
   voiceProgress="正在连接下载源…";Navigate(7);
   try{
    var progress=new Progress<string>(x=>{if(voiceDownload!=job)return;voiceProgress=x;if(voiceStatus!=null)voiceStatus.Text=x;});
    var configured=await Task.Run(()=>VoicePackages.Prepare(original,root,destination,model,progress,job.Token),job.Token);
    if(job.IsCancellationRequested)return;
    settings.Voice=configured;Persist();
    Notice(configured.Issue()??"本地语音已配置，打开模型对话即可使用");
   }catch(OperationCanceledException){Notice(job.IsCancellationRequested?"已取消语音下载":"下载超时");}
   catch(Exception ex){Notice("下载未完成  "+ex.Message);}
   finally{voiceDownload=null;voiceStatus=null;if(!closing&&current==7)Navigate(7);}
  },"Soft");
  Field(offline,"获取组件",selector,prepare);
  voiceStatus=T(voiceDownload==null?"已有 .bin 文件可直接选择。首次下载支持 Tiny、Base、Small 与 Turbo。":voiceProgress,12,Muted).At(offline);
  var addr=new TextBox{Text=options.Endpoint,Height=34};
  var modelName=new TextBox{Text=options.Model,Height=34,MaxLength=150};
  var key=new PasswordBox{MaxLength=512,Height=34,Padding=new(9,3,9,3),VerticalContentAlignment=VerticalAlignment.Center,BorderBrush=Line};
  var status=T("",12,Muted);
  var guest=new CheckBox{Content="此服务无需密钥",IsChecked=options.Anonymous,VerticalAlignment=VerticalAlignment.Center};
  var remove=new Button{Content="移除密钥",Style=(Style)FindResource("Link")};
  void UpdateCredential(){
   try{
    var uri=VoiceOptions.Address(addr.Text);
    bool saved=HubSettings.Exists(VoiceOptions.Vault(uri))==true;
    status.Text=saved?"该地址已保存密钥，留空沿用。":"密钥只保存到 Windows 凭据管理器，按转写地址分开。";
    remove.IsEnabled=saved;
   }catch{status.Text="请输入有效的转写服务地址";remove.IsEnabled=false;}
   key.IsEnabled=guest.IsChecked!=true;
  }
  remove.Click+=(_,_)=>{
   try{
    var uri=VoiceOptions.Address(addr.Text);
    if(Confirm("移除 "+uri.Host+" 的语音密钥？")){HubSettings.RemoveVoice(uri);UpdateCredential();}
   }catch(Exception ex){Notice(ex.Message);}
  };
  Field(cloud,"转写地址",addr);Field(cloud,"模型名称",modelName);Field(cloud,"API Key",key,remove);
  var bottom=Columns(-1,0).At(cloud);status.At(bottom);guest.At(bottom,1);
  addr.TextChanged+=(_,_)=>{key.Clear();UpdateCredential();};
  guest.Click+=(_,_)=>{key.Clear();UpdateCredential();};cloud.Unloaded+=(_,_)=>key.Clear();UpdateCredential();
  var actions=Columns(-1,0,0).At(list);
  string? issue=options.Issue();
  var label=T(issue??(options.Cloud?"当前使用云端转写":"当前使用本地识别"),13,issue==null?Accent:Muted,true).At(actions);label.ToolTip=issue;
  method.Changed+=index=>{
   label.Text=index==(options.Cloud?1:0)?issue??(options.Cloud?"当前使用云端转写":"当前使用本地识别"):"保存后启用新方式，转写时可再次确认";
   label.ToolTip=label.Text;
  };
  B("返回对话",()=>Navigate(3),"Link").At(actions,1).Margin=new(6,0,12,0);
  var save=B("保存并启用",()=>{
   try{
    var v=options with {Cloud=method.Index==1,Language=languages[language.SelectedIndex]};
    if(v.Cloud){
     var url=VoiceOptions.Address(addr.Text);
     v=v with{Endpoint=url.AbsoluteUri,Model=modelName.Text.Trim(),Anonymous=guest.IsChecked==true};
     if(v.Model==""){Notice("请输入云端模型名称");return;}
     using var secret=key.SecurePassword;
     if(secret.Length>0&&!v.Anonymous){
      if(!Confirm("将语音密钥绑定到此转写地址？\n"+url.AbsoluteUri+"\n如有旧密钥，将用新值替换。"))return;
      HubSettings.Save(secret,VoiceOptions.Vault(url));key.Clear();
     }
    }else{
     v=v with{Executable=app.Text.Trim().Trim('"'),Weights=weights.Text.Trim().Trim('"')};
     if(!Path.GetFileName(v.Executable).Equals("whisper-cli.exe",StringComparison.OrdinalIgnoreCase)){Notice("请选择可信的 whisper-cli.exe 程序");return;}
    }
    if(v.Issue() is string why){Notice(why);return;}
    settings.Voice=v;Persist();Navigate(7);Notice("已保存语音设置");
   }catch(Exception ex){Notice(ex.Message);}
  },"Primary").At(actions,2);
  method.IsEnabled=selector.IsEnabled=language.IsEnabled=save.IsEnabled=voiceDownload==null;
  if(voiceDownload!=null){method.Index=0;Switch(0);}
 }
}
