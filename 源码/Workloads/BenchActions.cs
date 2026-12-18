using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class WorkloadController
{
    // The desktop host can supply its existing hardware sample without a second GPU probe.
    public Func<string>? DeviceLabel {get; set;}

    void StartTest()
    {
        if(benchStop!=null) {benchStop.Cancel();SetInfo("正在停止测试…");return;}
        if(active is not { } plan || !last.Ready)
        {
            SetInfo("请先启动模型。",true);
            if(Window.GetWindow(bench) is { } owner && MessageBox.Show(owner,"测试需要已经启动的模型。前往运行页吗？",
                "新建测试",MessageBoxButton.OKCancel,MessageBoxImage.Information)==MessageBoxResult.OK) GoRun?.Invoke();
            return;
        }
        if (Busy || last.Running>0 || last.Queued>0) {SetInfo("模型正忙，请稍后再测。",true);return;}
        var dlg=Dialog(bench,"新建测试",480);
        var panel=new StackPanel {Margin=new Thickness(24)};
        panel.Children.Add(Label(plan.Model.Name,16,Ink,true));
        panel.Children.Add(Gap(Label($"{plan.Engine.Kind} {plan.Engine.Version}    /    {plan.ContextK}K 上下文    /    可用 {last.Capacity??plan.Parallel} 路",13,Muted),0,8,0,14));
        ComboBox Pick(string label, int[] options, int index)
        {
            var row=Gap(Layout(new double[]{0,235}),0,12);
            Put(row,Label(label,13,Body,true));
            var value=Put(row,new ComboBox { ItemsSource=options,SelectedIndex=index,FontSize=13,Height=33 },1);
            System.Windows.Automation.AutomationProperties.SetName(value,label);
            panel.Children.Add(row);return value;
        }
        var rounds=Pick("测试轮数",new[]{1,3,6},0);
        var lanes=Pick("并发请求数",new[]{1,2,4},Math.Min(plan.Parallel,last.Capacity??plan.Parallel) switch { >=4=>2,>=2=>1,_=>0 });
        bool longOk=plan.ContextK>64;
        var more=new CheckBox
        {
            Content=longOk?"加测 64K 长输入":"长输入需大于 64K 的上下文",
            IsEnabled=longOk, IsChecked=false, Margin=new Thickness(0,18,0,10),FontSize=13,Foreground=Body
        };
        panel.Children.Add(more);
        var note=Gap(Label("",12,Muted),0,5,0,6);
        var warning=Gap(Label("",12,Rust),0,0,0,14);
        panel.Children.Add(note);panel.Children.Add(warning);
        void Summary()
        {
            int count=(int)lanes.SelectedItem;
            int queries=(int)rounds.SelectedItem*(1+(more.IsChecked==true?1:0)+(count>1?count:0));
            note.Text=$"预热 1 次   ·   {queries} 个文本请求   ·   温度 0   ·   关闭思考";
            bool overload=count>(last.Capacity??plan.Parallel);
            warning.Text=overload?"并发数超出容量，多余请求会排队。":"测试期间请暂停其他调用。";
            warning.Foreground=overload?Rust:Muted;
        }
        rounds.SelectionChanged+=(_,_)=>Summary();
        lanes.SelectionChanged+=(_,_)=>Summary();
        more.Checked+=(_,_)=>Summary();more.Unchecked+=(_,_)=>Summary();
        Summary();
        var actions=Layout(new double[]{0,-1,-1});
        Put(actions,Gap(Btn("取消",()=>dlg.DialogResult=false,null,82),0,0,10),1).IsCancel=true;
        Put(actions,Btn("开始测试",()=>dlg.DialogResult=true,"Primary",115),2);
        panel.Children.Add(actions);
        dlg.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        if(dlg.ShowDialog()==true)
        {
            if (active!=plan || !last.Ready || Busy || last.Running>0 || last.Queued>0)
            { SetInfo("服务状态已变化，请在当前模型空闲后再试。",true); return; }
            _=RunBenchmarkAsync(plan,(int)rounds.SelectedItem,more.IsChecked==true,(int)lanes.SelectedItem);
        }
    }

    async Task RunBenchmarkAsync(RunPlan plan,int rounds,bool useLong,int lanes)
    {
        using var cancel=new CancellationTokenSource();
        benchStop=cancel;SetBenchBusy(true);RefreshChat();
        try
        {
            var progress=new Progress<string>(s=>{ if (benchStop==cancel)SetInfo(s); });
            string hardware=DeviceLabel?.Invoke() ?? $"{Environment.MachineName}    /    GPU {plan.Gpu}    /    {plan.Engine.Backend}";
            var report=await Task.Run(()=>BenchRunner.RunAsync(plan,hardware,rounds,useLong,lanes,progress,cancel.Token,NotifyCompleted));
            cancel.Token.ThrowIfCancellationRequested();
            Add(new[]{report});
            try
            {
                await Task.Run(()=>report.Save(historyFolder));
                SetInfo($"已保存 {report.Samples.Length} 条统计，已排除预热。");
            }
            catch (Exception e) {SetInfo("当前结果仅保留在内存中，请手动导出。 "+e.Message,true);}
        }
        catch(OperationCanceledException) when (cancel.IsCancellationRequested) {SetInfo("已停止测试，未保存不完整的记录。");}
        catch(Exception e) {SetInfo("测试未完成    /    "+e.Message,true);}
        finally { benchStop=null;SetBenchBusy(false);RefreshChat(); }
    }

    async void ImportBench()
    {
        if(!loaded || benchStop!=null)return;
        var dialog=new OpenFileDialog{Title="导入性能记录",Filter="ModelDock 记录或原版 Basalt 明细|*.json;*.csv"};
        try
        {
            if(dialog.ShowDialog(Window.GetWindow(bench))!=true)return;
            loaded=false; SetBenchBusy(false);
            string path=dialog.FileName;
            var imported=await Task.Run(()=>BenchRecord.Import(path));
            Add(imported);
            SetInfo($"已导入 {imported.Length} 份记录供本次查看，共 {imported.Sum(x=>x.Samples.Length)} 条响应。");
        }
        catch(Exception e){ SetInfo("导入失败    /    "+e.Message,true); }
        finally {loaded=true;SetBenchBusy(false);}
    }

    async void ExportBench()
    {
        var shown=Showing();
        if(shown.Length==0){ SetInfo("请先选择或生成性能记录。",true);return; }
        var dialog=new SaveFileDialog { Filter="Markdown 报告|*.md|ModelDock 可导入数据（含本机路径）|*.json",
            Title="导出报告",FileName="ModelDock-性能对比-"+DateTime.Now.ToString("yyyyMMdd-HHmmss") };
        try
        {
            if(dialog.ShowDialog(Window.GetWindow(bench))!=true)return;
            string destination=dialog.FileName;
            var ext=Path.GetExtension(destination).ToLowerInvariant();
            if (ext is not (".md" or ".json")) {SetInfo("请选择 .md 或 .json 文件名。",true);return;}
            var json=ext==".json";
            string data=json?BenchRecord.Json(shown):BuildMarkdown(shown);
            await File.WriteAllTextAsync(destination,data,Encoding.UTF8);
            SetInfo("已导出到 "+destination);
        }
        catch(Exception e){ SetInfo("导出失败    /    "+e.Message,true); }
    }

    static string BuildMarkdown(BenchRecord[] shown)
    {
        var sb=new StringBuilder("# ModelDock 性能记录\n\n单路按引擎生成耗时测算，多路按整组首发到全部完成计时。没有阶段耗时时显示 —。仅统计文本，不含预热请求。\n");
        if(shown.Length==2 && Different(shown[0],shown[1]) is { } note) sb.AppendLine("\n"+note+"，仅供并列参考。");
        foreach(var item in shown)
        {
            var p=item.Plan;
            sb.AppendLine($"\n## {item.Version} · {item.Title}\n");
            sb.AppendLine(item.Unlinked
                ? $"文件时间 {item.Created.LocalDateTime:g} · CSV 未记录模型、设备和运行配置\n"
                : $"{item.Created.LocalDateTime:g} · {item.Device} · {p.ContextK}K · {p.Parallel} 并发 · {p.KV} KV · 图片 {p.Vision} · 推测解码 {p.Draft} · 方法 {item.Method}\n");
            sb.AppendLine("| 项目 | 组数 | 平均输入 token | 平均输出 token | 速度 tok/s | 平均组耗时 s |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|");
            foreach(var key in TestKeys)
            {
                if (item.Calculate(key) is not { } score)continue;
                sb.AppendLine($"| {ShortName(key)} | {score.Count} | {score.Input:F0} | {score.Output:F0} | {score.Rate?.ToString("F2")??"—"} | {score.Wall:F2} |");
            }
            sb.AppendLine("\n| 分组 | 路 | 输入 | 缓存 | 输出 | 首 token ms | 生成 ms | 总计 ms | 完成原因 |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach(var x in item.Samples)
            {
                var s=x.Stats;
                sb.AppendLine($"| {x.Group} | {x.Lane} | {CountText(s.Prompt)} | {CountText(s.Cached)} | {s.Generated} | {s.FirstMs?.ToString("F1")??"—"} | {s.GenerateMs:F1} | {s.ElapsedMs:F1} | {s.Finish} |");
            }
        }
        return sb.ToString();
    }

    static string CountText(int n)=>n<0?"—":n.ToString();
    void Details()
    {
        var shown=Showing();
        if(shown.Length==0)return;
        var w=Dialog(bench,"响应明细",1140);
        var list=new DataGrid
        {
            ItemsSource=shown.SelectMany((rec,idx)=>rec.Samples.Select(x=> new
            {
                引擎=(idx==0?"A   ":"B   ")+rec.Version, 分组=x.Group, 路=x.Lane, 输入=CountText(x.Stats.Prompt), 缓存=CountText(x.Stats.Cached),
                输出=x.Stats.Generated, 首个毫秒=x.Stats.FirstMs?.ToString("F1")??"—",
                读取毫秒=x.Stats.PromptMs>0?x.Stats.PromptMs.ToString("F1"):"—",
                生成毫秒=x.Stats.GenerateMs>0?x.Stats.GenerateMs.ToString("F1"):"—",
                总计秒=(x.Stats.ElapsedMs/1000).ToString("F2"), 组耗时秒=(x.BatchMs/1000).ToString("F2"),原因=x.Stats.Finish
            })).ToArray(), IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush=Line,
            RowHeight=31,ColumnHeaderHeight=35,FontSize=12,Foreground=Body,BorderBrush=Line,
            RowBackground=Brushes.White,AlternatingRowBackground=Paint("#F7F9FA"),Background=Brushes.White,
            HeadersVisibility=DataGridHeadersVisibility.Column,Height=Math.Min(540,SystemParameters.WorkArea.Height*.66),
            ColumnWidth=new DataGridLength(1,DataGridLengthUnitType.Star), MinColumnWidth=60,EnableRowVirtualization=true
        };
        var header=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty,Quiet));
        header.Setters.Add(new Setter(Control.ForegroundProperty,Body));
        header.Setters.Add(new Setter(Control.FontWeightProperty,FontWeights.SemiBold));
        header.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(6,0,4,0)));
        list.ColumnHeaderStyle=header;
        list.AutoGeneratingColumn+=(_,e)=>
        {
            if(e.PropertyName=="引擎")e.Column.Width=new DataGridLength(145);
            if(e.PropertyName=="分组")e.Column.Width=new DataGridLength(99);
            if(e.PropertyName=="路")e.Column.Width=new DataGridLength(60);
            if(e.PropertyName=="首个毫秒"){e.Column.Header="首 token ms";e.Column.Width=new DataGridLength(109);}
            var cell=new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(6,0,4,0)));
            cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            if(e.Column is DataGridTextColumn text)text.ElementStyle=cell;
        };
        var p=new StackPanel{Margin=new Thickness(19)};
        p.Children.Add(Gap(Label($"响应明细   /   {shown.Sum(x=>x.Samples.Length)} 条",16,Ink,true),0,0,0,13));
        p.Children.Add(list);w.Content=p;w.ShowDialog();
    }
}
