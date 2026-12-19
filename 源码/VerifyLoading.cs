#if INTEGRATION_TESTS
using System;
using System.Threading.Tasks;
using System.Windows;

namespace ModelDock;
public partial class Shell
{
    async Task VerifyLoadingLayout(RunPlan plan,Action<bool,string> check,Func<FrameworkElement,string,Task> shot)
    {
        // Use simulated telemetry only. Never execute the mock model or engine.
        Rect Bounds(FrameworkElement element)=>element.TransformToAncestor(RunPage)
            .TransformBounds(new Rect(element.RenderSize));
        void Display(Snapshot next)
        {
            snap=next;
            Render();
            Frame.UpdateLayout();
        }
        DismissNotice();
        Frame.UpdateLayout();
        var graph=Bounds(Graph);
        var usage=Bounds(DailyUsage);
        var history=Bounds(History);
        var rows=Bounds(SlotsCard);
        bool ReportVisible()=>Graph.IsVisible&&Graph.ActualHeight>53&&DailyUsage.IsVisible&&History.IsVisible&&SlotsCard.IsVisible
            && Bounds(Graph)==graph&&Bounds(DailyUsage)==usage&&Bounds(History)==history&&Bounds(SlotsCard)==rows
            && graph.Bottom<=usage.Top&&history.Bottom<=rows.Top;
        var previous=snap;
        try
        {
            active=plan;
            starting=true;
            everReady=false;
            loadingClock.Restart();
            Display(new("启动中"));
            check(LoadPanel.IsVisible&&LoadBar.IsVisible&&LoadBar.IsIndeterminate&&!GenerationMetrics.IsVisible
                &&LoadPercent.Text==""&&LoadStage.Text=="启动中"&&StartText.Text=="取消加载","startup immediately shows activity without a fake percentage");
            starting=false;
            Display(new("读取模型权重"));
            check(ReportVisible()&&Bounds(LoadPanel).Bottom<=graph.Top&&LoadBar.IsIndeterminate,
                "indeterminate loading leaves the graph, usage report and slots visible");
            await shot(Frame,"模型加载-等待进度");
            Display(new("加载主模型",Load:36.8));
            check(ReportVisible()&&!LoadBar.IsIndeterminate&&LoadBar.Value==36.8&&LoadPercent.Text.Contains('%')
                &&LoadStage.Text=="加载主模型"&&LoadTime.Text.StartsWith("已用"),
                "reported stage percentage and elapsed time stay above the unobstructed report");
            await shot(Frame,"模型加载-阶段进度");
            Display(new("加载推测模型",Load:0));
            check(!LoadBar.IsIndeterminate&&LoadBar.Value==0&&LoadPercent.Text.Contains("0%"),"a new stage can report a real zero");
            Display(new("等待服务",Load:100));
            check(LoadPanel.IsVisible&&LoadBar.Value==100&&StartText.Text=="取消加载","stage completion is not service readiness");
            foreach(double invalid in new[]{double.NaN,double.PositiveInfinity,-1d,101d})
            {
                Display(new("等待服务",Load:invalid));
                if(!LoadBar.IsIndeterminate||LoadPercent.Text!=""||CurrentState.Text.Contains('%'))throw new Exception("invalid loading percentage");
            }
            stopping=true;
            Display(new("正在停止"));
            check(!LoadPanel.IsVisible&&!LoadBar.IsIndeterminate&&ReportVisible(),"cancel removes the loading indicator");
            stopping=false;
            everReady=true;
            Display(new("已就绪",true,Running:0,Capacity:plan.Parallel,Queued:0));
            check(ReportVisible()&&GenerationMetrics.IsVisible&&!LoadPanel.IsVisible&&Bounds(GenerationMetrics).Bottom<=graph.Top,
                "ready model restores live counters without moving the report");
            Display(new("正在生成",true,37.5,34.1,1,plan.Parallel,0,0.75,1024,[new(0,"回答中",1024,80,plan.ContextK*1024,37.5,0.75)]));
            RecordSpeed(snap,DateTimeOffset.Now);RefreshChart(true);
            check(ReportVisible()&&Speed.IsVisible&&Count.IsVisible&&StartText.Text=="立即停止","generation shows speed and the full report");
            await shot(Frame,"模型加载-运行报表");
            Display(new("监控暂不可用"));
            check(!LoadPanel.IsVisible&&ReportVisible(),"temporary monitoring failure after startup does not hide live counters");
        }
        finally
        {
            loadingClock.Reset();
            active=null;starting=stopping=everReady=false;
            Display(previous);
        }
    }
}
#endif
