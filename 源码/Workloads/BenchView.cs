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
using System.Windows.Media;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class WorkloadController
{
    readonly List<BenchRecord> records = new();
    BenchRecord? baseline,candidate;
    Grid benchBody=null!;
    TextBlock benchStatus=null!;
    Button test=null!, import=null!, export=null!;
    bool loaded;
    static readonly string[] TestKeys = {"short","long","four","two","deep"};

    int graphMetric;
    static readonly string[] Metrics={"输出速度","输入速度","完成耗时","首个 token"};

    void InitBench()
    {
        var page=Put(bench,Gap(Layout(null,new double[]{36,15,0,-1}),28,22,28,18));
        var header=Put(page,Layout(new double[]{0,-1,-1,-1}));
        Put(header,Label("性能对比",23,Ink,true));
        import=Put(header,ActionButton("in","导入",ImportBench),1);
        export=Put(header,Gap(ActionButton("out","导出",ExportBench),9,0,12),2);
        test=Put(header,ActionButton("new","新建测试",StartTest,"Primary"),3);
        benchBody=new Grid();
        Put(page,new ScrollViewer{Content=benchBody,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly},0,2);
        benchStatus=Put(page,Gap(Label("正在读取记录…",12,Muted),2,9,2),0,3);
        SetBenchBusy(false);
        _=ReadHistoryAsync();
    }

    async Task ReadHistoryAsync()
    {
        var (history,bad)=await Task.Run(() =>
        {
            var history=new List<BenchRecord>();int failed=0;
            try
            {
                if(Directory.Exists(historyFolder))
                {
                    var files=Directory.GetFiles(historyFolder,"*.json").OrderDescending().Take(40).Reverse();
                    foreach(var path in files)
                    {
                        try {history.AddRange(BenchRecord.ReadHistory(path));}
                        catch {failed++;}
                    }
                }
            }
            catch { failed++; }
            return (history,failed);
        });
        loaded=true;
        if(history.Count>0) Add(history);
        else DrawBench();
        SetBenchBusy(false);
        if(bad>0) SetInfo($"已跳过 {bad} 个无法读取的历史文件。请选择原始明细或重新导入。",true);
    }

    void SetInfo(string message,bool warning=false)
    {
        benchStatus.Text=message; benchStatus.ToolTip=message;
        benchStatus.Foreground=warning?Rust:Muted;
        benchStatus.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
    }
    void Add(IEnumerable<BenchRecord> items)
    {
        foreach(var item in items)
        {
            records.RemoveAll(x=>x.Created==item.Created && x.Version==item.Version && x.Title==item.Title);
            records.Add(item);
        }
        candidate=records[^1];
        baseline=records.SkipLast(1).LastOrDefault(x=>x.Method==candidate.Method && x.Title==candidate.Title && x.Version!=candidate.Version)
            ?? records.SkipLast(1).LastOrDefault(x=>x.Method==candidate.Method && x.Title==candidate.Title)
            ?? records.SkipLast(1).LastOrDefault(x=>x.Method==candidate.Method);
        DrawBench();
    }
    void SetBenchBusy(bool busy)
    {
        string title=busy?"停止测试":"新建测试";
        if((test.Tag as bool?)!=busy)
        {
            test.Content=Row(Icon(busy?"stop":"new",16,Brushes.White),Gap(Label(title,13,Brushes.White,true),7));
            if(busy)test.Background=test.BorderBrush=Rust;
            else {test.ClearValue(Control.BackgroundProperty);test.ClearValue(Control.BorderBrushProperty);}
            System.Windows.Automation.AutomationProperties.SetName(test,title);
            test.Tag=busy;
        }
        test.IsEnabled=loaded;
        test.Visibility=busy || candidate!=null ? Visibility.Visible : Visibility.Collapsed;
        import.Visibility=export.Visibility=candidate!=null?Visibility.Visible:Visibility.Collapsed;
        import.IsEnabled=loaded && !busy;
        export.IsEnabled=loaded && !busy && candidate!=null;
        benchBody.IsEnabled=loaded && !busy;
    }

    BenchRecord[] Showing() => new[]{baseline,candidate}.OfType<BenchRecord>().ToArray();
    static string ShortName(string key)=>key switch
    {
        "short"=>"短输入生成","long"=>"长输入后生成","deep"=>"长文压力测试","four"=>"4 路端到端吞吐",_=>"2 路端到端吞吐"
    };
    static string? Different(BenchRecord a,BenchRecord b)
    {
        var p=a.Plan;var q=b.Plan;
        if (a.Method!=b.Method) return "测试方法不同";
        if (a.Unlinked || b.Unlinked) return "CSV 缺少运行配置";
        if (a.Device!=b.Device) return "测试环境不同";
        if (!string.Equals(p.Model.Path,q.Model.Path,StringComparison.OrdinalIgnoreCase))return "模型文件不同";
        if (p.ContextK!=q.ContextK || p.KV!=q.KV || p.Parallel!=q.Parallel || p.Vision!=q.Vision || p.Draft!=q.Draft || p.Gpu!=q.Gpu) return "运行参数不同";
        if (!a.Samples.Select(s=>s.PromptHash).SequenceEqual(b.Samples.Select(s=>s.PromptHash)))return "输入或轮数不同";
        return null;
    }
    void DrawBench()
    {
        benchBody.Children.Clear();
        SetBenchBusy(benchStop!=null);
        SetInfo("");
        if(candidate==null)
        {
            var empty=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            empty.Children.Add(Illustration(false));
            var title=Gap(Label("还没有测试记录",16,Ink,true),0,14,0,6);title.HorizontalAlignment=HorizontalAlignment.Center;
            empty.Children.Add(title);
            var actions=Gap(Row(ActionButton("in","导入记录",ImportBench),
                Gap(ActionButton("new","新建测试",StartTest,"Primary"),10)),0,16);
            actions.HorizontalAlignment=HorizontalAlignment.Center;
            empty.Children.Add(actions);
            var frame=Card(empty);frame.MinHeight=325;frame.Background=Fade(60,"#F5FBFF","#FFFFFF","#FEFBFF");Put(benchBody,frame);
            return;
        }
        var a=baseline??candidate;
        var b=baseline==null?null:candidate;
        bool hasFirst=Showing().Any(r=>r.Samples.Any(x=>x.Stats.FirstMs!=null));
        bool hasRead=Showing().Any(r=>r.Samples.Any(x=>x.Stats.PromptMs>0 && x.Stats.Prompt>0));
        if((graphMetric==3 && !hasFirst)||(graphMetric==1 && !hasRead))graphMetric=0;
        var model=Put(benchBody,Layout(null,new double[]{-1,14,0}));
        var picks=Layout(new double[]{0,50,0});
        picks.Margin=new Thickness(20,16,20,16);
        Put(picks,RecordSelector(a,false));
        Put(picks,RecordSelector(b,true),2);
        var swap=Put(picks,Glyph("switch","互换两条记录",()=>
        {
            (baseline,candidate)=(candidate,baseline);
            DrawBench();
        }),1);
        swap.Background=Brushes.White;swap.BorderBrush=Line;
        swap.Width=swap.Height=31;
        swap.IsEnabled=b!=null;
        var versionCard=Put(model,Card(picks));
        versionCard.Background=Fade(7,"#EFF6FF","#F7F8FF","#FFFFFF","#F7FDFC","#ECFBF8");
        versionCard.BorderBrush=Paint("#D8E6F3");

        var plot=Layout(null,new double[]{62,33,0,51});
        plot.Margin=new Thickness(21,2,21,0);
        var header=Put(plot,Layout(new double[]{0,-1}));
        var titleLine=Put(header,Layout(new double[]{-1,0}));
        Put(titleLine,Label("测试结果",16,Ink,true));
        string better=graphMetric<=1?"tok/s，越高越好":"秒，越短越好";
        var direction=Put(titleLine,Gap(Label(better,12,Muted),14),1);
        direction.ToolTip=graphMetric switch
        {
            0=>"单路按生成阶段计时。多路按整组输出量除以总耗时。",
            1=>"按服务报告的输入量减去缓存命中量，再除以读取耗时。缓存未知时按总输入计算。",
            2=>"从首个请求发出至整组全部完成的平均耗时。",
            _=>"从请求发出至首段文字或思考内容返回的中位耗时。"
        };
        var modes=Row();
        for(int j=0;j<Metrics.Length;j++)
        {
            int n=j;
            if((n==3&&!hasFirst)||(n==1&&!hasRead))continue;
            var toggle=Btn(Metrics[n],()=>{if(graphMetric!=n){graphMetric=n;DrawBench();}});
            bool on=n==graphMetric;
            toggle.FontSize=12;toggle.Height=29;toggle.Padding=new Thickness(13,0,13,0);
            toggle.Background=on?Brushes.White:Brushes.Transparent;toggle.BorderBrush=on?Line:Brushes.Transparent;
            toggle.Foreground=on?Accent:Body;toggle.FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;
            modes.Children.Add(toggle);
        }
        Put(header,new Border{Child=modes,Background=Quiet,CornerRadius=new CornerRadius(8),Padding=new Thickness(2),VerticalAlignment=VerticalAlignment.Center},1);
        var rows=TestKeys.Where(k=>a.Calculate(k)!=null||b?.Calculate(k)!=null).Select(k=>
            (Key:k,A:ReadMetric(a,k),B:ReadMetric(b,k))).ToArray();
        double max=rows.SelectMany(p=>new[]{p.A,p.B}).Max()??1;
        var diff=b==null?null:Different(a,b);
        var key=Put(plot,ChartGrid(b!=null),0,1);
        key.Background=Quiet;
        Put(key,Gap(Label("场景",12,Muted),12));
        Put(key,Gap(Label(Metrics[graphMetric],12,Muted),3),1);
        Put(key,Legend("A",Blue),2);
        if(b!=null)
        {
            Put(key,Legend("B",Accent),3);
            var gain=Put(key,Gap(Label("B 相比 A",12,Muted),0,0,10),4);
            gain.HorizontalAlignment=HorizontalAlignment.Right;
        }
        var lines=Put(plot,Layout(null,new double[rows.Length]),0,2);
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            var band=Put(lines,BenchmarkRow(row.Key,row.A,row.B,max,diff==null,b!=null),0,i);
            band.MinHeight=61;
            band.ToolTip=SampleTip(row.Key,a,b);
            Put(lines,Rule(),0,i).VerticalAlignment=VerticalAlignment.Bottom;
        }
        var bottom=Put(plot,Layout(new double[]{-1,0,-1}),0,3);
        Put(bottom,new Border{Height=7,Width=7,CornerRadius=new CornerRadius(4),Background=diff==null?Blue:Rust});
        string device=b==null || a.Device==b.Device?a.Device:"设备不同";
        var foot=Put(bottom,Gap(Label(diff==null?device:diff+"，仅并列展示",12,diff==null?Muted:Rust),9,0,12),1);
        foot.ToolTip=device;
        Put(bottom,Link($"查看明细（{Showing().Sum(r=>r.Samples.Length)}）",Details),2);
        model.RowDefinitions[2].MaxHeight=158+rows.Length*133;
        Put(model,Card(plot),0,2);
    }

    static FrameworkElement Legend(string label,Brush brush)
    {
        var box=Row(new Border{Width=13,Height=7,CornerRadius=new CornerRadius(2),Background=brush},
            Gap(Label(label,12,Body,true),6));
        box.HorizontalAlignment=HorizontalAlignment.Right;box.Margin=new Thickness(0,0,8,0);
        return box;
    }
    static Grid ChartGrid(bool compare)=>Layout(compare ? new double[]{136,0,91,91,92} : new double[]{136,0,110});

    static string SampleTip(string key,BenchRecord a,BenchRecord? b)
    {
        static string Describe(string letter,BenchScore? score)=>score==null?letter+"  未测":
            $"{letter}   {score.Count} 组   /   平均输入 {score.Input:F0}   /   平均输出 {score.Output:F0} token";
        return Describe("A",a.Calculate(key))+(b!=null?"\n"+Describe("B",b.Calculate(key)):"");
    }

    Grid RecordSelector(BenchRecord? record,bool second)
    {
        var slot=Layout(new double[]{39,0,-1},new double[]{34,26,22});
        slot.Margin=new Thickness(second?7:0,0,second?0:7,0);
        var mark=Label(second?"B":"A",14,Brushes.White,true);
        mark.HorizontalAlignment=HorizontalAlignment.Center;
        var badge=Put(slot,new Border{Width=29,Height=29,CornerRadius=new CornerRadius(8),Background=second?Ocean:Sky,
            Child=mark,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center});
        var choose=Put(slot,Btn("",()=>{}),1);
        choose.Background=choose.BorderBrush=Brushes.Transparent;choose.Padding=new Thickness(3,0,5,0);
        choose.HorizontalAlignment=HorizontalAlignment.Left;
        var label=Layout(new double[]{0,-1});
        var version=Put(label,Label(record?.Version??"选择对比记录",16,record==null?Muted:Ink,true));
        Put(label,Gap(Icon("down",15,Muted),8),1);
        choose.Content=label;
        choose.ToolTip=record==null?"添加对比":"更换测试记录";
        System.Windows.Automation.AutomationProperties.SetName(choose,(second?"B  ":"A  ")+version.Text);
        choose.Click+=(_,_)=>ShowRecords(choose,second);
        if(record==null)
        {
            var hint=Put(slot,Gap(Label(records.Count>1?"选择另一条测试记录":"再跑一组测试，或导入历史记录",12,Muted),4),1,1);
            Grid.SetColumnSpan(hint,2);
            return slot;
        }
        var caption=Put(slot,Gap(Label(record.Title,13,Body),4,0,8),1,1);
        Grid.SetColumnSpan(caption,2);
        caption.ToolTip=record.Title;
        if(record.Unlinked)
        {
            var note=Put(slot,Gap(Label($"未关联模型   ·   文件时间 {record.Created.LocalDateTime:g}",12,Muted),4),1,2);
            Grid.SetColumnSpan(note,2);
            return slot;
        }
        var use=Put(slot,Link("保存方案",()=>
        {
            var plan=record.Plan with {Engine=record.Plan.Engine with {Path=""}};
            SavePlan?.Invoke(plan,$"{record.Version} · {record.Plan.Parallel} 路");
        }),2);
        use.ToolTip="保存为运行方案，保留本次测试的引擎版本和配置";
        var p=record.Plan;
        string date=record.Created.LocalDateTime.ToString("MM-dd HH:mm");
        string settings=$"{p.ContextK}K   ·   {p.Parallel} 路   ·   {p.KV.ToUpperInvariant()} KV";
        var context=Put(slot,Gap(Label(settings+"     /     "+date,12,Muted),4),1,2);
        Grid.SetColumnSpan(context,2);
        context.ToolTip=$"{record.Device}\n{settings}   /   图片 {p.Vision}   /   推测解码 {p.Draft}\n{record.Created.LocalDateTime:g}";
        return slot;
    }

    void ShowRecords(Button anchor,bool second)
    {
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontFamily=UiFont,FontSize=13,MaxHeight=384,MaxWidth=520};
        menu.SetResourceReference(FrameworkElement.StyleProperty,"DockContextMenu");
        var importRecords=new MenuItem{Header="导入记录…",Icon=new TextBlock{Text="\uE8B5",FontFamily=new("Segoe MDL2 Assets"),FontSize=14,Foreground=Accent}};
        importRecords.Click+=(_,_)=>ImportBench();
        menu.Items.Add(importRecords);
        if(records.Count>0)menu.Items.Add(new Separator());
        var choice=second?(baseline==null?null:candidate):baseline??candidate;
        var other=second?baseline??candidate:baseline==null?null:candidate;
        foreach(var rec in records.AsEnumerable().Reverse())
        {
            var caption=rec.ToString();
            var item=new MenuItem { Header=new TextBlock{Text=caption,TextTrimming=TextTrimming.CharacterEllipsis},
                IsChecked=ReferenceEquals(choice,rec),IsEnabled=!ReferenceEquals(other,rec)||baseline!=null,
                ToolTip=caption+"\n"+rec.Device };
            System.Windows.Automation.AutomationProperties.SetName(item,caption);
            item.Click+=(_,_)=>{
                if(ReferenceEquals(other,rec)) (baseline,candidate)=(candidate,baseline);
                else if(second){baseline??=candidate;candidate=rec;}
                else if (baseline==null) candidate=rec;
                else baseline=rec;
                DrawBench();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    double? ReadMetric(BenchRecord? record,string key)
    {
        if(record?.Calculate(key) is not { } score)return null;
        if(graphMetric==0)return score.Rate;
        if(graphMetric==2)return score.Wall;
        var samples=record.Samples.Where(x=>x.Test==key).Select(x=>x.Stats).ToArray();
        if(graphMetric==1)
        {
            if(samples.Any(x=>x.Prompt<=0 || x.PromptMs<=0))return null;
            return samples.Sum(x=>(double)Math.Max(0,x.Prompt-Math.Max(0,x.Cached)))*1000/samples.Sum(x=>x.PromptMs);
        }
        var first=samples.Where(x=>x.FirstMs!=null).Select(x=>x.FirstMs!.Value).Order().ToArray();
        if(first.Length==0)return null;
        int mid=first.Length/2;
        return (first[mid]+first[(first.Length-1)/2])/2000;
    }

    Grid BenchmarkRow(string key,double? a,double? b,double max,bool comparable,bool showB)
    {
        var band=ChartGrid(showB);
        var note=Put(band,Gap(new StackPanel{VerticalAlignment=VerticalAlignment.Center},12));
        var record=(baseline??candidate)!;
        var range=record.Calculate(key)??candidate!.Calculate(key)!;
        string title=key switch
        {
            "short"=>"短输入","long"=>"长输入","two"=>"双路合计","four"=>"四路合计",_=>"超长输入"
        };
        string caption=key is "two" or "four"?$"{range.Count} 组":range.Input<=0?$"{range.Count} 次":
            (range.Input>=1024?$"约 {Math.Round(range.Input/1024):F0}K":"约 "+Math.Round(range.Input)+" token")+$"  ·  {range.Count} 次";
        note.Children.Add(Label(title,14,Ink,true));
        note.Children.Add(Gap(Label(caption,12,Muted),0,5));
        var pair=Put(band,Gap(new StackPanel {VerticalAlignment=VerticalAlignment.Center},3,0,5),1);
        foreach(var (rate,column) in new[]{(a,2),(b,3)})
        {
            if(column==3 && !showB)continue;
            double ratio=max>0 && rate>0 && double.IsFinite(max)?Math.Min(rate.Value/max,1):0;
            var lane=new Grid{Height=11,Margin=new Thickness(0,4,0,4)};
            lane.ColumnDefinitions.Add(new(){Width=new GridLength(ratio,GridUnitType.Star)});
            lane.ColumnDefinitions.Add(new(){Width=new GridLength(1-ratio,GridUnitType.Star)});
            Put(lane,new Border{Background=column==2?WaveA:WaveB,CornerRadius=new CornerRadius(5.5)});
            pair.Children.Add(lane);
            var value=Put(band,Gap(Label(rate?.ToString(graphMetric>=2?"F3":"N2")??"—",14,Ink,true),0,0,8),column);
            value.HorizontalAlignment=HorizontalAlignment.Right;
            value.ToolTip=rate==null?"未测或引擎未提供计时数据":rate.ToString();
        }
        if(showB)
        {
            double? change=comparable && a>0 && b!=null?(b/a-1)*100:null;
            bool better=graphMetric<=1?change>0:change<0;
            bool flat=change==null || Math.Abs(change.Value)<0.005;
            var delta=Label(change==null?"—":change.Value.ToString("+0.00;-0.00;0.00",CultureInfo.InvariantCulture)+"%",
                12,flat?Muted:better?Accent:Rust,true);
            delta.HorizontalAlignment=HorizontalAlignment.Center;
            var mark=Put(band,Gap(new Border{Child=delta,CornerRadius=new CornerRadius(5),Height=25,Width=75,
                Background=flat?Quiet:better?LightGreen:LightOrange,HorizontalAlignment=HorizontalAlignment.Right},0,0,7),4);
            mark.ToolTip=change==null?"测试条件不同或缺少对照数据":$"B 对比 A    {delta.Text}";
        }
        return band;
    }
}
