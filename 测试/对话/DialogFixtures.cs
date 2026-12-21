using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModelDock;

// Linked only into the detached test project, never the application.
public sealed partial class WorkloadController
{
    internal void ThreadExample()
    {
        ResetChat();
        void Turn(string question,string answer,string metrics)
        {
            AddQuestion(question);
            var p=AddReply("qwen4");
            p.Answer.Text=answer;
            p.Answer.Visibility=Visibility.Visible;
            p.Note.Text=metrics;
            p.Tick(80,2,null);p.Finish(null);FormatReply(p);
            archive.Add(new(question,"qwen4",answer,[],new("user",question)));
        }
        Turn("缓存命中率怎么算？","缓存命中率 = 命中缓存的输入 token 数 ÷ 全部输入 token 数。","输出 24 token    ·    首 token 0.21 秒    ·    耗时 0.36 秒");
        Turn("假设我开了四路并发，同一个时段总共输入 8,192 个 token，其中 6,144 个命中缓存。\n我想知道这组的命中率，还需要重新处理多少个 token？",
            "这组的缓存命中率是 **75%**。\n\n- 命中缓存的部分为 6,144 ÷ 8,192 = 75%\n- 仍需计算 8,192 − 6,144 = **2,048** 个 token", "输出 68 token    ·    首 token 0.18 秒    ·    平均 178.4 tok/s    ·    耗时 0.56 秒");
        RefreshChat();
    }
    internal void LongExample()
    {
        ResetChat();
        AddQuestion(string.Concat(Enumerable.Repeat("一组很长的测试数据，请帮我核对。",12)));
        var p=AddReply(new string('a',96));
        p.Answer.Text=string.Concat(Enumerable.Repeat("用于检查长行换行。",24));
        p.Answer.Visibility=Visibility.Visible;
        p.Thinking.Text="核对各列单位。";
        p.Tick(50,2,2040);p.Finish(2040);
        p.Note.Text="输出 260 token    ·    首 token 0.27 秒    ·    平均 175.5 tok/s    ·    耗时 1.75 秒";
        FormatReply(p);
        prompt.Text=string.Join("\n",Enumerable.Repeat("请保留这条长草稿。",10));
        RefreshChat();
    }
    internal void CheckThreadLayout()
    {
        var ask=(Grid)stream.Children[0];
        var response=(Grid)stream.Children[1];
        var user=(Border)ask.Children[2];
        var assistant=(Border)response.Children[0];
        var userEdge=user.TranslatePoint(new Point(user.ActualWidth,0),stream).X;
        var aiEdge=assistant.TranslatePoint(new Point(),stream).X;
        var offset=response.TranslatePoint(new Point(),stream).Y-ask.ActualHeight;
        if(Math.Abs(userEdge-stream.ActualWidth)>1 || Math.Abs(aiEdge)>1 || Math.Abs(offset-15)>1 ||
            Math.Abs(user.ActualWidth-assistant.ActualWidth)>1 || prompt.ActualHeight>143 || stream.ActualWidth>975)
            throw new Exception($"layout {userEdge}/{stream.ActualWidth}, {aiEdge}, {offset}, {prompt.ActualHeight}");
        Console.WriteLine("PASS  mirrored avatar alignment and 15px inter-message rhythm");
    }
    internal void ConversationExample()
    {
        ResetChat();
        AddQuestion("怎么快速计算一个模型的生成速度？写个 Python 示例。");
        var panel=AddReply("Qwen4-35B-A3B");
        panel.Note.Text="输出 128 token    ·    首 token 0.42 秒    ·    平均 206.1 tok/s    ·    耗时 1.04 秒";
        panel.Thinking.Text="区分读取与输出时间。";
        panel.Tick(420,2,610);panel.Finish(610);
        panel.Answer.Text="## 计算生成速度\n只计算**生成阶段**。例如输出 1,024 个 token 用了 5 秒，速度是 @204.8 tok/s@。\n\n"+
          "@@@python\ndef decode_speed(tokens: int, seconds: float):\n    return tokens / seconds if seconds > 0 else None\n\nprint(decode_speed(1024, 5))\n@@@\n\n"+
          "| 指标 | Token 数 | 速度 |\n|---|---|---|\n| 生成 | 1,024 | 204.8 tok/s |\n| 输入 | 4,096 | 8,192 tok/s |";
        panel.Answer.Text=panel.Answer.Text.Replace('@',(char)96);
        panel.Answer.Visibility=Visibility.Visible;
        FormatReply(panel);
        if(panel.Body.Children.OfType<StackPanel>().FirstOrDefault() is not { } rendered ||
           !rendered.Children.OfType<RichTextBox>().Any() || rendered.Children.OfType<Border>().Count()<2)
            throw new Exception("markdown structure");
        if(FormatMarkdown(new string('*',90001))!=null)throw new Exception("markdown size guard");
        archive.Add(new("text","model",panel.Answer.Text,[],new("user","text"))); RefreshChat();
        Console.WriteLine("PASS  bounded markdown, table and code structure");
    }
    internal void ChatOfflineExample()
    {
        ResetChat();
        Update(null,new Snapshot("未启动"));
        if(send.IsEnabled || attach.IsEnabled || copyChat.IsEnabled)throw new Exception("unloaded state");
        Console.WriteLine("PASS  unloaded chat controls");
    }
    internal void ChatAttachmentExample(string image)
    {
        ResetChat();
        var pic=LoadImage(image);
        SetImage(pic.Uri,"屏幕截图.png",pic.Preview);RefreshChat();
        if(imageThumb==null || imageThumb.PixelWidth>512||imageThumb.PixelHeight>512) throw new Exception("thumbnail");
        Console.WriteLine("PASS  bounded local PNG preview");
    }
    internal void CompareExample(int mode)
    {
        if(!loaded)throw new Exception("historical load did not complete");
        if(mode==0)
        {
            if(records.Count!=0 || candidate!=null) throw new Exception("fresh profile loaded records");
            Add(Check.TestReports());
            graphMetric=2;
            if(baseline==null || candidate==null || Math.Round(ReadMetric(baseline,"short")!.Value,2)!=2.55)
                throw new Exception("latency");
            if(Different(baseline,candidate)==null || BuildMarkdown(Showing()).Contains(" KV"))
                throw new Exception("missing metadata treated as known settings");
            Console.WriteLine("PASS  clean benchmark history, imported CSV reports omit unavailable runtime parameters");
            DrawBench();
        }
        if(mode==1)
        {
            graphMetric=1;
            if(ReadMetric(candidate,"long")!=16384)
                throw new Exception("prefill rate");
            DrawBench();
        }
        if(mode==2)
        {
            baseline=null;
            graphMetric=0;
            DrawBench();
        }
        if(mode==3)
        {
            records.Clear();
            candidate=null;
            DrawBench();
            if(test.Visibility!=Visibility.Collapsed)throw new Exception("duplicate action");
            SetBenchBusy(true);
            if(test.Visibility!=Visibility.Visible || !test.IsEnabled)throw new Exception("no cancel button");
            SetBenchBusy(false);
            Console.WriteLine("PASS  first benchmark keeps stop action visible");
        }
        if(mode==4)
        {
            var a=Check.TestReports()[0] with {Method="ModelDock-v1",Plan=new(new("Example","demo.gguf","llama.cpp"),new("llama.cpp","test",""))};
            var b=a with { Device="other" };
            if(Different(a,b)==null || Different(a,a)!=null)throw new Exception("device comparison");
            Add(new[]{a with {Samples=a.Samples.Take(1).ToArray()}});
            Console.WriteLine("PASS  suppress delta for different devices");
        }
    }
}
