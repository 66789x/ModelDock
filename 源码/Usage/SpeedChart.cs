using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace ModelDock;

public partial class Shell
{
    readonly DispatcherTimer chartTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly SpeedHistory speeds;
    DateTimeOffset? lastLiveRate;
    bool chartDirty;
    void SetupSpeedChart(){
        ChartRange.ItemsSource=new[]{"近 1 分钟","近 10 分钟","近 1 小时","近 24 小时","今日"};
        ChartRange.SelectedIndex=(int)settings.ChartPeriod;
        ChartRange.SelectionChanged+=(_,_)=>{
            if(ChartRange.SelectedIndex<0)return;
            settings.ChartPeriod=(SpeedPeriod)ChartRange.SelectedIndex;
            Persist();
            RefreshChart(true);
        };
        Graph.Detail+=text=>ChartDetail.Text=text;
        // A running engine isn't needed for the rolling time axis. Also
        // refresh immediately on return from the tray or a different page.
        void Visible(){
            bool show=Graph.IsVisible&&WindowState!=WindowState.Minimized&&!closed;
            chartTimer.IsEnabled=show&&test==null;
            if(show)RefreshChart(true);
        }
        Graph.IsVisibleChanged+=(_,_)=>Visible();
        Graph.SizeChanged+=(_,e)=>{if(e.WidthChanged)RefreshChart(true);};
        StateChanged+=(_,_)=>Visible();
        chartTimer.Tick+=(_,_)=>RefreshChart();
    }

    void RecordSpeed(Snapshot sample,DateTimeOffset at){
        if(!sample.Ready||sample.Speed is not double value||value<=0||!double.IsFinite(value)){
            if(Graph.Plot?.Generating==true)chartDirty=true;
            speeds.Checkpoint();
            return;
        }
        speeds.Record(at,value);
        lastLiveRate=at;
        chartDirty=true;
    }

    void RecordShortReply(CompletionStats reply,DateTimeOffset at){
        // A request may finish between polls. Do not repeat the engine's
        // cached "previous speed", add lane rates or count input processing.
        if(reply.Generated<=0||!double.IsFinite(reply.GenerateMs)||reply.GenerateMs is <=0 or >4000)return;
        if(lastLiveRate is {} seen&&seen<=at&&(at-seen).TotalMilliseconds<=reply.GenerateMs)return;
        speeds.Record(at,reply.Generated*1000d/reply.GenerateMs,average:true);
        chartDirty=true;
    }

    void RefreshChart(bool force=false){
        if(!historyReady||closed||!Graph.IsVisible||WindowState==WindowState.Minimized)return;
        var now=DateTimeOffset.Now;
        var period=settings.ChartPeriod;
        if(!force&&Graph.Plot is {} old&&period==old.Period&&now.LocalDateTime.Date==old.Now.LocalDateTime.Date&&
            now.Offset==old.Now.Offset&&now>=old.Now){
            double seconds=period switch{
                SpeedPeriod.Minute=>1,
                SpeedPeriod.TenMinutes=>2,
                SpeedPeriod.Hour=>5,
                _=>45
            };
            if(chartDirty)seconds=old.Peak==null?0:Math.Min(2,seconds);
            if((now-old.Now).TotalSeconds<seconds)return;
        }
        bool generating=active!=null&&!stopping&&snap.Ready&&snap.Speed>0;
        DisplayChart(new SpeedPlot(speeds,period,now,Graph.PlotWidth,generating));
        chartDirty=false;
    }

    void DisplayChart(SpeedPlot data){
        Graph.Display(data);
        ChartLabel.Text=data.Period==SpeedPeriod.Today?"今日输出峰值":"输出峰值";
        ChartValue.Text=data.Peak is {} p?SpeedPlot.Rate(p):"—";
        ChartTime.Text=data.Peak is {} point?"·   "+data.Stamp(point.At):"";
        PeakDot.Visibility=data.Peak!=null?Visibility.Visible:Visibility.Collapsed;
        AutomationProperties.SetName(Graph,$"{ChartRange.SelectedItem}生成速度，{ChartLabel.Text} {ChartValue.Text} {ChartTime.Text}");
    }
}
