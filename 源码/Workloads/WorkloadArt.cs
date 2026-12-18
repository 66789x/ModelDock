using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModelDock;

// Resolution-independent empty states. Frozen brushes and geometry only, no effects,
// image files, WebView, animation timers or per-frame composition work.
public sealed partial class WorkloadController
{
    static Color Tone(string value)=>(Color)ColorConverter.ConvertFromString(value);
    static Brush Fade(double angle,params string[] stops)
    {
        var colors=new GradientStopCollection();
        for(int i=0;i<stops.Length;i++)colors.Add(new GradientStop(Tone(stops[i]),(double)i/(stops.Length-1)));
        var brush=new LinearGradientBrush(colors,angle);
        brush.Freeze();return brush;
    }
    static Brush Glow(string center,string edge)
    {
        var brush=new RadialGradientBrush(Tone(center),Tone(edge));
        brush.Freeze();return brush;
    }
    static readonly Brush Ocean=Fade(45,"#08A892","#007E70","#00695D"),
        Sky=Fade(22,"#72B8FF","#548DFB","#546DDF"),
        Violet=Fade(45,"#D2ABFF","#9862F4","#643ADA"),
        TintA=Fade(7,"#F0F6FF","#F8F8FF","#FFFFFF"),
        TintB=Fade(175,"#EBFAF6","#F6FBFA","#FFFFFF"),
        Bubble=Fade(30,"#EBF9F6","#DDF4EC"),
        WaveA=Fade(0,"#89ADF9","#4782F1"),
        WaveB=Fade(0,"#28BDAD","#038174");

    static Image Illustration(bool dialogue)
    {
        var group=new DrawingGroup();
        using(var dc=group.Open())
        {
            void Shape(string path,Brush? fill,string? stroke=null,double width=1) =>
                dc.DrawGeometry(fill,stroke==null?null:new Pen(Paint(stroke),width),Geometry.Parse(path));
            void Spot(double x,double y,double r,Brush color)=>dc.DrawEllipse(color,null,new Point(x,y),r,r);
            void Star(double x,double y,double size,Brush fill)
            {
                dc.PushTransform(new TranslateTransform(x,y));
                dc.PushTransform(new ScaleTransform(size,size));
                Shape("M 0,-1 C 0.12,-0.28 0.24,-0.12 1,0 C 0.24,0.15 0.13,0.27 0,1 C -0.13,0.27 -0.25,0.14 -1,0 C -0.25,-0.14 -0.13,-0.27 0,-1 Z",fill);
                dc.Pop();dc.Pop();
            }
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,240,154));
            dc.DrawEllipse(Glow("#477FABFF","#00D5E0FF"),null,new Point(120,76),113,73);
            dc.DrawEllipse(Glow("#4DBBA6FF","#00C0ABFE"),null,new Point(146,81),89,65);
            dc.DrawEllipse(Glow("#46615DCF","#005652DA"),null,new Point(121,132),63,11);
            Shape("M 28,109 C 7,77 150,8 202,38 C 233,60 74,144 28,109",null,"#5FBFCAFF",1.3);
            Shape("M 60,43 C 100,14 243,72 206,107 C 179,128 57,92 47,58",null,"#46A4D0F9");
            Spot(32,86,3.4,Sky);Spot(181,109,2.7,Violet);
            Spot(187,36,3.4,Fade(65,"#EDDCFF","#9C71F7"));
            Star(48,51,9,Sky);Star(197,76,8,Violet);Star(166,19,6,Sky);
            if(dialogue)
            {
                dc.PushTransform(new RotateTransform(11,140,75));
                Shape("M120,31 H165 Q184,31 184,51 V83 Q184,99 171,102 L174,119 L150,103 H119 Q103,103 103,85 V49 Q103,31 120,31 Z",
                    Fade(50,"#87D4FF","#649CED","#7364E0"));
                Shape("M120,27 H165 Q183,27 183,46 V78 Q183,96 169,98 L172,113 L150,99 H119 Q101,99 101,81 V46 Q101,27 120,27 Z",
                    Fade(46,"#F1FBFF","#98E6FF","#76B9FF","#A1ADFA"),"#BFFFFFFF",1.8);
                Shape("M118,48 H164 M129,61 H154",null,"#C7FFFFFF",4.5);
                dc.Pop();
                dc.DrawEllipse(Glow("#53633FD0","#006C46D5"),null,new Point(115,114),55,17);
                dc.PushTransform(new RotateTransform(-8,102,80));
                Shape("M75,42 H131 Q151,42 151,65 V91 Q151,112 130,112 H97 L72,129 L74,111 Q55,109 55,90 V64 Q55,42 75,42 Z",
                    Fade(66,"#AA88FF","#8D56EE","#5635C4"));
                Shape("M75,37 H130 Q150,37 150,59 V86 Q150,107 129,107 H96 L71,124 L73,106 Q54,104 54,85 V59 Q54,37 75,37 Z",
                    Fade(65,"#EFD9FF","#C69BFF","#9463FA","#6952E6"),"#D5FFFFFF",1.8);
                Shape("M56,73 V59 Q56,39 75,39 H130 Q149,39 148,56 M57,92 Q59,100 66,102",null,"#66FFFFFF",1.5);
                Shape("M55,79 C90,63 112,61 147,64 V57 Q147,40 129,39 H75 Q55,39 55,59 Z",
                    Fade(80,"#6EFFFFFF","#00FFFFFF"));
                Shape("M77,74 H87 L95,58 L106,88 L116,66 L121,74 H128",null,"#50655AC8",5);
                var pen=new Pen(Brushes.White,5.5){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                dc.DrawGeometry(null,pen,Geometry.Parse("M77,72 H87 L95,56 L106,86 L116,64 L121,72 H128"));
                dc.Pop();
            }
            else
            {
                Shape("M54 87 L114 63 Q120 60 126 63 L186 87 V98 Q186 102 179 105 L126 130 Q120 133 114 130 L60 105 Q54 102 54 98 Z",
                    Fade(15,"#8DD6FE","#6290FA","#9878EA"));
                Shape("M60 83 L113 59 Q120 56 127 59 L180 83 Q192 89 180 95 L127 120 Q120 123 113 120 L60 95 Q48 89 60 83 Z",
                    Fade(35,"#F1FDFF","#C9E6FF","#C6BFFF"),"#CAFFFFFF",1.6);
                void Column(double x,double y,double height,Brush top,Brush face,Brush side)
                {
                    dc.DrawEllipse(Glow("#58524BCE","#00485FD2"),null,new Point(x,y+1),26,12);
                    dc.PushTransform(new TranslateTransform(x,y-height));
                    dc.DrawGeometry(face,null,Geometry.Parse(FormattableString.Invariant($"M-15 0 V{height} L0 {height+7} V7 Z")));
                    dc.DrawGeometry(side,null,Geometry.Parse(FormattableString.Invariant($"M15 0 V{height} L0 {height+7} V7 Z")));
                    Shape("M-15,0 L0,-7 L15,0 L0,7 Z",top,"#90FFFFFF");
                    dc.DrawLine(new Pen(Paint("#75FFFFFF"),1),new Point(0,7),new Point(0,height+6));
                    dc.Pop();
                }
                Column(87,91,30,Paint("#98FAE9"),Fade(70,"#77E5DC","#1FC2AE"),Fade(90,"#39C9C1","#009887"));
                Column(149,85,64,Paint("#CDC0FF"),Fade(66,"#C4A5FF","#8B64F4"),Fade(90,"#9454EE","#6731CA"));
                Column(119,105,50,Paint("#A5DDFF"),Fade(65,"#89DAFF","#5286FC"),Fade(80,"#538EF6","#4353D7"));
                Shape("M69 53 L94 34 L106 37 L124 19 M113 19 L124 19 L124 30",null,"#9380F1",3);
            }
            Star(69,24,4,Violet);Star(50,114,5,Sky);
        }
        var source=new DrawingImage(group);source.Freeze();
        return new Image {Source=source,Width=190,Height=119,Stretch=Stretch.Uniform,IsHitTestVisible=false};
    }
}
