using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace ModelDock;

public sealed partial class LibraryController
{
    private readonly Grid tasks=GridOf("49,58,*,44");
    private readonly StackPanel transfers=Stack(true),taskFilters=Stack(false);
    private readonly TextBlock taskCounts=Caption(""),taskSpeed=Right("",Blue,13,true);
    private int taskFilter;
    private readonly List<TransferItem> queue;
    private bool pumping;
    private sealed record TransferItem
    {
        public required DownloadSpec Spec {get;set;}
        public string Status {get;set;}="已暂停";
        public long Bytes {get;set;}
        public bool Completed {get;set;}
        public string? Error {get;set;}
        [JsonIgnore]public double Rate;
        [JsonIgnore]public bool Trial;
        [JsonIgnore]public bool Queued;
        [JsonIgnore]public CancellationTokenSource? Token;
        [JsonIgnore]public Action<Transfer>? Refresh;
    }
    private void SetupTasks()
    {
        tasks.Margin=new Thickness(28,22,28,18);
        var header=Columns("*,113,9,110,9,110");header.Margin=new Thickness(0,-8,0,0);
        var start=IconButton("全部继续","\uE768",()=>
        {
            foreach(var job in queue.Where(d=>!d.Completed&&!d.Queued&&d.Token==null))Schedule(job);
            SaveQueue();DrawTasks();_=PumpAsync();
        },"Soft");
        var pause=IconButton("全部暂停","\uE769",()=>
        {
            foreach(var job in queue.Where(x=>x.Queued||x.Token!=null))Pause(job);
            SaveQueue();DrawTasks();
        });
        var clear=IconButton("清除已完成","\uE8B3",()=>{queue.RemoveAll(d=>d.Completed);SaveQueue();SavePrefs();DrawTasks();});
        clear.ToolTip="仅清除记录，保留模型文件。";
        start.Height=pause.Height=clear.Height=34;
        Add(header,Text("下载任务",23,Ink,true));Add(header,start,1);Add(header,pause,3);Add(header,clear,5);Add(tasks,header);
        var filters=Columns("*,195");Add(filters,taskFilters);Add(filters,taskSpeed,1);Add(tasks,filters,row:1);
        var table=GridOf("44,*");
        var columns=Columns("2.8*,1.85*,121,170");columns.Margin=new Thickness(20,0,20,0);
        Add(columns,Caption("模型包 / 仓库"));Add(columns,Caption("下载进度"),1);Add(columns,Caption("状态 / 剩余时间"),2);
        Add(columns,Right("操作",Muted,12),3);
        Add(table,new Border{Child=columns,Background=BrushOf("#F3F6F5"),CornerRadius=new CornerRadius(12,12,0,0)});
        transfers.Margin=new Thickness(20,0,20,0);
        Add(table,Scroll(transfers),row:1);
        Add(tasks,Card(table),row:2);
        var bottom=Columns("*,160");bottom.Margin=new Thickness(0,6,0,0);
        Add(bottom,taskCounts);
        Add(bottom,IconButton("打开下载目录","\uE8B7",()=>Open(DownloadFolder),"Link"),1);
        Add(tasks,bottom,row:3);
        queue.RemoveAll(d=>
        {
            try { d.Spec.Validate();return false; }
            catch(Exception e) when(e is NullReferenceException or ArgumentException or InvalidDataException or IndexOutOfRangeException or OverflowException or IOException)
            { return true; }
        });
        foreach(var d in queue)
        {
            if(!d.Completed){d.Status=d.Error==null?"已暂停":"下载失败";d.Bytes=PendingSize(d.Spec);}
            else if(!Directory.Exists(d.Spec.Destination)){d.Status="目录已移动";d.Completed=false;d.Bytes=0;}
            else prefs.Sources[d.Spec.Destination]=d.Spec.Id;
        }
        DrawTasks();
    }
    private bool SaveQueue()=>Save("下载",queue.Select(job=>job with{
        Spec=job.Spec with{Root=DefaultFolders.ToStored(job.Spec.Root)}
    }).ToArray());
    public event Action? GoSearch;
    public event Action<string>? TrialReady;
    private bool Enqueue(DownloadSpec spec,bool trial=false)
    {
        var old=queue.FirstOrDefault(d=>d.Spec.Destination.Equals(spec.Destination,StringComparison.OrdinalIgnoreCase));
        if(old!=null)
        {
            if(old.Token!=null||old.Queued){Tell("下载任务已存在。");return true;}
            queue.Remove(old);
        }
        var item=new TransferItem{Spec=spec,Trial=trial,Queued=true,Status="等待下载"};
        queue.Add(item);
        if(!SaveQueue())
        {
            queue.Remove(item);if(old!=null)queue.Add(old);Tell("下载任务无法写入，请检查程序数据目录。");return false;
        }
        taskFilter=0;DrawTasks();_=PumpAsync();return true;
    }
    private async Task PumpAsync()
    {
        if(pumping||disposed)return;
        pumping=true;
        try
        {
            while(!disposed&&queue.FirstOrDefault(j=>j.Queued) is { } job)
            {
                using var cancel=new CancellationTokenSource();job.Token=cancel;
                job.Queued=false;job.Status="准备中";
                DrawTasks();
                IProgress<Transfer> progress=new Progress<Transfer>(t=>
                {
                    if(job.Token!=cancel||disposed)return;
                    job.Status=t.Status;job.Bytes=t.Bytes;job.Rate=t.Speed;job.Refresh?.Invoke(t);
                    taskSpeed.Text=t.Speed>0?"当前速度    "+Size((long)t.Speed)+"/s":"";
                });
                try
                {
                    await Task.Run(()=>PackageDownload.RunAsync(job.Spec,hub,progress.Report,cancel.Token),cancel.Token);
                    job.Bytes=job.Spec.Bytes;job.Completed=true;job.Error=null;job.Status="已完成";
                    if(!disposed)
                    {
                        prefs.Sources[job.Spec.Destination]=job.Spec.Id;
                        SavePrefs();
                        if(job.Trial)TrialReady?.Invoke(job.Spec.Destination);
                        AddRoot(job.Spec.Destination);
                    }
                }
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){job.Status="已暂停";}
                catch(Exception ex){job.Error=SafeError(ex);job.Status="下载失败";}
                finally
                {
                    job.Token=null;job.Rate=0;
                    if(!job.Completed)job.Bytes=PendingSize(job.Spec);
                    if(!disposed){SaveQueue();DrawTasks();}
                }
            }
        }
        finally{pumping=false;}
    }

    private static long PendingSize(DownloadSpec spec)
    {
        try
        {
            string folder=spec.Staging;
            return spec.Files.Sum(f=>new FileInfo(Path.Combine(folder,f.Name)) is {Exists:true} fi?Math.Min(f.Size,fi.Length):0);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return 0;}
    }
    private static void Pause(TransferItem item)
    {
        item.Queued=false;
        item.Status=item.Token==null?"已暂停":"暂停中";
        item.Token?.Cancel();
    }
    private static void Schedule(TransferItem item)
    {
        item.Queued=true;item.Status="等待下载";item.Error=null;
    }
    private void TaskAction(TransferItem job)
    {
        if(job.Completed)
        {
            var root=job.Spec.Destination+"\\";
            var pack=catalog.Packs.FirstOrDefault(x=>x.Aliases.Any(path=>path.StartsWith(root,StringComparison.OrdinalIgnoreCase)));
            if(pack==null)
            {
                if(Directory.Exists(job.Spec.Destination))AddRoot(job.Spec.Destination);
                Tell("未在库中找到对应模型，请检查文件和主权重格式。");
            }
            else SelectPack?.Invoke(pack.Model);
            return;
        }
        if(job.Token!=null||job.Queued)Pause(job);else Schedule(job);
        SaveQueue();DrawTasks();_=PumpAsync();
    }
    private void RemoveTransfer(TransferItem job)
    {
        if(job.Token!=null){Tell("请先暂停此任务，再移除记录。");return;}
        if(!job.Completed&&MessageBox.Show("移除任务后保留暂存文件。重新添加同一版本仍可续传。\n\n"+job.Spec.Staging,
            "移除下载任务",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
        queue.Remove(job);SaveQueue();DrawTasks();
    }
    private static void OpenTransfer(TransferItem job)
    {
        string folder=job.Completed?job.Spec.Destination:job.Spec.Staging;
        Open(Directory.Exists(folder)?folder:job.Spec.Root);
    }
    private static string Eta(Transfer state,long size)
    {
        if(state.Speed<=0||state.Bytes>=size)return "";
        var eta=TimeSpan.FromSeconds(Math.Min(31536000,(size-state.Bytes)/state.Speed));
        if(eta.TotalHours>=24)return $"约 {eta.TotalDays:0.0} 天";
        if(eta.TotalHours>=1)return $"约 {eta.Hours} 时 {eta.Minutes} 分";
        if(eta.TotalMinutes>=1)return $"约 {eta.Minutes} 分 {eta.Seconds} 秒";
        return $"约 {Math.Max(eta.Seconds,1)} 秒";
    }
    private static FrameworkElement PackageIllustration(string action)
    {
        var canvas=new Canvas{Width=198,Height=115,Margin=new Thickness(0,0,0,16),HorizontalAlignment=HorizontalAlignment.Center};
        void Place(FrameworkElement item,double x,double y)
        {
            Canvas.SetLeft(item,x);Canvas.SetTop(item,y);canvas.Children.Add(item);
        }
        void Stroke(string points,string color)=>Place(new System.Windows.Shapes.Path{Data=Geometry.Parse(points),Fill=BrushOf(color)},0,0);
        Place(new System.Windows.Shapes.Ellipse{Width=178,Height=88,Fill=new RadialGradientBrush(Color.FromRgb(222,239,247),System.Windows.Media.Colors.Transparent)},10,28);
        Stroke("M24 63 L91 28 Q100 23 110 28 L174 63 Q182 68 174 73 L108 108 Q99 113 90 108 L24 73 Q16 68 24 63Z","#ECF2FB");
        Stroke("M20 61 L90 97 Q99 102 108 97 L178 61 V69 Q178 72 174 74 L108 109 Q99 114 90 109 L24 74 Q20 72 20 69Z","#DAE9F8");
        Stroke("M24 55 L90 21 Q99 16 108 21 L174 55 Q183 60 174 65 L108 100 Q99 105 90 100 L24 65 Q15 60 24 55Z","#EAF7FA");
        Place(PackArt.Mark("Basalt",43),35,25);
        Place(PackArt.Mark("llama.cpp",39),127,24);
        Place(PackArt.Mark("Strata",65),67,34);
        if(action=="search")
        {
            Place(new System.Windows.Shapes.Ellipse{Width=38,Height=38,Fill=BrushOf("#EFFDFC"),Stroke=BrushOf("#068675"),StrokeThickness=5},76,1);
            Stroke("M105 35 L110 30 126 45 121 50Z","#068675");
            Stroke("M84 19 Q87 10 95 10 L95 13 Q89 13 87 20Z","#6ADFD0");
        }
        else if(action=="star")
        {
            Stroke("M99 0 L107 15 124 18 112 30 114 47 99 39 84 47 86 30 74 18 91 15Z","#08AA95");
            Stroke("M99 0 L107 15 124 18 112 30 114 47 99 39Z","#08796C");
        }
        else
        {
            Stroke("M93 1 H105 Q107 1 107 3 V22 H117 Q120 22 118 25 L101 42 Q99 44 97 42 L80 25 Q78 22 81 22 H91 V3 Q91 1 93 1Z","#039987");
            Stroke("M99 1 H105 Q107 1 107 3 V22 H117 Q120 22 118 25 L101 42 Q100 43 99 43Z","#08796C");
        }
        Stroke("M20 18 L22 24 28 26 22 28 20 34 18 28 12 26 18 24Z M174 8 L176 12 180 14 176 16 174 20 172 16 168 14 172 12Z","#A8C4F4");
        return canvas;
    }
    private void DrawTasks()
    {
        transfers.Children.Clear();taskFilters.Children.Clear();taskSpeed.Text="";
        int waiting=queue.Count(j=>!j.Completed&&j.Token==null&&!j.Queued);
        int errorCount=queue.Count(j=>j.Error!=null);
        var counts=new[]{queue.Count,ActiveDownloads,waiting,queue.Count(j=>j.Completed)};
        int n=0;
        foreach(string label in new[]{"全部","下载中","已暂停 / 失败","已完成"})
        {
            int filter=n++;
            var button=ButtonOf(label+"   "+counts[filter],()=>{taskFilter=filter;DrawTasks();},taskFilter==filter?"Soft":"Link");
            button.Margin=new Thickness(0,0,10,0);button.Height=32;button.Padding=new Thickness(15,3,15,3);
            if(taskFilter!=filter)button.Foreground=BrushOf(Txt);
            taskFilters.Children.Add(button);
        }
        taskCounts.Text=$"同时下载 1 项    ·    {counts[3]} 项已完成    ·    {errorCount} 项失败    ·    校验通过后自动入库";
        foreach(var job in queue.OrderBy(j=>j.Token!=null?0:j.Queued?1:j.Completed?3:2))
        {
            job.Refresh=null;
            if(taskFilter==1&&job.Token==null&&!job.Queued||taskFilter==2&&(job.Completed||job.Queued||job.Token!=null)||taskFilter==3&&!job.Completed)continue;
            var row=Columns("2.8*,1.85*,121,170");
            row.Height=90;row.Background=Brushes.Transparent;
            var title=Columns("42,*");var summary=Stack(true);summary.VerticalAlignment=VerticalAlignment.Center;
            string filename=job.Spec.Files[0].Name;
            Add(title,PackArt.Mark(Path.GetExtension(filename).TrimStart('.'),34));
            var name=Text(Path.GetFileName(filename),13,Ink,true);
            name.ToolTip=filename;name.Margin=new Thickness(0,0,0,5);summary.Children.Add(name);
            var repo=Caption(job.Spec.Id+"   ·   "+job.Spec.Files.Length+" 个文件");repo.ToolTip=job.Spec.Destination;
            summary.Children.Add(repo);summary.Margin=new Thickness(0,0,24,0);
            Add(title,summary,1);Add(row,title);
            var progress=GridOf("23,13,21");progress.VerticalAlignment=VerticalAlignment.Center;
            progress.Margin=new Thickness(0,0,26,0);
            var reading=Columns("*,64");
            var size=Caption("");var percent=Right("",Ink,13,true);Add(reading,size);Add(reading,percent,1);Add(progress,reading);
            var gauge=Columns("*,*");gauge.Height=6;
            var fill=new Border{Background=BrushOf(Teal),CornerRadius=new CornerRadius(3)};
            Add(gauge,fill);
            var track=new Border{Height=6,Background=BrushOf("#E9EEEB"),CornerRadius=new CornerRadius(3),Child=gauge};
            Add(progress,track,row:1);var speed=Caption("",Muted);Add(progress,speed,row:2);
            Add(row,progress,1);
            var phase=Stack(true);phase.VerticalAlignment=VerticalAlignment.Center;
            var status=Text("",13);status.Margin=new Thickness(0,0,10,4);phase.Children.Add(status);
            var remaining=Caption("");remaining.Margin=new Thickness(0,0,10,0);phase.Children.Add(remaining);Add(row,phase,2);
            var controls=Columns("*,9,*");
            string action=job.Completed?"应用":job.Token!=null||job.Queued?"暂停":job.Error==null?"继续":"重试";
            var primary=ButtonOf(action,()=>TaskAction(job),"Soft");primary.Height=34;
            primary.IsEnabled=job.Token?.IsCancellationRequested!=true;
            Add(controls,primary);
            var secondary=ButtonOf(job.Completed?"目录":job.Error!=null?"详情":"移除",()=>
            {
                if(job.Completed)OpenTransfer(job);
                else if(job.Error!=null)Tell(job.Error);
                else RemoveTransfer(job);
            });
            secondary.IsEnabled=job.Token==null;secondary.Height=34;Add(controls,secondary,2);Add(row,controls,3);
            var menu=row.ContextMenu=Actions((action,job.Completed?"\uE768":job.Queued||job.Token!=null?"\uE769":"\uE768",()=>TaskAction(job)),
                ("打开目录","\uE8B7",()=>OpenTransfer(job)),
                ("查看文件明细","\uE8A5",()=>FileDetails(job.Spec,true)),
                MenuDivider,
                ("复制目标路径","\uE8C8",()=>Copy(job.Spec.Destination)),
                ("复制仓库地址","\uE71B",()=>Copy("https://huggingface.co/"+job.Spec.Id)),
                MenuDivider,
                ("移除记录","\uE738",()=>RemoveTransfer(job)));
            ((MenuItem)menu.Items[0]).IsEnabled=primary.IsEnabled;
            var remove=(MenuItem)menu.Items[menu.Items.Count-1];
            remove.IsEnabled=job.Token==null;
            remove.ToolTip=remove.IsEnabled?"仅移除记录，保留本地文件":"请先暂停下载，再移除记录";
            ToolTipService.SetShowOnDisabled(remove,true);
            long total=job.Spec.Bytes;
            job.Refresh=state=>
            {
                double ratio=Math.Clamp((double)state.Bytes/total,0,1);
                string color=job.Completed?Teal:job.Error!=null?Amber:job.Token!=null?Blue:Muted;
                status.Text=state.Status;status.ToolTip=job.Error??state.Status;status.Foreground=BrushOf(color);
                remaining.Text=job.Error??(job.Completed?"校验通过":state.Speed>0?Eta(state,total):job.Queued?"按顺序开始":job.Token==null?"进度已保留":"");
                remaining.ToolTip=remaining.Text;
                gauge.ColumnDefinitions[0].Width=new GridLength(ratio,GridUnitType.Star);
                gauge.ColumnDefinitions[1].Width=new GridLength(1-ratio,GridUnitType.Star);
                fill.Background=BrushOf(color);
                size.Text=Size(state.Bytes)+" / "+Size(total);size.ToolTip=size.Text;
                percent.Text=job.Completed?"100%":(ratio>=1?"100.0%":Math.Min(99.9,ratio*100).ToString("0.0")+"%");
                speed.Text=state.Speed>0?Size((long)state.Speed)+"/s":"修订  "+job.Spec.Revision[..8];
            };
            job.Refresh(new(job.Bytes,job.Rate,job.Status));
            transfers.Children.Add(row);transfers.Children.Add(Line(0,0));
        }
        if(transfers.Children.Count==0)
        {
            var empty=Stack(true);empty.VerticalAlignment=VerticalAlignment.Center;
            empty.Margin=new Thickness(0,79,0,0);empty.Children.Add(PackageIllustration("download"));
            var heading=Text(queue.Count==0?"还没有下载任务":"这个分组暂无任务",15,Ink,true);heading.HorizontalAlignment=HorizontalAlignment.Center;empty.Children.Add(heading);
            var note=Caption(queue.Count==0?"在模型库中搜索模型，选定版本后即可下载。":"切换到「全部」查看其他任务。");
            note.Margin=new Thickness(0,7,0,0);note.HorizontalAlignment=HorizontalAlignment.Center;empty.Children.Add(note);
            var action=queue.Count==0?IconButton("去在线搜索","\uE721",()=>{ShowSearch();GoSearch?.Invoke();},"Primary"):
                ButtonOf("查看全部",()=>{taskFilter=0;DrawTasks();},"Soft");
            action.Width=124;action.Height=36;action.Margin=new Thickness(0,20,0,0);empty.Children.Add(action);
            transfers.Children.Add(empty);
        }
    }
}
