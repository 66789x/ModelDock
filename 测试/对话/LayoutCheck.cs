using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModelDock;

// Pure layout tests against detached controls. No visible windows or active engine.
static class LayoutCheck
{
    public static void Run()
    {
        var app=new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Workloads.Tests;component/Theme.xaml")});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var model=new ModelPack("Qwen4","example.basalt","Basalt");
        var data=Path.Combine(Path.GetTempPath(),"test-"+Guid.NewGuid().ToString("N"));
        var core=new WorkloadController(data){VoiceInput=_=>System.Threading.Tasks.Task.FromResult<string?>(null)};
        core.Update(new RunPlan(model,new("Basalt","0.8.0","")),new Snapshot("就绪",true));
        foreach(var (view,name) in new[]{(core.Chat,"chat"),(core.Bench,"bench")})
        {
            var surface=new Grid{Background=new SolidColorBrush(Color.FromRgb(250,251,252)),UseLayoutRounding=true};
            System.Windows.Documents.TextElement.SetFontFamily(surface,(FontFamily)app.FindResource("UI"));
            System.Windows.Documents.TextElement.SetFontSize(surface,13);
            TextOptions.SetTextFormattingMode(surface,TextFormattingMode.Display);
            surface.Children.Add(view);
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var mark=Stopwatch.StartNew();
            do
            {
                var frame=new DispatcherFrame();
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(8);
            }while(mark.ElapsedMilliseconds<300);
            void Render(string label,int width,int height)
            {
                var size=new Size(width,height);
                surface.Measure(size);surface.Arrange(new Rect(size));surface.UpdateLayout();
                var render=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                render.Render(surface);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(render));
                using var file=File.Create(Path.Combine(AppContext.BaseDirectory,$"{label}-{width}.png"));
                png.Save(file);
                if (file.Length<4096 || view.RenderSize.Width!=width) throw new Exception("layout failed");
                Console.WriteLine($"PASS  detached {label} layout {width}x{height}");
            }
            Render(name,1166,821);Render(name,800,521);
            if(name=="chat")
            {
                core.ConversationExample();
                Render("conversation",1166,821);
                Render("conversation",800,521);
                core.ThreadExample();
                Render("thread",1166,821);
                core.CheckThreadLayout();
                core.LongExample();
                Render("long",800,521);
                core.CheckThreadLayout();
                core.ChatAttachmentExample(Path.Combine(AppContext.BaseDirectory,"chat-800.png"));
                Render("preview",800,521);
                var interactions=core.TestInteraction(Render);
                while(!interactions.IsCompleted)
                {
                    var frame=new DispatcherFrame();
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                    Dispatcher.PushFrame(frame);
                    Thread.Sleep(4);
                }
                interactions.GetAwaiter().GetResult();
                core.ChatOfflineExample();
                Render("offline",1166,821);
            }
            else
            {
                string[] modes={"duration","prefill","single","empty","one-row"};
                for(int i=0;i<modes.Length;i++)
                {
                    core.CompareExample(i);
                    Render(modes[i],1166,821);
                }
            }
        }
    }
}
