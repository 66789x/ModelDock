using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class WorkloadController
{
    readonly List<PromptTurn> turns = new();
    string[] levels=["default"];
    TextBlock chatSubtitle=null!, chatStatus=null!;
    TextBox prompt=null!;
    Button attach=null!, send=null!, reply=null!, fresh=null!, openRun=null!;
    ComboBox effort=null!;
    ScrollViewer messages=null!;
    StackPanel stream=null!;
    string? imageUri, requestId, lastEffort;
    bool responding, requested;
    WorkloadCaps? caps;
    internal WorkloadCaps? Capabilities=>caps;
    internal event Action? CapabilitiesChanged;
    RunPlan? checkedPlan;
    CancellationTokenSource? checking;

    TextBlock welcome=null!, identity=null!;
    Border liveDot=null!, composer=null!;
    FrameworkElement intro=null!, writing=null!, editing=null!, activityStrip=null!;
    TextBlock liveTime=null!, requestInfo=null!;
    Button copyChat=null!, follow=null!;
    bool pinToEnd=true;
    string? imageName;
    BitmapSource? imageThumb;
    bool promptUpdatePending;

    void InitChat()
    {
        var layout=Put(chat,Gap(Layout(new double[]{0,0}),28,22,28,18));
        var page=Put(layout,Layout(null,new double[]{36,15,0,12,-1,27}),1);
        var top=Put(page,Layout(new double[]{-1,-1,-1,0,-1,-1,-1}));
        InitChatHistory(layout,top);
        Put(top,Label("模型对话",23,Ink,true),1);
        liveDot=Put(top,Gap(new Border{Width=7,Height=7,CornerRadius=new CornerRadius(4)},15,1,8),2);
        chatSubtitle=Put(top,Gap(Label("",13,Body),0,0,12),3);
        copyChat=Put(top,Mini("copy","复制对话",CopyAll),4);
        fresh=Put(top,Gap(Mini("clear","清空",()=>_=ConfirmClearAsync()),9,0,14),5);
        openRun=Put(top,Btn("运行配置",()=>GoRun?.Invoke(),null,98),6);

        var transcript=new Grid();
        messages=Put(transcript,new ScrollViewer
        {
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            CanContentScroll=false,PanningMode=PanningMode.VerticalOnly
        });
        stream=new StackPanel { MaxWidth=974, Margin=new Thickness(26,21,26,12) };
        messages.Content=stream;
        intro=Put(transcript,Welcome());
        follow=Put(transcript,ActionButton("down","最新消息",()=>{pinToEnd=true;messages.ScrollToEnd();},"Soft"));
        follow.HorizontalAlignment=HorizontalAlignment.Center;
        follow.VerticalAlignment=VerticalAlignment.Bottom;
        follow.Margin=new Thickness(0,0,0,12);
        follow.Visibility=Visibility.Collapsed;
        messages.ScrollChanged+=(_,e)=>
        {
            if(e.OriginalSource!=messages)return;
            if(e.ExtentHeightChange==0 && e.VerticalChange!=0) pinToEnd=messages.ScrollableHeight-messages.VerticalOffset<32;
            if(pinToEnd && e.ExtentHeightChange>0)messages.ScrollToEnd();
            follow.Visibility=!pinToEnd && messages.ScrollableHeight-messages.VerticalOffset>64
                ?Visibility.Visible:Visibility.Collapsed;
        };
        var transcriptPanel=Put(page,Card(transcript),0,2);
        transcriptPanel.Background=Fade(54,"#F6FBFF","#FFFFFF","#FFFFFF","#FEFCFF");
        var footer=Layout(null,new double[]{-1,-1,38});
        footer.Margin=new Thickness(13,10,14,11);
        composer=Put(page,Card(footer),0,4);
        InitAttachments(footer);
        var composition=Put(footer,new Grid(),0,1);
        writing=composition;
        prompt=Put(composition,new TextBox
        {
            TextWrapping=TextWrapping.Wrap, AcceptsReturn=true, AcceptsTab=false,FontSize=14,
            BorderThickness=new Thickness(0),Background=Brushes.White,Padding=new Thickness(6,4,6,4),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Height=double.NaN, MinHeight=65, MaxHeight=142, MaxLength=2000000,
            VerticalContentAlignment=VerticalAlignment.Top
        });
        System.Windows.Automation.AutomationProperties.SetName(prompt,"消息输入");
        var cue=Put(composition,Gap(Label("输入消息，或拖入文件与图片…",14,Muted),7,5));
        cue.VerticalAlignment=VerticalAlignment.Top;cue.IsHitTestVisible=false;
        prompt.TextChanged+=(_,_)=>
        {
            if(promptUpdatePending)return;
            promptUpdatePending=true;
            _=prompt.Dispatcher.InvokeAsync(()=>
            {
                promptUpdatePending=false;
                cue.Visibility=prompt.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                if(send!=null)UpdateSend();
            },DispatcherPriority.Background);
        };
        DataObject.AddPastingHandler(prompt,PasteIntoPrompt);
        CommandManager.AddPreviewCanExecuteHandler(prompt,(_,e)=>
        {
            if(e.Command!=ApplicationCommands.Paste)return;
            e.CanExecute=!EditingLocked;
            e.Handled=true;
        });
        TextComposition? compositionInProgress=null;
        TextCompositionManager.AddPreviewTextInputStartHandler(prompt,(_,e)=>compositionInProgress=e.TextComposition);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(prompt,(_,e)=>compositionInProgress=e.TextComposition);
        TextCompositionManager.AddPreviewTextInputHandler(prompt,(_,e)=>
        {
            if(e.TextComposition==compositionInProgress)compositionInProgress=null;
        });
        prompt.GotKeyboardFocus+=(_,_)=>composer.BorderBrush=Accent;
        prompt.LostKeyboardFocus+=(_,_)=>{compositionInProgress=null;composer.ClearValue(Border.BorderBrushProperty);};
        prompt.PreviewKeyDown+=(_,args)=>
        {
            if(args.Key==Key.Enter && compositionInProgress==null && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
            {
                args.Handled=true;
                if(!args.IsRepeat && chatStop==null)_=SendAsync();
            }
        };
        var controls=Put(footer,Layout(new double[]{0,-1,-1}),0,2);
        var actions=Put(controls,Layout(new double[]{-1,-1,-1,-1,-1,99,0}));
        editing=actions;
        liveTime=Gap(Label("",13,Accent,true),8,0,19);
        requestInfo=Label("",12,Muted);
        activityStrip=Put(controls,Gap(Row(Icon("wave",17,Accent),liveTime,requestInfo),7));
        chooseFiles=Put(actions,Mini("file","文件",()=>_=PickFilesAsync(false)));
        attach=Put(actions,Gap(Mini("attach","图片",()=>_=PickFilesAsync(true)),6,0,6),1);
        voice=Put(actions,Mini("mic","语音",()=>_=ListenAsync()),2);
        Put(actions,Gap(Rule(true),11,10,16,10),3);
        Put(actions,Gap(Label("思考",13,Muted),0,0,10),4);
        effort=Put(actions,new ComboBox{ItemsSource=new[]{"默认"},SelectedIndex=0,Height=31,FontSize=13},5);
        ToolTipService.SetShowOnDisabled(effort,true);
        System.Windows.Automation.AutomationProperties.SetName(effort,"思考强度");
        var keys=Put(actions,Gap(Label("Shift + Enter 换行",12,Muted),12,0,19),6);
        keys.HorizontalAlignment=HorizontalAlignment.Right;
        reply=Put(controls,Gap(Btn("现在回答",()=>_=AnswerAsync(),"Soft"),0,0,10),1);
        send=Put(controls,ActionButton("send","发送",()=>{if(chatStop==null)_=SendAsync();else chatStop.Cancel();},"Primary"),2);
        send.Width=94;
        chatStatus=Put(page,Gap(Label("",12,Muted),3,6,4),0,5);
        chatStatus.SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=chatStatus});
        ResetChat();
        _=LoadConversationListAsync();
    }

    FrameworkElement Welcome()
    {
        var box=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var emblem=Illustration(true);
        box.Children.Add(emblem);
        welcome=Gap(Label("",18,Ink,true),0,13,0,5);welcome.HorizontalAlignment=HorizontalAlignment.Center;
        box.Children.Add(welcome);
        identity=Label("",12,Muted);identity.HorizontalAlignment=HorizontalAlignment.Center;identity.MaxWidth=540;
        box.Children.Add(identity);
        void Example(string sample)
        {
            if (EditingLocked)return;
            if (prompt.Text.Length>0 && MessageBox.Show(Window.GetWindow(chat),"替换正在编辑的消息吗？","使用示例",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
            prompt.Text=sample;prompt.CaretIndex=sample.Length;prompt.Focus();
        }
        var examples=Gap(Row(
            ActionButton("wave","试试问答",()=>Example("请用三句话解释首个 token 延迟和生成速度的区别。")),
            Gap(ActionButton("text","整理文字",()=>Example("请将下面这段文字整理成三条要点，保留数字和日期。\n")),10,0,10),
            ActionButton("code","写段代码",()=>Example("请写一个 Python 函数，用来统计文本中出现频率最高的十个单词，并附一个测试示例。"))
        ),0,20);
        examples.HorizontalAlignment=HorizontalAlignment.Center;
        box.Children.Add(examples);
        var viewport=new Grid{Children={box}};
        viewport.SizeChanged+=(_,args)=>
        {
            var height=args.NewSize.Height;
            emblem.Height=height<190?45:height<240?69:height<330?90:119;
            examples.Visibility=height<153?Visibility.Collapsed:Visibility.Visible;
            examples.Margin=new Thickness(0,height<225?11:19,0,0);
            welcome.Margin=new Thickness(0,height<225?4:9,0,5);
        };
        return viewport;
    }

    void CopyText(string value,string success="已复制")
    {
        if(string.IsNullOrEmpty(value))return;
        try {Clipboard.SetText(value);chatStatus.Text=success;}
        catch {chatStatus.Text="剪贴板忙，请稍后重试。";}
    }
    void CopyAll()=>CopyText(string.Join("\n\n",archive.Select(x=>$"我\n{x.DisplayQuestion}\n\n{x.Name}\n{x.Answer}")),"已复制文字对话，不含附件正文、图片和思考过程。");
    void ResetChat()
    {
        conversation=null;
        turns.Clear(); archive.Clear(); stream.Children.Clear();files.Clear();SetImage(null,null,null);
        requestId=null;pinToEnd=true;intro.Visibility=Visibility.Visible;follow.Visibility=Visibility.Collapsed;
        chatStatus.Text="";
        prompt.Clear();
        prompt.IsUndoEnabled=false; prompt.IsUndoEnabled=true;
    }

    async Task CheckCapabilitiesAsync(RunPlan plan)
    {
        using var source=new CancellationTokenSource();
        checking=source;
        try
        {
            var value=await LocalCompletions.ModelCapsAsync(plan,source.Token);
            if(checking!=source || value==null) return;
            caps=value;
            CapabilitiesChanged?.Invoke();
            RefreshChat();
        }
        catch(Exception e) when (e is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or OperationCanceledException or IOException)
        { /* Older builds need not advertise these optional fields. */ }
        finally { if(checking==source)checking=null; }
    }

    void RefreshCapabilities()
    {
        if(checkedPlan is { } prior&&(!last.Ready||active is not { } current||
           current.Model!=prior.Model||current.Engine!=prior.Engine||current.Alias!=prior.Alias||current.Port!=prior.Port||
           current.Vision!=prior.Vision||current.Effort!=prior.Effort&&ModelCapabilities.ServerEffort(prior)))
        {
            checking?.Cancel(); checking=null; caps=null; checkedPlan=null;
            lastEffort=null;
            CapabilitiesChanged?.Invoke();
        }
        if(checkedPlan==null&&last.Ready&&active is { } plan&&(chat.IsLoaded||CapabilitiesChanged!=null))
        {
            checkedPlan=plan;
            _=CheckCapabilitiesAsync(plan);
        }
    }

    void BindChatEfforts(RunPlan plan)
    {
        string choice=lastEffort==plan.Effort&&effort.SelectedIndex>=0?levels[effort.SelectedIndex]:plan.Effort;
        string[] options=ModelCapabilities.Efforts(plan,caps,chat:true);
        if(!levels.SequenceEqual(options))
        {
            levels=options;
            effort.ItemsSource=levels.Select(ModelCapabilities.EffortName).ToArray();
        }
        effort.SelectedIndex=Array.IndexOf(levels,ModelCapabilities.NormalizeEffort(plan,choice,caps,chat:true));
        lastEffort=plan.Effort;
        var serverLevel=ModelCapabilities.ServerEffort(plan)&&plan.Effort!="default"?
            ModelCapabilities.EffortName(plan.Effort):ModelCapabilities.DefaultEffortName(plan,caps);
        effort.ToolTip=levels.Length==1?"当前模型未声明可调思考档位。":
            $"仅影响接下来的内置对话请求。选择默认时沿用服务设置（{serverLevel}）。\n"+
            "思考和答案共用输出上限。修改强度可能导致重新处理历史对话。";
    }

    void RefreshChat()
    {
        RefreshCapabilities();
        if (chat.Children.Count==0 || send==null) return;
        bool ready=active!=null && last.Ready;
        if (ready && active is { } plan)
        {
            chatSubtitle.Text=$"{plan.Alias}    /    {plan.Engine.Kind} {plan.Engine.Version}    /    {plan.ContextK}K";
            welcome.Text="向 "+plan.Alias+" 提问";
            identity.Text=plan.Model.Name.Equals(plan.Alias,StringComparison.OrdinalIgnoreCase)?$"{plan.Engine.Kind}   /   {plan.ContextK}K 上下文":plan.Model.Name;
            BindChatEfforts(plan);
        }
        else
        {
            chatSubtitle.Text=active==null?"未启动":last.State;
            welcome.Text=active==null?"选择模型，开始对话":"正在准备模型";
            identity.Text=active==null?"可先写好问题，再从运行页启动模型。":active.Model.Name;
            effort.ToolTip="启动模型后显示可用的思考档位。";
        }
        liveDot.Background=ready?Accent:Muted;
        welcome.MaxWidth=540;
        bool busy=chatStop!=null;
        writing.Visibility=editing.Visibility=busy?Visibility.Collapsed:Visibility.Visible;
        activityStrip.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        fileTray.Visibility=!busy && chips.Children.Count>0?Visibility.Visible:Visibility.Collapsed;
        if((send.Tag as bool?)!=busy)
        {
            send.Tag=busy;send.Content=Row(Icon(busy?"stop":"send",16,Brushes.White),Gap(Label(busy?"停止":"发送",13,Brushes.White,true),7));
            if(busy)send.Background=send.BorderBrush=Rust;
            else {send.ClearValue(Control.BackgroundProperty);send.ClearValue(Control.BorderBrushProperty);}
            System.Windows.Automation.AutomationProperties.SetName(send,busy?"停止":"发送");
        }
        copyChat.IsEnabled=archive.Count>0;
        var mismatch=ready&&!ConversationMatches();
        send.ToolTip=busy?"停止请求并恢复草稿":!ready?"请先启动本地模型":mismatch?ConversationHint:benchStop!=null?"测速进行中":"Enter 发送";
        UpdateSend();
        effort.IsEnabled=ready&&!busy&&levels.Length>1;
        UpdateInputs();
        historyList.IsEnabled=newConversation.IsEnabled=!EditingLocked;
        reply.Visibility=CanAnswerNow ? Visibility.Visible : Visibility.Collapsed;
        openRun.Content=ready?"运行配置":"选择模型";
    }

    void UpdateSend()
    {
        bool content=imageUri!=null || files.Count>0 || !string.IsNullOrWhiteSpace(prompt.Text);
        send.IsEnabled=chatStop!=null || (!EditingLocked && benchStop==null && active!=null && last.Ready && ConversationMatches() && content);
    }

    void SetImage(string? url,string? name,BitmapSource? thumbnail)
    {
        imageName=name;imageUri=url;imageThumb=thumbnail;
        DrawFiles();
    }

    static (string Uri,BitmapSource? Preview) LoadImage(string path)
    {
        using var img=File.OpenRead(path);
        return DecodeImage(img);
    }
    static (string Uri,BitmapSource? Preview) DecodeImage(Stream img)
    {
        if(img.Length<12||img.Length>16*1024*1024)throw new InvalidDataException("请选择 16 MiB 以内的有效图片。");
        var bytes=new byte[(int)img.Length];img.ReadExactly(bytes);
        string type=bytes.AsSpan(0,3).SequenceEqual(new byte[]{255,216,255})?"jpeg":
            bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})?"png":
            bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)&&bytes.AsSpan(8,4).SequenceEqual("WEBP"u8)?"webp":
            throw new InvalidDataException("只支持 PNG、JPEG、WebP 格式。");
        BitmapSource? preview=null;
        try
        {
            using var source=new MemoryStream(bytes,false);
            var decoder=BitmapDecoder.Create(source,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            var frame=decoder.Frames[0];
            if((long)frame.PixelWidth*frame.PixelHeight>60000000) throw new InvalidDataException("图片像素过高，请先缩小。");
            using var imageStream=new MemoryStream(bytes,false);
            var small=new BitmapImage();small.BeginInit();
            small.CacheOption=BitmapCacheOption.OnLoad;
            small.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            if(frame.PixelWidth>=frame.PixelHeight)small.DecodePixelWidth=Math.Min(512,frame.PixelWidth);
            else small.DecodePixelHeight=Math.Min(512,frame.PixelHeight);
            small.StreamSource=imageStream;
            small.EndInit();small.Freeze();preview=small;
        }
        catch(NotSupportedException) when(type=="webp"){ /* Windows may lack a WebP preview decoder. */ }
        return ("data:image/"+type+";base64,"+Convert.ToBase64String(bytes),preview);
    }
    static TextBox Transcript(string text, Brush brush) => new()
    {
        Text=text, FontSize=13, Foreground=brush, TextWrapping=TextWrapping.Wrap, IsReadOnly=true,
        Background=Brushes.Transparent, BorderThickness=new Thickness(0), Padding=new Thickness(0),
        Height=double.NaN, MinHeight=18, VerticalContentAlignment=VerticalAlignment.Top, UndoLimit=0,
        VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
    };

    static Border Avatar(bool user)
    {
        var icon=Icon(user?"person":"wave",user?21:22,Brushes.White);
        return new Border{Width=34,Height=34,CornerRadius=new CornerRadius(11),
            HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Top,Child=icon,Background=user?Sky:Ocean,ToolTip=user?"我":"本地模型"};
    }

    void AddQuestion(string text,string? savedAttachments=null)
    {
        intro.Visibility=Visibility.Collapsed;
        var row=Layout(new double[]{35,0,45});
        row.MaxWidth=783;row.HorizontalAlignment=HorizontalAlignment.Right;
        row.Background=Brushes.Transparent;
        row.Margin=new Thickness(54,0,0,15);
        var bubble=new StackPanel();
        if(savedAttachments!=null)
        {
            if(savedAttachments.Length>0)bubble.Children.Add(Gap(Label(savedAttachments,12,Accent),0,0,0,8));
        }
        else if(files.Count>0)
        {
            var tags=Gap(new WrapPanel{MaxWidth=590,HorizontalAlignment=HorizontalAlignment.Left},0,0,0,2);
            foreach(var file in files)
            {
                var tag=Btn("",()=>PreviewFile(file));
                tag.Background=Paint("#BEFFFFFF");tag.BorderBrush=Paint("#CDEAE1");
                tag.Padding=new Thickness(8,1,8,1);tag.Margin=new Thickness(0,0,5,5);tag.Height=28;
                var title=Gap(Label(file.Name,12,Ink,true),6);
                title.MaxWidth=198;
                tag.Content=Row(FileIcon(file,false),title,Gap(Label(LengthLabel(file.Bytes),11,Muted),8));
                tag.ToolTip="预览  "+file.Name;
                System.Windows.Automation.AutomationProperties.SetName(tag,"预览 "+file.Name);
                tags.Children.Add(tag);
            }
            bubble.Children.Add(tags);
        }
        if(savedAttachments==null && imageThumb is { } picture)
        {
            string? name=imageName;
            var image=Btn("",()=>PreviewImage(picture,name));image.Padding=new Thickness(0);image.Height=double.NaN;
            image.Background=image.BorderBrush=Brushes.Transparent;image.HorizontalAlignment=HorizontalAlignment.Right;
            image.Content=new Image{Source=picture,MaxWidth=221,MaxHeight=123,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly};
            image.ToolTip="查看图片  "+name;
            bubble.Children.Add(Gap(image,0,0,0,8));
        }
        else if(savedAttachments==null && imageName!=null)bubble.Children.Add(Gap(Label(imageName,12,Accent),0,0,0,8));
        var body=Transcript(text,Ink);
        body.FontSize=14;
        bubble.Children.Add(body);
        var copy=Put(row,Gap(Glyph("copy","复制问题",()=>CopyText(text)),0,3,6,0));
        copy.VerticalAlignment=VerticalAlignment.Top;
        copy.Opacity=0;
        void Reveal()=>copy.Opacity=row.IsMouseOver || row.IsKeyboardFocusWithin?1:0;
        row.MouseEnter+=(_,_)=>Reveal();
        row.MouseLeave+=(_,_)=>Reveal();
        row.IsKeyboardFocusWithinChanged+=(_,_)=>Reveal();
        Put(row,new Border{Background=Bubble,BorderBrush=Paint("#D3ECE6"),BorderThickness=new Thickness(1),
            HorizontalAlignment=HorizontalAlignment.Right,CornerRadius=new CornerRadius(14,4,14,14),
            Padding=new Thickness(14,9,14,9),Child=bubble},1);
        Put(row,Avatar(true),2);
        stream.Children.Add(row);
    }

    void FormatReply(ReplyPanel panel)
    {
        if(panel.Answer.Text.Length==0)return;
        panel.Copy.Visibility=Visibility.Visible;
        string answer=panel.Answer.Text;
        if(answer.Length<58 && answer.IndexOfAny(['\n','\r','*',(char)96,'~','#','>','_'])<0 && !answer.StartsWith("- "))return;
        try
        {
            var result=FormatMarkdown(panel.Answer.Text);
            if(result!=null)
            {
                int index=panel.Body.Children.IndexOf(panel.Answer);
                panel.Body.Children.RemoveAt(index);
                result.Margin=new Thickness(0,4,0,0);
                panel.Body.Children.Insert(index,result);
            }
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        { /* Keep selectable plain text when a markdown construct cannot be displayed. */ }
    }

    async Task AnswerAsync()
    {
        if (requestId==null || chatStop==null || active==null || requested || !responding || !last.AnswerNow) return;
        requested=true; RefreshChat();
        var thisJob = chatStop;
        try
        {
            await LocalCompletions.AnswerAsync(active.Port,requestId,thisJob.Token);
            if (chatStop==thisJob) chatStatus.Text="已请求结束思考，等待模型回答。";
        }
        catch (Exception ex)
        {
            if (chatStop==thisJob) {chatStatus.Text=ex.Message; requested=false;RefreshChat();}
        }
    }

    async Task SendAsync()
    {
        if (Busy || active is not { } plan || !last.Ready || EditingLocked) return;
        if(!ConversationMatches()){chatStatus.Text=ConversationHint;return;}
        string input=prompt.Text.Trim();
        if (input.Length==0 && imageUri==null && files.Count==0) { chatStatus.Text="输入消息后再发送。";prompt.Focus();return; }
        if (input.Length==0) input=files.Count==0?"请描述图片内容。":imageUri==null?"请总结附件的主要内容。":"请结合图片，总结附件的主要内容。";
        string payload=PromptFiles.Compose(files,input);
        if ((plan.Vision=="off" || (last.ImagesEnabled??caps?.Vision)==false) && (imageUri!=null || turns.Any(t=>t.ImageUri!=null)))
        { chatStatus.Text="当前对话含图片，请开启图片理解或新建纯文本对话。";return; }
        if (turns.Sum(t=>(long)t.Text.Length+(t.ImageUri?.Length??0))+payload.Length+(imageUri?.Length??0)>64000000L)
        { chatStatus.Text="对话所占内存较大，请新建对话后再发送。";return; }
        var turn=new PromptTurn("user",payload,imageUri);
        string level=effort.SelectedIndex>=0?levels[effort.SelectedIndex]:"default";
        // Basalt's boolean true is the template default. A named positive effort
        // overrides a server default of “none”, including the Gemma 4 switch.
        string requestedLevel=level=="on"&&plan.Engine.Kind=="Basalt"?"high":level;
        if (turns.Count==0 && archive.Count==0) stream.Children.Clear();
        AddQuestion(input);
        var panel=AddReply(plan.Alias);
        var answer=panel.Answer;
        var reason=panel.Thinking;
        var foot=panel.Note;
        pinToEnd=true;
        messages.ScrollToEnd();
        using var cancel=new CancellationTokenSource();
        chatStop=cancel; requested=responding=false; requestId=null;
        liveTime.Text="本轮用时 0.0 秒";
        string shownEffort=level=="default"?
            ModelCapabilities.ServerEffort(plan)&&plan.Effort!="default"?ModelCapabilities.EffortName(plan.Effort):ModelCapabilities.DefaultEffortName(plan,caps)
            :ModelCapabilities.EffortName(level);
        requestInfo.Text=$"思考 {shownEffort}   /   上限 {plan.MaxTokens:N0} token"+(files.Count>0?$"   /   {files.Count} 个文件":"")+(imageName!=null?"   /   1 张图片":"");
        chatStatus.Text="停止后可继续编辑草稿和附件。"; RefreshChat();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        long? firstThought=null, firstAnswer=null, thoughtTime=null;
        long shownTenth=0;
        var output=new StringBuilder(); var rationale=new StringBuilder();
        string? id=null; object gate=new();
        void Receive(CompletionDelta d)
        {
            lock(gate)
            {
                if(d.Reasoning.Length!=0)firstThought??=clock.ElapsedMilliseconds;
                if(d.Answer.Length!=0)firstAnswer??=clock.ElapsedMilliseconds;
                output.Append(d.Answer); rationale.Append(d.Reasoning); id??=d.RequestId;
            }
        }
        void Flush()
        {
            string a,r;
            long? start,end;
            bool update;
            lock(gate)
            {
                // A slot can report hidden thinking before the first text arrives. Never infer it from another request.
                if(firstThought==null && firstAnswer==null && !string.IsNullOrEmpty(id) &&
                    last.Slots?.Any(slot=>slot.RequestId==id && slot.Stage=="思考中")==true)
                    firstThought=clock.ElapsedMilliseconds;
                start=firstThought;end=firstAnswer;
                a=output.ToString();r=rationale.ToString();
                output.Clear();rationale.Clear();
                update=requestId!=id;
                requestId=id;
            }
            long now=clock.ElapsedMilliseconds;
            if(shownTenth!=now/100){shownTenth=now/100;liveTime.Text=$"本轮用时 {now/1000d:0.0} 秒";}
            if(start!=null)thoughtTime=Math.Max(0,(end??now)-start.Value);
            int stage=end!=null?2:start!=null?1:0;
            panel.Tick(now-(end??start??0),stage,end!=null?thoughtTime:null,reason.Text.Length>0 || r.Length>0);
            if(responding!=(stage==1)){responding=stage==1;update=true;}
            if(update)RefreshChat();
            if(a.Length==0 && r.Length==0)return;
            bool scroll=pinToEnd;
            if (r.Length>0)
            {
                bool followReason=reason.ExtentHeight-reason.ViewportHeight-reason.VerticalOffset<36;
                reason.AppendText(r);
                if(followReason && reason.IsVisible)reason.ScrollToEnd();
            }
            if (a.Length>0)
            {
                answer.Visibility=Visibility.Visible;
                answer.AppendText(a);
            }
            if (scroll) messages.ScrollToEnd();
        }
        var ticker=new DispatcherTimer(DispatcherPriority.Background) {Interval=TimeSpan.FromMilliseconds(65)};
        ticker.Tick+=(_,_)=>Flush();ticker.Start();
        bool interrupted=false;
        try
        {
            var history=turns.Append(turn).ToArray();
            var stats = await Task.Run(()=> LocalCompletions.StreamAsync(plan.Port,plan.Alias,history,requestedLevel,plan.MaxTokens,plan.Temperature,false,Receive,cancel.Token));
            NotifyCompleted(plan,stats);
            cancel.Token.ThrowIfCancellationRequested();
            Flush();
            var parts=new List<string>();
            if (stats.Generated>=0) parts.Add($"输出 {stats.Generated} token");
            if (stats.FirstMs is double first) parts.Add($"首 token {first/1000:F2} 秒");
            if (stats.Generated>0 && stats.GenerateMs>0) parts.Add($"平均 {stats.Generated*1000.0/stats.GenerateMs:F1} tok/s");
            parts.Add($"耗时 {stats.ElapsedMs/1000:F2} 秒");
            if (stats.Finish=="length") parts.Add("触及输出或上下文上限");
            if(level=="none"&&reason.Text.Length>0)parts.Add("已请求关闭思考，模型仍返回了思考内容");
            if (answer.Text.Length==0)
            {
                parts.Add("仅返回思考过程，本轮未加入上下文");
                chatStatus.Text="已保留草稿和附件，可调整思考强度或输出上限。";
            }
            else
            {
                turns.Add(turn);turns.Add(new("assistant",answer.Text));
                var attachments=files.Select(f=>f.Name).Concat(imageName is {} name?[name]:Array.Empty<string>()).ToArray();
                archive.Add(new(input,plan.Alias,answer.Text,attachments,turn));
                prompt.Clear();files.Clear();SetImage(null,null,null);
                ticker.Stop();
                await SaveConversationAsync(plan,input);
            }
            foot.Text=string.Join("    ·    ",parts);
        }
        catch(Exception ex)
        {
            interrupted=true;Flush();
            var status=cancel.IsCancellationRequested?"已停止    /    本轮未加入上下文":
                ex is OperationCanceledException?"本机服务连续 30 分钟未返回数据，已超时":"未完成    /    "+ex.Message;
            foot.Text=status+$"    ·    {clock.Elapsed.TotalSeconds:0.0} 秒";
            chatStatus.Text="已保留草稿和附件，可修改后重新发送。";
        }
        finally
        {
            ticker.Stop();clock.Stop();panel.Finish(thoughtTime,interrupted);
            chatStop=null;requestId=null;responding=false;RefreshChat();
            FormatReply(panel);
            if(pinToEnd)messages.ScrollToEnd();
            if (chat.IsVisible) prompt.Focus();
        }
    }
}
