#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace ModelDock;

public partial class Shell
{
    async Task VerifySpeedChart(Action<bool,string> check,Func<FrameworkElement,string,Task> shot)
    {
        VerifySpeedHistory.Check(Store.Root);
        check(true,"speed history retains timestamps, handles corruption and restarts, preserves usage files");
        check(Graph.Plot is {Period:SpeedPeriod.Last24Hours,Peak:null}&&ChartRange.SelectedItem as string=="近 24 小时",
            "a fresh installation opens on an empty rolling 24-hour chart");
        var now=new DateTimeOffset(new DateTime(2026,12,18,19,36,0,DateTimeKind.Local));
        var fixture=new SpeedHistory(Path.Combine(Store.Root,"图表验收"),message=>throw new Exception(message));
        var previous=snap;
        double savedWidth=Width,savedHeight=Height;
        try{
            void Burst(double beforeMinutes,int seconds,double rate,int interval=1){
                for(int s=0;s<seconds;s+=interval){
                    double value=rate*(1+.11*Math.Sin(.07*s)+.08*Math.Sin(.018*s)+.07*Math.Sin(.011*s));
                    fixture.Record(now.AddMinutes(-beforeMinutes).AddSeconds(s),value);
                }
            }
            fixture.Record(now.AddHours(-24).AddSeconds(-1),1000);
            Burst(1380,2750,72);Burst(1320,610,95);Burst(1245,3730,81);
            Burst(1120,3950,48);Burst(962,250,85);Burst(737,3920,54);
            Burst(595,800,50);Burst(570,4200,87);Burst(485,1100,61);
            Burst(414,800,64);Burst(382,880,77);Burst(343,4900,101);
            Burst(208,1950,65);Burst(146,480,109);Burst(78,1530,52);
            Burst(49,220,69);Burst(36,800,89);Burst(14,390,60);
            Burst(5,113,83);Burst(2,48,77);
            Burst(1,13,69);Burst(.65,16,83);Burst(.29,12,99);
            var fastest=now.AddHours(-5).AddSeconds(-27);
            fixture.Record(fastest,168.5);
            fixture.Record(now.AddHours(-23).AddMinutes(20),195.7);
            fixture.Record(now.AddSeconds(1),1100);
            fixture.Close();
            SpeedPlot View(SpeedPeriod period){
                ChartRange.SelectedIndex=(int)period;
                Frame.UpdateLayout();
                var plot=new SpeedPlot(fixture,period,now,Graph.PlotWidth);
                DisplayChart(plot);
                return plot;
            }
            var day=View(SpeedPeriod.Last24Hours);
            check(day.Peak?.Rate==195.7&&ChartTime.Text.Contains("昨天")&&day.End==now&&day.Start==now.AddHours(-24),
                "rolling 24 hours includes yesterday and excludes samples outside both boundaries");
            await shot(Frame,"曲线-近24小时");
            Graph.Inspect(day.Fraction(fastest));
            check(ChartDetail.Text.Contains("168.5")&&ChartDetail.Text.Contains("14:35:33"),"chart hover returns the real sampled speed and timestamp");
            Graph.Inspect(day.Fraction(now.AddHours(-14)));
            check(ChartDetail.Text.Contains("无生成记录"),"inactive hours never bridge two bursts");
            Graph.Inspect(null);
            var today=View(SpeedPeriod.Today);
            check(today.Start.LocalDateTime==now.Date&&today.End.LocalDateTime==now.Date.AddDays(1)&&
                today.Peak==new SpeedPoint(fastest,168.5)&&ChartTime.Text.Contains("14:35:33"),
                "today spans the complete local calendar day and preserves the intraday peak");
            Store.Save(settings);
            check(Store.Load().ChartPeriod==SpeedPeriod.Today,"chart range persists across restarts");
            Graph.Inspect(.91);
            check(ChartDetail.Text.Contains("尚未到达"),"unelapsed time is distinct from idle time");
            Graph.Inspect(null);
            await shot(Frame,"曲线-今日");
            var tomorrow=new SpeedPlot(fixture,SpeedPeriod.Today,now.AddHours(5),Graph.PlotWidth);
            check(tomorrow.Peak==null,"today resets at midnight without deleting the previous day");
            var hour=View(SpeedPeriod.Hour);
            check(hour.Start==now.AddHours(-1)&&hour.Peak?.Rate<168.5&&hour.Columns.Count(x=>x!=null)>200,
                "hour view keeps the selected range and excludes earlier peaks");
            await shot(Frame,"曲线-近1小时");
            check(View(SpeedPeriod.TenMinutes).Start==now.AddMinutes(-10),"ten-minute view uses the requested window");
            var minute=View(SpeedPeriod.Minute);
            check(minute.Columns.Length==60&&minute.Columns[10]!=null&&minute.Columns[16]==null&&minute.Columns[25]!=null,
                "command pauses return to baseline on the one-minute chart");
            await shot(Frame,"曲线-近1分钟");
            Width=MinWidth;Height=MinHeight;Frame.UpdateLayout();
            day=View(SpeedPeriod.Last24Hours);
            Graph.Inspect(day.Fraction(fastest));
            await shot(Frame,"曲线-最小窗口");
            check(ChartRange.ActualWidth<=115&&ChartRange.ActualHeight<=27&&Graph.ActualHeight>100&&
                ChartDetail.ActualWidth<((FrameworkElement)ChartDetail.Parent).RenderSize.Width-ChartRange.ActualWidth-ChartSummary.ActualWidth,
                "compact range selector and hover details fit the minimum window");
            Graph.Inspect(null);
        }finally{
            Width=savedWidth;Height=savedHeight;Frame.UpdateLayout();
            fixture.Close();
            snap=previous;
            ChartRange.SelectedIndex=(int)SpeedPeriod.Last24Hours;
            PersistNow();RefreshChart(true);
        }
        var at=DateTimeOffset.Now.AddSeconds(-12);
        RecordSpeed(new("空闲",true,0,999),at);
        RecordSpeed(new("监控中断",false,700),at);
        RecordSpeed(new("读取输入",true,null,888),at);
        check(EngineTelemetry.OutputSpeed("reading",2800,[new(0,"读取中",32000,0,65536,2800)])==0 &&
            EngineTelemetry.OutputSpeed("generating",2800,[new(0,"读取中",32000,0,65536,2800)])==0 &&
            EngineTelemetry.OutputSpeed("generating",125,[new(0,"读取中",32000,0,65536,2800),
                new(1,"回答中",300,87,65536,125)])==125,"prefill samples never create an output peak");
        check(speeds.Window(at.AddMinutes(-1),at).Length==0,"idle, unavailable and cached previous rates do not create peaks");
        RecordShortReply(new(50,0,24,360,300,100,640,"stop"),at);
        RecordSpeed(new("生成中",true,75),at.AddSeconds(5));
        RecordShortReply(new(50,0,24,150,200,100,380,"stop"),at.AddSeconds(5).AddMilliseconds(100));
        var rows=speeds.Window(at.AddSeconds(-1),at.AddSeconds(6));
        check(rows is [{Rate:80,Average:true},{Rate:75,Average:false}],
            "short completions fill missed samples and cannot replace live telemetry");
        speeds.Flush();RefreshChart(true);
        Navigate(5);Navigate(0);Frame.UpdateLayout();
        check(Graph.Plot?.Peak?.Rate==80&&active==null,"history stays visible when stopped and after page navigation");
    }
}
#endif
