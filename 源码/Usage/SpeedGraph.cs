using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ModelDock;

internal enum SpeedPeriod { Minute, TenMinutes, Hour, Last24Hours, Today }

// Keep the original timestamp of the fastest sample in each screen column.
// An isolated request must still be visible at the scale of a full day.
internal sealed class SpeedPlot
{
    internal readonly DateTimeOffset Start,Now,End;
    internal readonly SpeedPeriod Period;
    internal readonly SpeedPoint?[] Columns;
    internal readonly bool Generating;
    internal SpeedPoint? Peak {get;}
    internal double Fraction(DateTimeOffset at)=>(at-Start).TotalSeconds/(End-Start).TotalSeconds;
    internal int Column(double fraction)=>Math.Clamp((int)(fraction*Columns.Length),0,Columns.Length-1);
    internal DateTimeOffset Time(double fraction)=>Start.AddTicks((long)((End-Start).Ticks*fraction)).ToLocalTime();

    internal SpeedPlot(SpeedHistory history,SpeedPeriod period,DateTimeOffset now,double width,bool generating=false)
    {
        Now=now.ToLocalTime();Period=period;
        // Local midnights are not necessarily 24 hours apart. Rolling ranges
        // always use elapsed time, even when a daylight-saving transition occurs.
        Start=period switch{
            SpeedPeriod.Today=>new DateTimeOffset(Now.LocalDateTime.Date),
            SpeedPeriod.Minute=>Now.AddMinutes(-1),
            SpeedPeriod.TenMinutes=>Now.AddMinutes(-10),
            SpeedPeriod.Hour=>Now.AddHours(-1),
            _=>Now.AddHours(-24)
        };
        End=period==SpeedPeriod.Today?new DateTimeOffset(Now.LocalDateTime.Date.AddDays(1)):Now;
        Columns=new SpeedPoint?[Math.Clamp((int)width,1,(int)(End-Start).TotalSeconds)];
        foreach(var point in history.Enumerate(Start,Now)){
            int index=Column(Fraction(point.At));
            if(Columns[index] is not {} current||point.Rate>current.Rate)Columns[index]=point;
            if(Peak==null||point.Rate>Peak.Value.Rate)Peak=point;
            Generating=generating&&(Now-point.At).TotalSeconds<3;
        }
    }
    internal string Stamp(DateTimeOffset when)
    {
        var local=when.LocalDateTime;
        var date=Now.LocalDateTime.Date;
        return (local.Date==date?"":local.Date==date.AddDays(-1)?"昨天 ":local.ToString("MM/dd "))+local.ToString("HH:mm:ss");
    }
    internal static string Rate(SpeedPoint point)=>
        (point.Average?"均速 ":"")+point.Rate.ToString(point.Rate<1?"0.##":"N1",CultureInfo.InvariantCulture)+" tok/s";
}

public sealed class SpeedGraph:FrameworkElement
{
    const double Left=5,Top=9;
    internal double PlotWidth=>Math.Max(1,ActualWidth-Left-44);
    double PlotHeight=>Math.Max(1,ActualHeight-Top-25);
    readonly Typeface face=new("Segoe UI, Microsoft YaHei UI");
    readonly Pen grid=new(Ui.Paint("#E4ECEC"),1);
    readonly Pen baseline=new(Ui.Paint("#A6CCC6"),1.3);
    readonly Pen trace=new(Ui.Accent,1.9){LineJoin=PenLineJoin.Round};
    readonly Pen guide=new(Ui.Paint("#739F9B"),1){DashStyle=DashStyles.Dash};
    readonly Pen ring=new(Brushes.White,1.6);
    readonly Brush future=Ui.Paint("#F3F6F8"),gold=Ui.Paint("#DD8B25");
    readonly LinearGradientBrush shade=new(Color.FromArgb(70,26,162,135),Color.FromArgb(6,26,162,135),90);
    SpeedPlot? plot;
    DrawingGroup? drawing;
    double max;
    double? cursor;
    internal event Action<string>? Detail;
    internal SpeedPlot? Plot=>plot;
    internal void Display(SpeedPlot data){
        plot=data;drawing=null;
        if(cursor!=null)Inspect(cursor);
        InvalidateVisual();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info){
        base.OnRenderSizeChanged(info);
        drawing=null;
    }
    Point Location(SpeedPoint point)=>new(Left+PlotWidth*plot!.Fraction(point.At),Top+PlotHeight*(1-point.Rate/max));
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);
        var x=(e.GetPosition(this).X-Left)/PlotWidth;
        Inspect(x is >=0 and <=1?x:null);
    }
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);Inspect(null);}
    internal void Inspect(double? fraction){
        cursor=fraction;
        var data=plot;
        string text="";
        if(fraction is double f&&data!=null){
            var at=data.Time(f);
            if(at>data.Now)text=$"{at:HH:mm}    尚未到达";
            else if(Hit(data,f) is {} point)text=data.Stamp(point.At)+"    "+SpeedPlot.Rate(point);
            else text=data.Stamp(at)+"    无生成记录";
        }
        Detail?.Invoke(text);InvalidateVisual();
    }
    SpeedPoint? Hit(SpeedPlot data,double f){
        int index=data.Column(f);
        var hit=data.Columns[index];
        if(hit!=null)return hit;
        // Make a single narrow spike as easy to inspect as a long run.
        double distance=3;
        for(int i=Math.Max(0,index-3);i<=Math.Min(index+3,data.Columns.Length-1);i++){
            if(data.Columns[i] is not {} point)continue;
            var gap=Math.Abs(data.Fraction(point.At)-f)*PlotWidth;
            if(gap<distance){hit=point;distance=gap;}
        }
        return hit;
    }
    protected override void OnRender(DrawingContext dc){
        if(plot==null||PlotWidth<20||PlotHeight<18)return;
        if(drawing==null){
            drawing=new DrawingGroup();
            using(var layer=drawing.Open())DrawPlot(layer,plot);
            drawing.Freeze();
        }
        dc.DrawDrawing(drawing);
        if(cursor is not double f)return;
        var selected=plot.Time(f)<=plot.Now?Hit(plot,f):null;
        double x=selected is {} point?Location(point).X:Left+PlotWidth*f;
        dc.DrawLine(guide,new(x,Top),new(x,Top+PlotHeight));
        if(selected is {} item)dc.DrawEllipse(Ui.Accent,ring,Location(item),4,4);
    }
    void DrawPlot(DrawingContext dc,SpeedPlot data){
        double w=PlotWidth,h=PlotHeight,bottom=Top+h,right=Left+w;
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string value,double x,double y,double align=0,Brush? brush=null){
            var ft=new FormattedText(value,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,face,12,brush??Ui.Muted,dpi);
            dc.DrawText(ft,new Point(x-ft.Width*align,y-ft.Height/2));
        }
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        double peak=data.Peak?.Rate??0;
        double step=peak>0?Math.Pow(10,Math.Floor(Math.Log10(Math.Max(.1,peak/3)))):1;
        max=peak==0?300:3*step*Math.Ceiling(peak/3/step);
        double nowX=Left+w*data.Fraction(data.Now);
        bool today=data.Period==SpeedPeriod.Today;
        if(today)dc.DrawRectangle(future,null,new Rect(nowX,Top,Math.Max(0,right-nowX),h));
        for(int i=0;i<=3;i++){
            double y=Top+i*h/3;
            dc.DrawLine(grid,new(Left,y),new(right,y));
            Text((max*(3-i)/3).ToString("0.#"),ActualWidth,y,1);
        }
        if(today)dc.DrawLine(guide,new(nowX,Top),new(nowX,bottom));
        double axis=bottom+15;
        string format=data.Period==SpeedPeriod.Minute?"HH:mm:ss":"HH:mm";
        var start=data.Start.ToLocalTime();
        Text((data.Period==SpeedPeriod.Last24Hours?"昨 ":"")+start.ToString(format),0,axis);
        Text(today?"24:00":"现在",right,axis,1);
        // Keep ticks on clock boundaries while a rolling chart moves.
        int stepSeconds=data.Period switch{SpeedPeriod.Minute=>15,SpeedPeriod.TenMinutes=>120,
            SpeedPeriod.Hour=>600,_=>14400};
        var tick=start.AddSeconds(stepSeconds-start.TimeOfDay.TotalSeconds%stepSeconds);
        for(;tick<data.End;tick=tick.AddSeconds(stepSeconds)){
            double x=Left+w*data.Fraction(tick);
            if(x<80||right-x<60)continue;
            var local=tick.ToLocalTime();
            bool midnight=data.Period==SpeedPeriod.Last24Hours&&local.Hour==0;
            if(midnight)dc.DrawLine(grid,new(x,Top),new(x,bottom));
            Text(local.ToString(format),x,axis,.5,midnight?Ui.Accent:null);
        }
        if(data.Peak is not {} high){
            Text("这段时间暂无生成记录",Left+w/2,Top+h*.5,.5);
            return;
        }
        dc.DrawLine(baseline,new(Left,bottom),new(nowX,bottom));
        // Return to the baseline between bursts, without inventing intermediate
        // speeds across idle time or stretching a single sample across a bucket.
        var path=new StreamGeometry();
        using(var pen=path.Open()){
            Point? prior=null;
            int last=-1;
            for(int i=0;i<data.Columns.Length;i++){
                if(data.Columns[i] is not {} point)continue;
                Point p=Location(point);
                // A one-second poll can straddle two column boundaries.
                // Ignore sub-second scheduler jitter, but show command pauses.
                if(prior==null||i>last+1&&(point.At-data.Columns[last]!.Value.At).TotalSeconds>1.75){
                    if(prior is Point end)pen.LineTo(new(Math.Min(nowX,end.X+1.3),bottom),true,false);
                    pen.BeginFigure(new(Math.Max(Left,p.X-1.3),bottom),true,false);
                }
                pen.LineTo(p,true,true);
                prior=p;last=i;
            }
            if(prior is Point tail)pen.LineTo(new(Math.Min(nowX,tail.X+1.3),bottom),!data.Generating,false);
        }
        path.Freeze();
        dc.DrawGeometry(shade,trace,path);
        dc.DrawEllipse(gold,ring,Location(high),4.4,4.4);
    }
}
