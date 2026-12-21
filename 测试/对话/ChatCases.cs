using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModelDock;

public sealed partial class WorkloadController
{
    static void CheckCase(bool ok,string what)
    {
        if(!ok)throw new Exception("FAILED  "+what);
        Console.WriteLine("PASS  "+what);
    }
    static void Click(Button b)
    {
        if(!b.IsEnabled)throw new Exception("Disabled action "+b.Content);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void CheckText(string dir)
    {
        PromptFile Read(string name)=>PromptFiles.Read(Path.Combine(dir,name),default);
        bool Invalid(string name)
        {
            try {Read(name);return false;}
            catch(InvalidDataException){return true;}
            catch(System.Xml.XmlException){return true;}
        }
        void Create(string path,params (string entry,string text)[] entries)
        {
            using var fs=File.Create(Path.Combine(dir,path));
            using var zip=new ZipArchive(fs,ZipArchiveMode.Create);
            foreach(var (name,text) in entries)
            {
                using var output=new StreamWriter(zip.CreateEntry(name).Open());
                output.Write(text);
            }
        }
        File.WriteAllText(Path.Combine(dir,"数据.csv"),"月份,下载量\n八月,120\n九月,165",Encoding.Unicode);
        File.WriteAllText(Path.Combine(dir,"测算.py"),"def percent(a,b):\n    return (b/a - 1) * 100\n");
        File.WriteAllText(Path.Combine(dir,"中文.txt"),"简体中文",CodePagesEncodingProvider.Instance.GetEncoding(54936)!);
        CheckCase(Read("数据.csv").Text.Contains("八月")&&Read("测算.py").Text.StartsWith("def")&&Read("中文.txt").Text=="简体中文",
            "UTF-8, UTF-16 BOM and GB18030 attachments");
        File.WriteAllText(Path.Combine(dir,"over.txt"),new string('a',100001));
        File.WriteAllBytes(Path.Combine(dir,"binary.md"),new byte[]{65,0,2,0,0});
        File.WriteAllText(Path.Combine(dir,"half.txt"),new string('a',50001));
        using(var fs=File.Create(Path.Combine(dir,"big.txt")))fs.SetLength(1048577);
        using(var fs=File.Create(Path.Combine(dir,"big.docx")))fs.SetLength(8388609);
        CheckCase(Invalid("over.txt")&&Invalid("binary.md")&&Invalid("big.txt")&&Invalid("big.docx")&&Invalid("unknown.exe"),
            "oversize, binary and unsupported file rejection");
        Create("note.docx",("word/document.xml","<w:document xmlns:w='word'><w:p><w:t>需求</w:t><w:tab/><w:t>1</w:t><w:br/><w:t>2</w:t></w:p></w:document>"),
            ("word/vbaProject.bin","ignored"),("word/_rels/document.xml.rels","ignored"));
        CheckCase(Read("note.docx").Text=="需求\t1\n2\n","Word body only, excludes links and macros");
        Create("report.xlsx",("xl/worksheets/sheet1.xml","<sheet><row><c r='A1' t='s'><v>0</v></c><c r='B1'><f>hidden-formula</f><v>24</v></c><c r='C1' t='inlineStr'><is><t>标签</t></is></c></row></sheet>"),
            ("xl/sharedStrings.xml","<sst><si><t>月份</t></si></sst>"));
        var sheet=Read("report.xlsx").Text;
        CheckCase(sheet.Contains("A1=月份")&&sheet.Contains("B1=24")&&sheet.Contains("C1=标签")&&!sheet.Contains("formula"),
            "Excel shared, inline and cached values only");
        Create("deck.pptx",("ppt/slides/slide10.xml","<p><t>last</t></p>"),("ppt/slides/slide2.xml","<p><t>first</t></p>"));
        var slides=Read("deck.pptx").Text;
        CheckCase(slides.Contains("first")&&slides.IndexOf("last")>slides.IndexOf("first"),"slide text in numeric order");
        Create("bad.docx",("word/document.xml","<!DOCTYPE foo [<!ENTITY test 'hidden'>]><foo><t>&test;</t></foo>"));
        CheckCase(Invalid("bad.docx"),"Office parser rejects DTD");
        var split=new ReasoningStream();
        var chunks=new[]{" \n<th","ink>first ","part</th","ink>final <think> stays"}.Select(v=>split.Split(v)).ToArray();
        CheckCase(string.Concat(chunks.Select(c=>c.Thought))=="first part"&&string.Concat(chunks.Select(c=>c.Answer))=="final <think> stays",
            "split reasoning tags and literal tags in answer");
    }

    internal async Task TestInteraction(Action<string,int,int> render)
    {
        ResetChat();
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct=timer.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var usage=new List<(RunPlan Plan,CompletionStats Stats,bool IsUI)>();
        void Observe(RunPlan plan,CompletionStats stats)=>usage.Add((plan,stats,chat.Dispatcher.CheckAccess()));
        Completed+=Observe;
        var port=((IPEndPoint)server.LocalEndpoint).Port;
        Update(new RunPlan(new("Qwen4 35B A3B","example.basalt","Basalt"),new("Basalt","0.8.0",""),Port:port),new Snapshot("就绪",true,AnswerNow:true));
        string dir=Path.Combine(AppContext.BaseDirectory,"inputs");
        Directory.CreateDirectory(dir);
        CheckText(dir);
        string PathOf(string n)=>Path.Combine(dir,n);
        async Task WaitFor(Func<bool> yes)
        {
            while(!yes())await Task.Delay(20,ct);
        }
        CheckCase(!send.IsEnabled && !HasDraft,"empty drafts cannot send");
        var textData=new DataObject(DataFormats.UnicodeText,"普通文字");
        CheckCase(!PasteAttachment(textData),"ordinary paste stays with the editor");
        textData.SetData(DataFormats.FileDrop,new[]{PathOf("数据.csv")});
        CheckCase(!PasteAttachment(textData)&&filesStop==null,"dictation text takes priority over a secondary file format");
        var bitmap=BitmapSource.Create(18,14,96,96,PixelFormats.Bgr32,null,new byte[18*14*4],18*4);
        bitmap.Freeze();
        var data=new DataObject(DataFormats.Bitmap,bitmap,false);
        CheckCase(PasteAttachment(data),"paste handles in-memory bitmap");
        await WaitFor(()=>filesStop==null);
        CheckCase(imageThumb?.PixelWidth==18 && imageUri?.StartsWith("data:image/png;base64,")==true && send.IsEnabled &&
            HasDraft && !server.Pending(),"pasted screenshot stays in draft until send");
        var fromExplorer=new DataObject(DataFormats.FileDrop,new[]{PathOf("数据.csv"),PathOf("测算.py")},false);
        CheckCase(PasteAttachment(fromExplorer),"paste handles file drops");
        await WaitFor(()=>filesStop==null);
        CheckCase(files.Count==2 && imageThumb!=null && chips.Children.Count==3,"files and image share one draft");
        ResetChat();RefreshChat();
        await AddFilesAsync(Enumerable.Repeat(PathOf("测算.py"),7).ToArray());
        CheckCase(files.Count==0 && !HasDraft,"file count guard");
        await AddFilesAsync(new[]{PathOf("half.txt"),PathOf("half.txt")});
        CheckCase(files.Count==0 && !HasDraft,"combined character guard");
        await AddFilesAsync(new[]{PathOf("数据.csv"),PathOf("测算.py"),PathOf("note.docx")});
        CheckCase(HasDraft && chips.Children.Count==3,"multi-file selection creates preview chips");
        var lastChip=(StackPanel)((Border)chips.Children[2]).Child;
        Click((Button)lastChip.Children[1]);
        CheckCase(files.Count==2 && chips.Children.Count==2 && !files.Any(f=>f.Name=="note.docx"),"individual attachment removal");
        await AddFilesAsync(new[]{PathOf("note.docx"),PathOf("bad.docx")});
        CheckCase(files.Count==2 && filesStop==null,"atomic failure leaves original files untouched");

        prompt.Text="请计算，给出公式。";prompt.CaretIndex=3;
        var voiceReply=new TaskCompletionSource<string?>();
        VoiceInput=t=>voiceReply.Task;
        Click(voice);
        CheckCase(voiceStop!=null && !send.IsEnabled && !fresh.IsEnabled && voice.IsEnabled,"transcribing blocks accidental send and clear");
        render("voice",1166,821);
        voiceReply.SetResult("下载量环比增长率");
        await Task.Delay(25,ct);
        CheckCase(prompt.Text=="请计算下载量环比增长率，给出公式。" && !server.Pending() && !Busy,"voice inserts at caret without sending");
        prompt.Undo();
        CheckCase(prompt.Text=="请计算，给出公式。","voice insertion can be undone independently");
        prompt.Redo();
        CheckCase(prompt.Text=="请计算下载量环比增长率，给出公式。","redo voice insertion");
        VoiceInput=async t=>{await Task.Delay(15000,t);return "unexpected";};
        string draft=prompt.Text;
        Click(voice);Click(voice);await Task.Delay(25,ct);
        CheckCase(prompt.Text==draft && !Busy && send.IsEnabled && !server.Pending(),"voice cancellation keeps text");
        VoiceInput=_=>Task.FromResult<string?>(null);Click(voice);
        CheckCase(prompt.Text==draft && !Busy,"empty voice result leaves draft intact");
        DescribeFiles();
        render("files",1166,821);render("files",800,521);

        var sending=SendAsync();
        using var first=await server.AcceptTcpClientAsync(ct);
        string request=await ReadRequest(first,ct);
        using(var json=JsonDocument.Parse(request[(request.IndexOf('\n')+1)..]))
        {
            string body=json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            CheckCase(body.Contains("八月,120")&&body.Contains("def percent")&&body.EndsWith(draft)&&!body.Contains(dir)&&!body.Contains("note.docx"),
                "model receives extracted file text plus corrected voice input, no directory or discarded file");
        }
        render("await",1166,821);
        var socket=first.GetStream();
        async Task Write(string response)=>await socket.WriteAsync(Encoding.UTF8.GetBytes(response),ct);
        await Write("HTTP/1.1 200 OK\r\nX-Request-Id: stream-01\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
        async Task Delta(string text)=>await Write("data: "+JsonSerializer.Serialize(new { choices=new[]{new { delta=new { content=text } } } })+"\n\n");
        var row=(Grid)stream.Children[stream.Children.Count-1];
        var stack=(StackPanel)row.Children[1];
        var bodyPanel=(StackPanel)((Border)stack.Children[0]).Child;
        var fold=(Button)((Grid)bodyPanel.Children[0]).Children[2];
        var thoughts=(Border)bodyPanel.Children[1];
        void SlotState(string id)=>Update(active,new Snapshot("就绪",true,AnswerNow:true,
            Slots:new[]{new Slot(0,"思考中",12,0,8192,null,null,id)}));
        SlotState("someone-else");
        await WaitFor(()=>ChatRequestId=="stream-01");
        CheckCase(!CanAnswerNow && fold.Visibility==Visibility.Collapsed,"other active chat cannot affect thinking controls");
        SlotState("stream-01");
        await WaitFor(()=>CanAnswerNow);
        CheckCase(fold.Visibility==Visibility.Collapsed,"matching hidden thinking shows phase without fabricated trace");
        await Delta("<thi");await Delta("nk>对照表格和代码中的数值，核对公式与百分比单位。");
        await WaitFor(()=>fold.Visibility==Visibility.Visible);
        CheckCase(ChatRequestId=="stream-01" && reply.Visibility==Visibility.Visible && !fresh.IsEnabled,"thinking and answer-now scoped to this stream");
        Click(fold);CheckCase(thoughts.Visibility==Visibility.Collapsed,"collapse during thinking");
        Click(fold);CheckCase(thoughts.Visibility==Visibility.Visible,"reopen during thinking");
        await Task.Delay(225,ct);
        render("thinking",1166,821);render("thinking",800,521);
        Click(reply);
        using(var replyClient=await server.AcceptTcpClientAsync(ct))
        {
            var content=await ReadRequest(replyClient,ct);
            CheckCase(content.StartsWith("POST /v1/answer_now")&&content.Contains("stream-01")&&!CanAnswerNow,"answer-now click targets exact request once");
            await replyClient.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray(),ct);
        }
        await Delta("</thi");await Delta("nk>九月下载量环比增长 37.5%。");
        await WaitFor(()=>!responding);
        CheckCase(thoughts.Visibility==Visibility.Collapsed,"thinking collapses when answer starts");
        render("answering",1166,821);
        await Write("data: {\"choices\":[{\"finish_reason\":\"stop\"}],\"usage\":{\"completion_tokens\":18}}\n\ndata: [DONE]\n\n");
        await sending.WaitAsync(ct);
        CheckCase(usage.Count==1 && usage[0].Plan==active && usage[0].Stats is {Prompt:-1,Generated:18,Cached:-1} &&
            usage[0].IsUI,"one completion on UI dispatcher with source plan and real counts");
        CheckCase(turns.Count==2 && turns[1].Text=="九月下载量环比增长 37.5%。" && !HasDraft && HasConversation && !Busy && !CanAnswerNow,
            "complete response commits answer without reasoning and clears attachments");
        render("answered",1166,821);
        var saved=conversation??throw new Exception("completed conversation was not saved");
        var savedTurns=turns.ToArray();
        CheckCase(File.Exists(ConversationPath(saved.Id))&&conversations.Count==1,"completed reply is listed and saved locally");
        NewConversation();
        CheckCase(turns.Count==0&&conversations.Count==1,"new chat leaves completed history intact");
        var reopened=new WorkloadController(Path.GetDirectoryName(conversationFolder)!);
        reopened.InitChat();
        await WaitFor(()=>reopened.conversations.Count==1);
        CheckCase(await reopened.OpenConversationAsync(saved)&&reopened.turns.SequenceEqual(savedTurns)&&
            reopened.turns[0].Text.Contains("def percent"),"a fresh controller restores messages and extracted attachments");
        CheckCase(await OpenConversationAsync(saved),"sidebar session can be resumed");
        SelectConversation(saved);
        render("history",1166,821);
        var bad=saved with{Id=Guid.NewGuid()};
        await File.WriteAllTextAsync(ConversationPath(bad.Id),System.Text.Json.JsonSerializer.Serialize(bad)+"\n[]",ct);
        CheckCase(!await OpenConversationAsync(bad)&&conversation==saved&&turns.SequenceEqual(savedTurns),
            "invalid saved messages leave the current conversation open");
        await AddFilesAsync(new[]{PathOf("note.docx")});
        prompt.Text="继续";
        var canceled=SendAsync();
        using var second=await server.AcceptTcpClientAsync(ct);
        await ReadRequest(second,ct);
        Click(send);await canceled.WaitAsync(ct);
        CheckCase(usage.Count==1,"cancelled requests do not count as completed");
        await Task.Run(()=>NotifyCompleted(usage[0].Plan,usage[0].Stats));
        await WaitFor(()=>usage.Count==2);
        Completed-=Observe;
        CheckCase(usage[1].IsUI,"worker completion returns to UI dispatcher");
        CheckCase(!Busy && HasDraft && files.Count==1 && prompt.Text=="继续" && turns.Count==2 && !CanAnswerNow,
            "stop button before first token restores files and message");
        ResetChat();RefreshChat();
        CheckCase(!HasDraft && !HasConversation && files.Count==0 && turns.Count==0 && !copyChat.IsEnabled,"clear resets chat state");
        var detached=new WorkloadController(dir);
        int changes=0;
        detached.CapabilitiesChanged+=()=>changes++;
        detached.Update(active,new Snapshot("就绪",true));
        using(var probe=await server.AcceptTcpClientAsync(ct))
        {
            var get=await ReadRequest(probe,ct);
            CheckCase(get.StartsWith("GET /v1/models ")&&detached.chat.Children.Count==0,
                "capability check runs before opening chat and never posts a prompt");
            var response="""{"data":[{"id":"qwen4","architecture":{"input_modalities":["text"]},"reasoning":{"supported_efforts":["none","low","high","max"],"default_effort":"high"}}]}""";
            await probe.GetStream().WriteAsync(Encoding.UTF8.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n"+response),ct);
            await WaitFor(()=>changes==1);
        }
        detached.InitChat();detached.RefreshChat();
        CheckCase(!detached.attach.IsEnabled&&detached.levels.SequenceEqual(["none","default","low","high","xhigh"])&&
            detached.effort.SelectedItem as string=="默认","chat honors advertised levels and loaded vision state");
        detached.effort.SelectedIndex=2;
        detached.Update(active! with{MaxTokens=65536},new Snapshot("就绪",true));
        CheckCase(detached.effort.SelectedIndex==2&&!server.Pending(),"output edits retain per-chat effort without extra probes");
        detached.Update(null,new Snapshot("未启动"));
        CheckCase(changes==2&&detached.Capabilities==null&&!detached.effort.IsEnabled,"unloading resets the active capabilities");
    }

    static async Task<string> ReadRequest(TcpClient client,CancellationToken ct)
    {
        var source=client.GetStream();
        using var reader=new StreamReader(source,Encoding.ASCII,false,1024,true);
        var first=await reader.ReadLineAsync(ct);
        int size=0;bool chunked=false;
        while(await reader.ReadLineAsync(ct) is {Length:>0} header)
        {
            if(header.StartsWith("Content-Length:"))size=int.Parse(header[15..]);
            if(header.Contains("chunked"))chunked=true;
        }
        var data=new StringBuilder();
        do
        {
            if(chunked)size=Convert.ToInt32(await reader.ReadLineAsync(ct),16);
            var buf=new char[size];
            if(size>0)await reader.ReadBlockAsync(buf.AsMemory(),ct);
            data.Append(buf);
            if(chunked)await reader.ReadLineAsync(ct);
        }while(chunked&&size>0);
        return first+"\n"+data;
    }
}
