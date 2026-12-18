using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModelDock;

public sealed partial class WorkloadController
{
    static readonly Brush ThoughtInk=Paint("#6951B6"), ThoughtLine=Paint("#DACFFA");
    static readonly Brush ThoughtTint=Paint("#F4F0FE");
    sealed class ReplyPanel
    {
        public readonly StackPanel Body=new();
        public readonly TextBox Answer=Transcript("",Ink), Thinking=Transcript("",Muted);
        public readonly TextBlock Note=Label("",12,Muted);
        public readonly Button Copy;
        readonly Border activity, details;
        readonly TextBlock phase=Label("",12,null,true), elapsed=Label("",12);
        readonly TextBlock reasonTitle=Label("思考过程",12,ThoughtInk,true);
        readonly Border[] dots=new Border[3];
        readonly FrameworkElement arrow=Icon("down",14,ThoughtInk);
        readonly Button disclosure;
        public readonly Grid Footer;
        public readonly Border Card;
        bool showingThought=true, closed;
        int state=-1,beat=-1;
        long lastTenth=-1;

        public ReplyPanel(string name,Action<string> copy)
        {
            Card=new Border{Background=Paint("#F6F8FA"),BorderBrush=Paint("#EBEFF3"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(4,14,14,14),Child=Body,Padding=new Thickness(14,6,14,9),
                HorizontalAlignment=HorizontalAlignment.Left};
            var heading=Layout(new double[]{-1,-1,-1,0});
            heading.Height=25;
            var user=Put(heading,Label(name,14,Ink,true));
            user.MaxWidth=276;user.ToolTip=name;
            var status=Row();
            for(int i=0;i<dots.Length;i++)
            {
                dots[i]=Gap(new Border{Height=4,Width=4,CornerRadius=new CornerRadius(2)},0,0,3);
                status.Children.Add(dots[i]);
            }
            status.Children.Add(Gap(phase,4));status.Children.Add(Gap(elapsed,8));
            activity=Put(heading,new Border{Margin=new Thickness(13,0,0,0),Child=status,CornerRadius=new CornerRadius(11),
                Padding=new Thickness(10,3,10,4),VerticalAlignment=VerticalAlignment.Center},1);
            Body.Children.Add(heading);

            disclosure=Btn("",()=>{showingThought=!showingThought;Fold();});
            disclosure.HorizontalAlignment=HorizontalAlignment.Left;
            disclosure.Padding=new Thickness(4,0,6,0);
            disclosure.BorderBrush=disclosure.Background=Brushes.Transparent;
            disclosure.Height=24;disclosure.Margin=new Thickness(9,0,0,0);
            arrow.RenderTransformOrigin=new Point(.5,.5);
            disclosure.Content=Row(arrow,Gap(reasonTitle,5));
            disclosure.Visibility=Visibility.Collapsed;
            Put(heading,disclosure,2);
            Thinking.MaxHeight=144;
            Thinking.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            Thinking.FontSize=13;
            details=new Border{Child=Thinking,Padding=new Thickness(11,3,8,3),
                Margin=new Thickness(1,7,0,2),BorderThickness=new Thickness(2,0,0,0),
                BorderBrush=ThoughtLine,Visibility=Visibility.Collapsed};
            Body.Children.Add(details);

            Answer.FontSize=14;Answer.Visibility=Visibility.Collapsed;Answer.Margin=new Thickness(0,4,0,2);
            Body.Children.Add(Answer);
            Footer=Gap(Layout(new double[]{0,-1}),5,2);
            Footer.HorizontalAlignment=HorizontalAlignment.Left;
            Put(Footer,Note);Note.TextWrapping=TextWrapping.Wrap;
            Copy=Put(Footer,Gap(Glyph("copy","复制回答",()=>copy(Answer.Text)),9),1);
            Copy.Width=Copy.Height=25;
            Copy.Visibility=Visibility.Collapsed;
            Footer.Visibility=Visibility.Collapsed;
            Tick(0,0,null);
        }
        void Fold()
        {
            arrow.RenderTransform=new RotateTransform(showingThought?180:0);
            string hint=showingThought?"收起思考过程":"展开思考过程";
            disclosure.ToolTip=hint;
            System.Windows.Automation.AutomationProperties.SetName(disclosure,hint);
            details.Visibility=showingThought?Visibility.Visible:Visibility.Collapsed;
        }
        public void Tick(long milliseconds,int stage,long? thoughtTime,bool hasThought=true)
        {
            if(closed)return;
            if(state!=stage)
            {
                state=stage;
                Brush tone=stage switch {1=>ThoughtInk,2=>Accent,_=>Blue};
                activity.Background=stage switch {1=>ThoughtTint,2=>LightGreen,_=>SoftBlue};
                foreach(var dot in dots)dot.Background=tone;
                phase.Text=stage switch {1=>"思考中",2=>"回答中",_=>"等待模型"};
                phase.Foreground=elapsed.Foreground=tone;
                if(hasThought && (stage==1 || thoughtTime!=null))ShowThought(thoughtTime);
            }
            else if(stage==1 && hasThought && disclosure.Visibility==Visibility.Collapsed)ShowThought(null);
            if(lastTenth!=milliseconds/100)
            {
                lastTenth=milliseconds/100;
                elapsed.Text=$"{milliseconds/1000d:0.0} 秒";
            }
            int pulse=(int)(milliseconds/240%3);
            if(pulse!=beat)
            {
                beat=pulse;
                for(int i=0;i<3;i++)dots[i].Opacity=((i+3-pulse)%3) switch {0=>1d,1=>.32,_=>.62};
            }
        }
        void ShowThought(long? duration)
        {
            disclosure.Visibility=Visibility.Visible;
            if(duration!=null)
            {
                reasonTitle.Text=duration<100?"思考用时不足 0.1 秒":$"已思考 {duration/1000d:0.0} 秒";
                showingThought=false;
            }
            Fold();
        }
        public void Finish(long? thoughtTime,bool interrupted=false)
        {
            closed=true;
            activity.Visibility=Visibility.Collapsed;
            Footer.Visibility=Visibility.Visible;
            if(Thinking.Text.Length>0 && state!=2)
            {
                ShowThought(thoughtTime);
                if(interrupted || Answer.Text.Length==0){showingThought=true;Fold();}
            }
            if(interrupted)Note.Foreground=Rust;
        }
    }
    ReplyPanel AddReply(string name)
    {
        var row=Layout(new double[]{45,0});
        row.Margin=new Thickness(0,0,45,19);
        Put(row,Avatar(false));
        var panel=new ReplyPanel(name,text=>CopyText(text));
        var stack=Put(row,new StackPanel(),1);
        stack.Children.Add(panel.Card);stack.Children.Add(panel.Footer);
        stream.Children.Add(row);
        return panel;
    }
}
