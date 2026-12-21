using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class WorkloadController
{
    readonly List<PromptFile> files=new();
    ScrollViewer fileTray=null!;
    StackPanel chips=null!;
    Button chooseFiles=null!, voice=null!;
    CancellationTokenSource? filesStop,voiceStop;
    Func<CancellationToken,Task<string?>>? voiceInput;
    public Func<CancellationToken,Task<string?>>? VoiceInput
    {
        get=>voiceInput;
        set {voiceInput=value;RefreshChat();}
    }
    public bool HasDraft => (prompt?.Text.Length??0)>0 || files.Count>0 || imageUri!=null || filesStop!=null || voiceStop!=null;
    public bool HasConversation => stream?.Children.Count>0;
    bool EditingLocked => chatStop!=null || filesStop!=null || voiceStop!=null || historyBusy;
    static bool IsImage(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp";
    static string LengthLabel(long bytes)=>bytes>=1048576?$"{bytes/1048576d:0.#} MiB":bytes>=1024?$"{bytes/1024d:0.#} KiB":bytes+" B";

    void InitAttachments(Grid footer)
    {
        chips=Row();
        fileTray=Put(footer,new ScrollViewer {Content=chips,Margin=new Thickness(4,0,4,8),
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto});
        fileTray.PreviewMouseWheel+=(_,e)=>
        {
            if(fileTray.ScrollableWidth<=0)return;
            fileTray.ScrollToHorizontalOffset(fileTray.HorizontalOffset-e.Delta);
            e.Handled=true;
        };
        chat.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Escape && (voiceStop!=null || filesStop!=null))
            {
                e.Handled=true;voiceStop?.Cancel();filesStop?.Cancel();return;
            }
            if(EditingLocked || e.IsRepeat)return;
            if(e.Key==Key.O && Keyboard.Modifiers==ModifierKeys.Control && chooseFiles.IsEnabled)
            {e.Handled=true;_=PickFilesAsync(false);}
            if(e.Key==Key.M && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && voice.IsEnabled)
            {e.Handled=true;_=ListenAsync();}
        };
        chat.AllowDrop=true;
        chat.PreviewDragOver+=(_,e)=>
        {
            if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
            e.Effects=EditingLocked?DragDropEffects.None:DragDropEffects.Copy;
            e.Handled=true;
        };
        chat.PreviewDrop+=(_,e)=>
        {
            if(e.Data.GetData(DataFormats.FileDrop) is not string[] paths)return;
            e.Handled=true;
            _=AddFilesAsync(paths);
        };
    }

    void PasteIntoPrompt(object sender,DataObjectPastingEventArgs e)
    {
        try
        {
            if(!PasteAttachment(e.SourceDataObject))return;
            e.CancelCommand();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            e.CancelCommand();
            chatStatus.Text="无法读取剪贴板，请稍后重试。";
        }
    }

    bool PasteAttachment(IDataObject data)
    {
        if(data.GetDataPresent(DataFormats.UnicodeText,false) || data.GetDataPresent(DataFormats.Text,false))return false;
        if(data.GetDataPresent(DataFormats.FileDrop,false) && data.GetData(DataFormats.FileDrop,false) is string[] paths)
        {
            _=AddFilesAsync(paths);
            return true;
        }
        if(data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text))return false;
        if(!data.GetDataPresent(DataFormats.Bitmap))return false;
        if(!attach.IsEnabled)
        {
            chatStatus.Text=imageUri!=null?"请先移除已有图片。":"请先启动支持图片的模型并开启图片理解。";
            return true;
        }
        if(data.GetData(DataFormats.Bitmap) is BitmapSource source)_=AddPastedImageAsync(source);
        else chatStatus.Text="无法读取剪贴板中的图片。";
        return true;
    }

    async Task AddPastedImageAsync(BitmapSource source)
    {
        using var stop=new CancellationTokenSource();
        filesStop=stop;RefreshChat();
        try
        {
            if((long)source.PixelWidth*source.PixelHeight>60_000_000)
                throw new InvalidDataException("图片像素过高，请先缩小。");
            var bitmap=source.IsFrozen?source:source.Clone();
            if(!bitmap.IsFrozen)bitmap.Freeze();
            chatStatus.Text="正在读取剪贴板图片…";
            var (uri,thumbnail)=await Task.Run(()=>
            {
                using var encoded=new MemoryStream();
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));png.Save(encoded);encoded.Position=0;
                stop.Token.ThrowIfCancellationRequested();
                return DecodeImage(encoded);
            },stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            SetImage(uri,"剪贴板图片.png",thumbnail);
            DescribeFiles();
        }
        catch(OperationCanceledException){chatStatus.Text="已取消添加图片。";}
        catch(InvalidDataException e){chatStatus.Text=e.Message;}
        catch(Exception){chatStatus.Text="无法读取剪贴板图片，可另存为 PNG 后添加。";}
        finally{filesStop=null;RefreshChat();}
    }

    async Task PickFilesAsync(bool image)
    {
        if(EditingLocked)return;
        try
        {
            var dialog=new OpenFileDialog {Title=image?"选择图片":"添加参考文件",Multiselect=!image,
                Filter=image?"图片|*.png;*.jpg;*.jpeg;*.webp":PromptFiles.Filter};
            if(dialog.ShowDialog(Window.GetWindow(chat))==true)await AddFilesAsync(dialog.FileNames);
        }
        catch(Exception ex) {chatStatus.Text="无法打开文件选择器    /    "+ex.Message;}
    }

    async Task AddFilesAsync(string[] paths)
    {
        if(EditingLocked || paths.Length==0)return;
        int images=paths.Count(IsImage);
        if(images>1 || images==1 && imageUri!=null){chatStatus.Text="每次可附一张图片，请先移除原图。";return;}
        if(images==1 && !attach.IsEnabled){chatStatus.Text="请先启动支持图片的模型并开启图片理解。";return;}
        if(paths.Length-images+files.Count>PromptFiles.MaxFiles){chatStatus.Text="每条消息最多 6 个文件和 1 张图片。";return;}
        using var stop=new CancellationTokenSource();
        filesStop=stop; RefreshChat();
        chatStatus.Text="正在读取附件…";
        var pending=new List<PromptFile>();
        int total=files.Sum(f=>f.Text.Length);
        string? imgName=null, uri=null;
        BitmapSource? thumb=null;
        string current="";
        try
        {
            await Task.Run(()=>
            {
                foreach(var path in paths)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    current=Path.GetFileName(path);
                    if(IsImage(path))
                    {
                        imgName=current;
                        (uri,thumb)=LoadImage(path);
                        continue;
                    }
                    var item=PromptFiles.Read(path,stop.Token);
                    if((total+=item.Text.Length)>PromptFiles.MaxChars)throw PromptFiles.TooLong();
                    pending.Add(item);
                }
            },stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            files.AddRange(pending);
            if(uri!=null)SetImage(uri,imgName,thumb);else DrawFiles();
            fileTray.ScrollToRightEnd();
            DescribeFiles();
            if(chat.IsVisible)prompt.Focus();
        }
        catch(OperationCanceledException){chatStatus.Text="已取消添加附件。";}
        catch(Exception ex)
        {
            var note=ex switch
            {
                InvalidDataException => ex.Message,
                UnauthorizedAccessException => "没有文件读取权限。",
                IOException => "无法读取，请确认文件可用。",
                _ => "格式或编码无法识别，请检查文件。"
            };
            chatStatus.Text=current+"    /    "+note+" 本次未添加。";
        }
        finally {filesStop=null;RefreshChat();}
    }

    void DescribeFiles()
    {
        string note=files.Count>0?$"{files.Count} 个文件  ·  {files.Sum(x=>x.Text.Length):N0} 字符   /   仅发送提取的正文，点击文件名可预览":"";
        if(imageName!=null)note+=(note.Length>0?"    ·    ":"")+(imageThumb==null?"无法预览 WebP，仍可发送":"图片已就绪");
        chatStatus.Text=note.Length==0?"对话仅保存在本次会话中":note;
    }
    static FrameworkElement FileIcon(PromptFile file,bool tile=true)
    {
        var (symbol,tint,fill)=file.Format switch
        {
            "XLSX" or "CSV" or "TSV"=>("sheet",Accent,LightGreen),
            "MD" or "TXT" or "DOCX" or "PPTX" or "LOG" or "SRT" or "VTT"=>("doc",Blue,SoftBlue),
            _=>("code",ThoughtInk,ThoughtTint)
        };
        if(!tile)return Icon(symbol,15,tint);
        return new Border{Width=30,Height=30,CornerRadius=new CornerRadius(7),Background=fill,Child=Icon(symbol,18,tint)};
    }

    void DrawFiles()
    {
        chips.Children.Clear();
        void Chip(string name,string meta,FrameworkElement mark,Action preview,Action remove)
        {
            var open=Btn("",preview);
            open.Background=open.BorderBrush=Brushes.Transparent;
            open.Height=43;open.Padding=new Thickness(6,1,0,1);
            var labels=Gap(new StackPanel{VerticalAlignment=VerticalAlignment.Center,MaxWidth=151},8,0,6);
            labels.Children.Add(Label(name,12,Ink,true));
            labels.Children.Add(Gap(Label(meta,11,Muted),0,1));
            open.Content=Row(mark,labels);
            open.ToolTip="预览  "+name;
            System.Windows.Automation.AutomationProperties.SetName(open,"预览 "+name);
            var close=Glyph("close","移除 "+name,()=>{ remove();DescribeFiles();RefreshChat(); });
            close.Width=close.Height=25;
            var tile=new Border {Child=Row(open,Gap(close,0,0,4)),BorderThickness=new Thickness(1),
                BorderBrush=Line,Background=Paint("#F7F9FB"),CornerRadius=new CornerRadius(9)};
            chips.Children.Add(Gap(tile,0,0,8));
        }
        foreach(var file in files)
        {
            var mark=FileIcon(file);
            Chip(file.Name,file.Format+"   ·   "+LengthLabel(file.Bytes),mark,
                ()=>PreviewFile(file),()=>{files.Remove(file);DrawFiles();});
        }
        if(imageName!=null)
        {
            FrameworkElement mark=imageThumb==null?Icon("attach",24):new Image{Source=imageThumb,Width=35,Height=34,Stretch=Stretch.Uniform};
            Chip(imageName,"图片",mark,()=>PreviewImage(imageThumb,imageName),()=>SetImage(null,null,null));
        }
        fileTray.Visibility=chips.Children.Count==0?Visibility.Collapsed:Visibility.Visible;
    }
    void PreviewFile(PromptFile file)
    {
        var dlg=Dialog(chat,"正文预览",690);
        var panel=new StackPanel{Margin=new Thickness(22)};
        panel.Children.Add(Label(file.Name,16,Ink,true));
        panel.Children.Add(Gap(Label($"{file.Format}   ·   {LengthLabel(file.Bytes)}   ·   {file.Text.Length:N0} 字符   /   纯文本预览",12,Muted),0,6,0,14));
        var body=Transcript(file.Text,Body);body.FontFamily=CodeFont;
        body.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        body.Height=Math.Min(430,SystemParameters.WorkArea.Height*.52);
        body.Background=Brushes.White;body.Padding=new Thickness(13);body.BorderThickness=new Thickness(1);body.BorderBrush=Line;
        panel.Children.Add(body);
        var ok=Gap(Btn("关闭",()=>dlg.Close(),"Primary",84),0,14);
        ok.IsCancel=true;ok.HorizontalAlignment=HorizontalAlignment.Right;
        panel.Children.Add(ok);dlg.Content=panel;dlg.ShowDialog();
    }
    void PreviewImage(BitmapSource? source,string? name)
    {
        if(source==null){chatStatus.Text="当前系统无法预览 WebP。";return;}
        var dlg=Dialog(chat,name??"图片预览",560);
        dlg.Content=new Image{Source=source,Margin=new Thickness(15),StretchDirection=StretchDirection.DownOnly,
            MaxHeight=SystemParameters.WorkArea.Height*.78};
        dlg.ShowDialog();
    }

    void UpdateInputs()
    {
        bool locked=EditingLocked,transcribing=voiceStop!=null;
        intro.IsEnabled=fileTray.IsEnabled=fresh.IsEnabled=!locked;
        prompt.IsReadOnly=locked;
        chooseFiles.IsEnabled=!locked && files.Count<PromptFiles.MaxFiles;
        chooseFiles.ToolTip="Ctrl + O 选择，或 Ctrl + V 粘贴文件。最多 6 个文件，共 10 万字符。\n文本和代码最大 1 MiB，DOCX、XLSX、PPTX 最大 8 MiB，仅提取正文。";
        bool? images=last.ImagesEnabled??caps?.Vision;
        attach.IsEnabled=!locked && last.Ready && active!=null && active.Vision!="off" && images!=false && imageUri==null;
        ToolTipService.SetShowOnDisabled(attach,true);
        attach.ToolTip=imageUri!=null?"已附一张图片，移除后可更换":attach.IsEnabled?
            $"图片理解 · {ModelCapabilities.VisionName(active!.Vision)}。添加 JPG、PNG 或 WebP 图片，最大 16 MiB。可按 Ctrl + V 粘贴截图。":
            images==false?"服务报告当前不接收图片。请检查视觉附件和运行设置后重载模型。":"请先启动支持图片的模型并开启图片理解。";
        voice.IsEnabled=transcribing || !locked && voiceInput!=null && benchStop==null;
        if(voice.Tag as bool?!=transcribing)
        {
            string title=transcribing?"取消转录":"语音";
            var color=transcribing?Rust:Body;
            voice.Content=Row(Icon(transcribing?"stop":"mic",16,color),Gap(Label(title,13,color,true),7));
            System.Windows.Automation.AutomationProperties.SetName(voice,title);
            voice.Tag=transcribing;
        }
        voice.ToolTip=transcribing?"Esc 取消本次语音输入":"Ctrl + Shift + M 语音转文字，识别后可编辑";
    }
    async Task ListenAsync()
    {
        if(voiceStop!=null){voiceStop.Cancel();return;}
        if(EditingLocked || benchStop!=null || voiceInput is not { } transcribe)return;
        using var source=new CancellationTokenSource();
        int caret=prompt.CaretIndex;
        voiceStop=source;
        chatStatus.Text="语音输入中，转录后可编辑…";RefreshChat();
        try
        {
            var value=await transcribe(source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(value)){chatStatus.Text="已取消语音输入。";return;}
            var text=value.Trim();
            if(text.Length>prompt.MaxLength-prompt.Text.Length){chatStatus.Text="草稿过长，无法插入语音文字。";return;}
            // Insertion is undoable. A selection is not discarded when the microphone button takes focus.
            prompt.IsReadOnly=false;
            prompt.Select(Math.Min(prompt.Text.Length,caret),0);
            prompt.SelectedText=text;
            prompt.CaretIndex=Math.Min(prompt.Text.Length,caret+text.Length);
            chatStatus.Text="已插入语音文字，可编辑后发送。Ctrl + Z 撤销";
        }
        catch(OperationCanceledException){chatStatus.Text="已取消语音输入。";}
        catch(Exception){chatStatus.Text="语音输入失败，请检查麦克风和转录设置。";}
        finally
        {
            voiceStop=null;RefreshChat();
            if(chat.IsVisible)prompt.Focus();
        }
    }
}
