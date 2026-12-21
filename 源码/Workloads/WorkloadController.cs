using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ModelDock;

public sealed partial class WorkloadController : IWorkloads
{
    readonly string historyFolder;
    readonly Grid chat = new(), bench = new();
    public FrameworkElement Chat => chat;
    public FrameworkElement Bench => bench;
    public event Action<RunPlan,string>? SavePlan;
    public event Action? GoRun;
    public event Action<RunPlan,CompletionStats>? Completed;

    void NotifyCompleted(RunPlan plan,CompletionStats stats)
    {
        // Benchmark lanes finish on workers. Record completions on the same dispatcher as engine telemetry.
        void Publish()
        {
            try { Completed?.Invoke(plan,stats); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning("Usage listener: "+error.GetType().Name); }
        }
        if(chat.Dispatcher.CheckAccess())Publish();
        else if(!chat.Dispatcher.HasShutdownStarted)_=chat.Dispatcher.InvokeAsync(Publish);
    }
    RunPlan? active;
    Snapshot last = new("未启动");
    CancellationTokenSource? chatStop, benchStop;
    public bool Busy => chatStop!=null || benchStop!=null || voiceStop!=null || filesStop!=null || historyBusy;
    public bool CanAnswerNow => chatStop!=null && active!=null && responding && !requested && requestId!=null && last.AnswerNow;
    public string? ChatRequestId => chatStop!=null ? requestId : null;
    public void AnswerNow() => _=AnswerAsync();

    public WorkloadController(string dataDir)
    {
        historyFolder = Path.Combine(dataDir,"性能记录");
        conversationFolder = Path.Combine(dataDir,"对话记录");
        TextElement.SetFontFamily(chat,UiFont);
        TextElement.SetFontFamily(bench,UiFont);
        // Neither scan historical reports nor construct hidden pages during desktop startup.
        chat.Loaded += (_,_) =>
        {
            if(chat.Children.Count==0)InitChat();
            RefreshChat();
            if(chat.IsVisible && !EditingLocked && Window.GetWindow(chat) is {IsActive:true})prompt.Focus();
        };
        bench.Loaded += (_,_) => { if (bench.Children.Count == 0) InitBench(); };
    }

    public void Update(RunPlan? current, Snapshot snapshot)
    {
        var prior = active;
        var priorState = last;
        active = current;
        last = snapshot;
        if (prior != current && (prior?.Model.Path != current?.Model.Path || prior?.Port != current?.Port ||
            prior?.Engine != current?.Engine || prior?.Alias != current?.Alias)) Cancel();
        if (prior != current || priorState.Ready != snapshot.Ready || priorState.State != snapshot.State ||
            priorState.AnswerNow != snapshot.AnswerNow || priorState.ImagesEnabled != snapshot.ImagesEnabled)
            RefreshChat();
    }

    public void Cancel()
    {
        chatStop?.Cancel();
        benchStop?.Cancel();
        voiceStop?.Cancel();
        filesStop?.Cancel();
    }

    static readonly Brush Ink = Paint("#202C35"), Body = Paint("#42515A"), Muted = Paint("#65727A"),
        Line = Paint("#E3E8E9"), Accent = Paint("#087767"), LightGreen = Paint("#E2F2EC"),
        LightOrange = Paint("#FFF1E7"), Rust = Paint("#B34C26"), Blue = Paint("#5079BD"), Background = Paint("#F5F7F8");
    static readonly FontFamily UiFont=new("Segoe UI, Microsoft YaHei UI, MiSans, Microsoft YaHei");
    static readonly FontFamily CodeFont=new("Consolas, MiSans, Microsoft YaHei UI");
    static readonly Brush SoftBlue=Paint("#EDF3FE"), Quiet=Paint("#F2F5F6"), RuleColor=Paint("#EDF0F1");
    static FrameworkElement Icon(string name, double size=16, Brush? color=null)
    {
        var data=name switch
        {
            "copy"=>"M9 8 H19 Q21 8 21 10 V20 Q21 22 19 22 H9 Q7 22 7 20 V10 Q7 8 9 8 M4 17 Q2 17 2 15 V4 Q2 2 4 2 H14 Q16 2 16 5",
            "new"=>"M4 12 H20 M12 4 V20",
            "history"=>"M4 4 H20 V20 H4 Z M9 4 V20 M12 8 H17 M12 12 H17 M12 16 H17",
            "clear"=>"M3 6 H21 M9 6 V3 H15 V6 M5 6 L6 20 Q6 21 8 21 H16 Q18 21 18 20 L19 6 M10 10 V17 M14 10 V17",
            "file"=>"M20 12 L11 21 A6 6 0 0 1 2.5 12.5 L12 3 A4 4 0 0 1 17.7 8.7 L8.2 18.2 A2 2 0 0 1 5.4 15.4 L14.6 6.2",
            "sheet"=>"M3 4 H21 V20 H3 Z M3 10 H21 M3 15 H21 M9 10 V20 M15 10 V20",
            "doc"=>"M5 3 H14 L20 9 V21 H5 Z M14 3 V9 H20 M8 13 H16 M8 17 H14",
            "mic"=>"M9 5 A3 3 0 1 1 15 5 V12 A3 3 0 1 1 9 12 Z M5 11 V12 A7 7 0 0 0 19 12 V11 M12 19 V22 M9 22 H15",
            "attach"=>"M4 3 H20 Q21 3 21 5 V19 Q21 21 19 21 H5 Q3 21 3 19 V5 Q3 3 4 3 M3 17 L9 11 L14 16 L17 13 L21 17 M17 8 A1.5,1.5 0 1 1 14 8 A1.5,1.5 0 1 1 17 8",
            "send"=>"M12 21 V3 M4 11 L12 3 L20 11",
            "stop"=>"M5 5 H19 V19 H5 Z",
            "switch"=>"M3 7 H21 L17 3 M21 17 H3 L7 21",
            "in"=>"M12 15 V3 M7 8 L12 3 L17 8 M3 14 V19 Q3 21 5 21 H19 Q21 21 21 19 V14",
            "out"=>"M12 3 V15 M7 10 L12 15 L17 10 M3 14 V19 Q3 21 5 21 H19 Q21 21 21 19 V14",
            "code"=>"M7 6 L2 12 L7 18 M17 6 L22 12 L17 18 M14 3 L10 21",
            "text"=>"M4 5 H20 M4 10 H20 M4 15 H16 M4 20 H12",
            "stats"=>"M4 19 V12 M12 19 V4 M20 19 V8",
            "chat"=>"M6 3 H18 Q22 3 22 7 V14 Q22 18 18 18 H11 L5 22 V18 Q2 17 2 14 V7 Q2 3 6 3 M7 9 H17 M7 13 H13",
            "person"=>"M16 8 A4 4 0 1 1 8 8 A4 4 0 1 1 16 8 M4 21 C4 13 20 13 20 21",
            "wave"=>"M2 12 H6 L9 3 L14 21 L17 12 H22",
            "close"=>"M5 5 L19 19 M5 19 L19 5",
            "down"=>"M5 9 L12 16 L19 9",
            _=>"M6 12 H18"
        };
        var stroke=new System.Windows.Shapes.Path {Data=Geometry.Parse(data),Stroke=color??Body,
            StrokeThickness=1.75,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        return new Viewbox{Width=size,Height=size,Child=new Grid{Width=24,Height=24,Children={stroke}},
            VerticalAlignment=VerticalAlignment.Center};
    }

    static Button ActionButton(string icon,string title,Action onClick,string? style=null)
    {
        var b=Btn(title,onClick,style);
        var color=style=="Primary"?Brushes.White:style=="Soft"?Accent:Body;
        b.Content=Row(Icon(icon,16,color),Gap(Label(title,13,color,true),7));
        System.Windows.Automation.AutomationProperties.SetName(b,title);
        return b;
    }
    static Button Mini(string icon,string title,Action onClick)
    {
        var b=ActionButton(icon,title,onClick);
        b.Background=b.BorderBrush=Brushes.Transparent;
        b.Padding=new Thickness(6,0,6,0);b.Height=28;
        return b;
    }
    static Button Glyph(string icon,string title,Action onClick)
    {
        var b=Btn("",onClick);
        b.Content=Icon(icon,16);b.ToolTip=title;
        b.Width=b.Height=29;b.Padding=new Thickness(0);
        b.Background=b.BorderBrush=Brushes.Transparent;
        System.Windows.Automation.AutomationProperties.SetName(b,title);
        return b;
    }

    static Brush Paint(string hex)
    {
        Brush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
    static TextBlock Label(string value, double size = 13, Brush? brush = null, bool bold = false)
    {
        var text = new TextBlock
        {
            Text=value, FontSize=size, Foreground=brush??Ink, FontWeight=bold?FontWeights.Bold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        return text;
    }
    static Grid Layout(double[]? columns=null,double[]? rows=null)
    {
        var g = new Grid();
        static GridLength Len(double n) => n<0 ? GridLength.Auto : n==0 ? new(1,GridUnitType.Star) : new(n);
        if (columns!=null) foreach (var width in columns) g.ColumnDefinitions.Add(new() { Width=Len(width) });
        if (rows!=null) foreach (var height in rows) g.RowDefinitions.Add(new() { Height=Len(height) });
        return g;
    }
    static T Put<T>(Grid parent, T child, int column=0, int row=0) where T:FrameworkElement
    {
        Grid.SetColumn(child,column); Grid.SetRow(child,row); parent.Children.Add(child); return child;
    }
    static StackPanel Row(params FrameworkElement[] items)
    {
        var box = new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Center };
        foreach (var item in items) box.Children.Add(item);
        return box;
    }
    static T Gap<T>(T child, double left=0,double top=0,double right=0,double bottom=0) where T:FrameworkElement
    {
        child.Margin = new Thickness(left,top,right,bottom);
        return child;
    }
    static Button Btn(string name,Action click,string? style=null,double width=0)
    {
        var button = new Button { Content=name, Height=34, Padding = new Thickness(13,0,13,0), MinWidth=0, FontSize=13,
            FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center };
        if (style!=null) button.SetResourceReference(FrameworkElement.StyleProperty,style);
        if (width>0) button.Width=width;
        button.Click += (_,_)=>click();
        return button;
    }
    static Button Link(string name,Action click)
    {
        var b=Btn(name,click);
        b.Background=Brushes.Transparent; b.Foreground=Accent;
        b.BorderThickness=new Thickness(0); b.BorderBrush=Brushes.Transparent; b.Padding=new Thickness(2,0,2,0);
        b.FontSize=13; b.Height=28; b.FontWeight=FontWeights.SemiBold;
        return b;
    }
    static Border Card(UIElement child)
    {
        var b = new Border { Child=child };
        b.SetResourceReference(FrameworkElement.StyleProperty,"Card");
        return b;
    }
    static Border Rule(bool vertical=false) => vertical
        ? new Border { Width=1, Background=Line } : new Border { Height=1, Background=Line };
    static Window Dialog(FrameworkElement origin,string title, double width)
    {
        var owner = Window.GetWindow(origin);
        var w=new Window
        {
            Owner=owner, ShowInTaskbar=false, Title=title, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(width,SystemParameters.WorkArea.Width*.93), SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize, Background=Background, FontFamily=TextElement.GetFontFamily(origin),
            MaxHeight=Math.Max(350,SystemParameters.WorkArea.Height*.94)
        };
        return w;
    }
    static void Notice(FrameworkElement target,string message)
    {
        if (Window.GetWindow(target) is { IsVisible:true } owner)
            MessageBox.Show(owner,message,"ModelDock",MessageBoxButton.OK,MessageBoxImage.Information);
    }
}
