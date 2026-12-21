using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ModelDock;

public sealed partial class WorkloadController
{
    readonly string conversationFolder;
    readonly List<Exchange> archive=new();
    readonly ObservableCollection<ConversationEntry> conversations=new();
    static readonly JsonSerializerOptions ConversationJson=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    sealed record Exchange(string Question,string Name,string Answer,string[] Attachments,PromptTurn User)
    {
        [JsonIgnore]
        public string DisplayQuestion=>string.Concat(Attachments.Select(name=>"〔"+name+"〕\n"))+Question;
    }
    sealed record ConversationEntry(Guid Id,string Title,string Model,string Alias);
    ConversationEntry? conversation;
    ListBox historyList=null!;
    Button newConversation=null!;
    bool historyBusy,selectingHistory,historySaved=true;
    bool? historyVisible;
    string ConversationHint=>$"启动 {conversation?.Alias} 以继续此对话，或新建对话。";
    bool ConversationMatches()=>conversation==null||active is {} plan&&
        conversation.Model.Equals(plan.Model.Path,StringComparison.OrdinalIgnoreCase)&&conversation.Alias==plan.Alias;
    string ConversationPath(Guid id)=>Path.Combine(conversationFolder,id.ToString("N")+".jsonl");

    void InitChatHistory(Grid layout,Grid top)
    {
        var sidebar=Layout(null,[-1,0]);
        sidebar.Margin=new Thickness(9);
        var card=Put(layout,Card(sidebar));
        card.Width=184;
        card.HorizontalAlignment=HorizontalAlignment.Left;
        Panel.SetZIndex(card,1);
        Put(top,Gap(Glyph("history","显示或隐藏对话记录",Toggle),0,0,8));
        newConversation=Put(sidebar,ActionButton("new","新建对话",NewConversation,"Soft"));
        historyList=Put(sidebar,new ListBox
        {
            ItemsSource=conversations,
            BorderThickness=new Thickness(0),Margin=new Thickness(0,8,0,0),FontSize=13
        },0,1);
        var title=new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(ConversationEntry.Title)));
        title.SetBinding(FrameworkElement.ToolTipProperty,new System.Windows.Data.Binding(nameof(ConversationEntry.Title)));
        title.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        title.SetValue(TextBlock.MarginProperty,new Thickness(5,5,5,5));
        historyList.ItemTemplate=new DataTemplate{VisualTree=title};
        var itemStyle=new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        historyList.ItemContainerStyle=itemStyle;
        ScrollViewer.SetHorizontalScrollBarVisibility(historyList,ScrollBarVisibility.Disabled);
        System.Windows.Automation.AutomationProperties.SetName(historyList,"对话记录");
        historyList.SelectionChanged+=async (_,_)=>
        {
            if(selectingHistory||historyList.SelectedItem is not ConversationEntry entry||entry==conversation)return;
            if(await OpenConversationAsync(entry)&&layout.ActualWidth<815)
            {
                historyVisible=false;
                Arrange();
            }
        };
        void Toggle()
        {
            historyVisible=card.Visibility!=Visibility.Visible;
            Arrange();
        }
        void Arrange()
        {
            bool compact=layout.ActualWidth<815;
            bool visible=historyVisible??!compact;
            layout.ColumnDefinitions[0].Width=new GridLength(visible&&!compact?198:0);
            Grid.SetColumn(card,compact?1:0);
            card.Margin=compact?new Thickness(0,51,0,0):new Thickness(0);
            card.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        }
        layout.SizeChanged+=(_,_)=>Arrange();
        Arrange();
    }

    void SelectConversation(ConversationEntry? entry)
    {
        selectingHistory=true;
        try
        {
            historyList.SelectedItem=entry;
            if(entry!=null)historyList.ScrollIntoView(entry);
        }
        finally {selectingHistory=false;}
    }

    async Task LoadConversationListAsync()
    {
        try
        {
            var entries=await Task.Run(()=>
            {
                if(!Directory.Exists(conversationFolder))return Array.Empty<ConversationEntry>();
                var result=new List<ConversationEntry>();
                foreach(var file in new DirectoryInfo(conversationFolder).EnumerateFiles("*.jsonl").OrderByDescending(f=>f.LastWriteTimeUtc))
                {
                    if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"N",out var id))continue;
                    try
                    {
                        using var reader=file.OpenText();
                        if(ReadConversationHeader(reader) is {} entry&&entry.Id==id)result.Add(entry);
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
                }
                return result.ToArray();
            });
            foreach(var entry in entries)
                if(!conversations.Any(saved=>saved.Id==entry.Id))conversations.Add(entry);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            chatStatus.Text="无法读取本地对话记录。"+e.Message;
        }
    }

    static ConversationEntry? ReadConversationHeader(StreamReader reader)
    {
        // The first line contains metadata only. Listing conversations leaves
        // the messages and attached images on disk until a session is opened.
        var line=new StringBuilder();
        while(line.Length<262_144&&reader.Read() is >=0 and int ch)
        {
            if(ch=='\n')
            {
                var entry=JsonSerializer.Deserialize<ConversationEntry>(line.ToString());
                if(entry is {Title.Length:>0,Model.Length:>0,Alias.Length:>0})return entry;
                break;
            }
            line.Append((char)ch);
        }
        return null;
    }

    async Task SaveConversationAsync(RunPlan plan,string question)
    {
        if(conversation==null)
        {
            var title=question.Replace('\n',' ').Replace('\r',' ').Replace('\t',' ').EnumerateRunes().Take(41).ToArray();
            conversation=new ConversationEntry(Guid.NewGuid(),string.Concat(title.Take(40))+(title.Length>40?"…":""),
                plan.Model.Path,plan.Alias);
        }
        var entry=conversation;
        var rows=archive.ToArray();
        string path=ConversationPath(entry.Id);
        try
        {
            await Task.Run(()=>
            {
                Directory.CreateDirectory(conversationFolder);
                string temp=path+"."+Path.GetRandomFileName();
                try
                {
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        output.Write(JsonSerializer.SerializeToUtf8Bytes(entry,ConversationJson));
                        output.WriteByte((byte)'\n');
                        JsonSerializer.Serialize(output,rows,ConversationJson);
                    }
                    File.Move(temp,path,true);
                }
                finally {File.Delete(temp);}
            });
            historySaved=true;
            SelectConversation(null);
            conversations.Remove(entry);
            conversations.Insert(0,entry);
            SelectConversation(entry);
            chatStatus.Text=$"已保存 · {archive.Count} 轮";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        {
            historySaved=false;
            chatStatus.Text="对话未能保存，仍可复制当前内容。"+e.Message;
        }
    }

    bool ConfirmLeaving()
    {
        if(!HasDraft&&historySaved)return true;
        var message=historySaved?"切换后将清空当前草稿和附件。":"最新回复未能保存，离开后将丢失未保存的内容。";
        return MessageBox.Show(Window.GetWindow(chat),message,"切换对话",MessageBoxButton.OKCancel,
            MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
    }

    void NewConversation()
    {
        if(EditingLocked||!ConfirmLeaving())return;
        ResetChat();
        historySaved=true;
        SelectConversation(null);
        RefreshChat();
        prompt.Focus();
    }

    async Task<bool> OpenConversationAsync(ConversationEntry entry)
    {
        if(EditingLocked||!ConfirmLeaving())
        {
            SelectConversation(conversation);
            return false;
        }
        historyBusy=true;RefreshChat();
        try
        {
            var rows=await Task.Run(()=>
            {
                using var reader=File.OpenText(ConversationPath(entry.Id));
                if(reader.BaseStream.Length>400_000_000||ReadConversationHeader(reader)!=entry)
                    throw new InvalidDataException("对话文件无效。");
                var saved=JsonSerializer.Deserialize<Exchange[]>(reader.ReadToEnd(),ConversationJson);
                if(saved==null||saved.Length==0||saved.Any(row=>row is not {Question:not null,Name:not null,Answer:not null,
                    Attachments:not null,User:{Role:"user",Text:not null}}))
                    throw new InvalidDataException("对话消息无效。");
                return saved;
            });
            ResetChat();
            conversation=entry;
            historySaved=true;
            foreach(var row in rows)
            {
                archive.Add(row);
                turns.Add(row.User);
                turns.Add(new("assistant",row.Answer));
                AddQuestion(row.Question,string.Join(" · ",row.Attachments));
                var panel=AddReply(row.Name);
                panel.Answer.Text=row.Answer;
                panel.Answer.Visibility=Visibility.Visible;
                panel.Finish(null);
                FormatReply(panel);
            }
            chatStatus.Text=ConversationMatches()?$"已打开 · {archive.Count} 轮":ConversationHint;
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SelectConversation(conversation);
            chatStatus.Text="无法打开对话。"+e.Message;
            return false;
        }
        finally {historyBusy=false;RefreshChat();}
    }

    async Task ConfirmClearAsync()
    {
        if(EditingLocked||(!HasConversation&&!HasDraft))return;
        var entry=conversation;
        var question=entry==null?"清空当前对话、草稿和附件？":"删除该对话的本地记录，并清空当前草稿和附件？";
        if(MessageBox.Show(Window.GetWindow(chat),question,"清空对话",MessageBoxButton.OKCancel,
            MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        historyBusy=true;RefreshChat();
        try
        {
            if(entry!=null)
            {
                await Task.Run(()=>File.Delete(ConversationPath(entry.Id)));
                SelectConversation(null);
                conversations.Remove(entry);
            }
            ResetChat();
            historySaved=true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {chatStatus.Text="无法删除本地对话。"+e.Message;}
        finally {historyBusy=false;RefreshChat();prompt.Focus();}
    }
}
