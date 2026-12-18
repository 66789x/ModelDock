using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ModelDock;

/// <summary>Small reusable vector marks. All instances share frozen drawing data.</summary>
internal static class PackArt
{
    private static readonly ImageSource Basalt=Draw(Ring),Strata=Draw(c=>Layers(c,false)),Violet=Draw(c=>Layers(c,true)),
        Gufo=Draw(Owl),Gguf=Draw(c=>Blocks(c,false)),Stack=Draw(c=>Blocks(c,true)),Mountains=Draw(BasaltMini),Sheets=Draw(StackMini),Llama=Draw(LlamaMini);
    public static FrameworkElement Mark(string kind,double size,bool alternate=false)
        =>ImageOf(kind.ToLowerInvariant() switch{"gufo"=>Gufo,"basalt"=>Basalt,"strata"=>alternate?Violet:Strata,_=>alternate?Stack:Gguf},size);
    public static FrameworkElement Mini(string kind,double size)
        =>ImageOf(kind.ToLowerInvariant() switch{"gufo"=>Gufo,"basalt"=>Mountains,"strata"=>Sheets,_=>Llama},size);
    private static Image ImageOf(ImageSource source,double size)=>new(){Source=source,Width=size,Height=size,
        Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    private static Color ColorOf(string hex)=>(Color)ColorConverter.ConvertFromString("#"+hex);
    private static Brush Gradient(string start,string end,bool reverse=false)=>new LinearGradientBrush(ColorOf(start),ColorOf(end),reverse?135:45);
    private static void Path(DrawingContext c,string commands,string a,string b,bool reverse=false)=>
        c.DrawGeometry(Gradient(a,b,reverse),null,Geometry.Parse(commands));
    private static DrawingImage Draw(Action<DrawingContext> render)
    {
        var group=new DrawingGroup();
        using(var c=group.Open())
        {
            c.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,100,100));
            render(c);
        }
        var image=new DrawingImage(group);image.Freeze();return image;
    }
    private static void Ring(DrawingContext c)
    {
        var shadow=new RadialGradientBrush(ColorOf("416B35BF"),Colors.Transparent);
        c.DrawEllipse(shadow,null,new Point(52,88),42,11);
        Path(c,"M57 14 L85 23 Q88 24 89 29 L95 50 Q96 53 92 57 L76 63 67 38 50 29 Z","9757ED","5415A5");
        Path(c,"M56 14 L85 23 Q88 24 89 29 L95 50 69 40 52 30 Z","B678FA","7335CA");
        Path(c,"M69 39 L94 50 94 67 Q94 70 90 72 L73 78 65 63 68 56Z","B872FA","F0DBFF",true);
        Path(c,"M15 54 L27 62 62 71 49 92 17 83 Q13 81 13 76 L12 57Z","A660EB","472098");
        Path(c,"M15 60 L55 70 47 84 Q44 88 47 91 L17 83 Q13 81 13 76 Z","6323B2","A150E6");
        Path(c,"M46 93 Q41 91 45 86 L69 54 82 76 Q83 79 79 81 L52 97 Q49 98 46 93Z","C486FF","6B2AC9",true);
        Path(c,"M44 89 L50 94 81 76 70 54 Z","EDB4FF","9250F3");
        Path(c,"M68 21 L33 58 24 48 24 34 46 6 Q49 1 54 3 L67 8 Q73 10 70 15 L69 19 Z","9141E4","512599");
        Path(c,"M23 35 L47 5 Q49 1 53 3 L68 8 Q72 9 70 13 L29 54 Z","F0CDFF","9A4BEA");
        Path(c,"M5 40 L26 29 35 60 62 70 13 65 Q5 64 5 58 Z","E1ADFF","8642D9");
        Path(c,"M5 40 L26 29 16 45 Z","F5DEFF","CF98FF");
        Path(c,"M16 45 L26 29 35 60 Z","C895F8","7734BF");
    }
    private static void Layers(DrawingContext c,bool violet)
    {
        string[] edge=violet?["5629BB","8452E4","9457EA"]:["3757D7","6095EE","3297EB"];
        string[] top=violet?["C19AFF","F1E3FE","DEA8FF"]:["A2B7FF","E0F5FF","88E6FF"];
        string[] bottom=violet?["8C58EF","BA89FF","AB77FF"]:["6784F7","87BBFF","43C1FF"];
        for(int i=0;i<3;i++)
        {
            c.PushTransform(new TranslateTransform(0,(2-i)*16));
            Path(c,"M4 31 L96 31 96 38 Q96 41 92 43 L56 64 Q50 67 44 64 L8 43 Q4 41 4 38Z",top[i],edge[i]);
            Path(c,"M50 59 L96 31 96 38 Q96 41 92 43 L56 64 Q52 66 50 66 Z",bottom[i],edge[i]);
            Path(c,"M8 26 L44 5 Q50 1 56 5 L92 26 Q100 31 92 36 L56 57 Q50 61 44 57 L8 36 Q0 31 8 26Z",top[i],bottom[i]);
            Path(c,"M8 34 L45 55 Q50 58 55 55 L92 34 55 58 Q50 61 45 58Z","FFFFFF","92DCFF");
            c.Pop();
        }
    }
    private static void Cube(DrawingContext c,double x,double y,double size,bool front)
    {
        c.PushTransform(new TranslateTransform(x,y));c.PushTransform(new ScaleTransform(size/100,size/100));
        Path(c,"M1 26 L50 0 99 26 50 54Z",front?"E6F5FF":"9DCAFF",front?"9BD4FF":"5588F4");
        Path(c,"M1 26 L50 54 50 100 1 72Z",front?"BFDFFF":"7CB5FF",front?"639AF2":"4081E5");
        Path(c,"M50 54 L99 26 99 72 50 100Z",front?"709CFA":"4A76ED",front?"365AA9":"1B4AB0");
        c.Pop();c.Pop();
    }
    private static void Blocks(DrawingContext c,bool alternate)
    {
        if(!alternate){Cube(c,30,3,66,false);Cube(c,4,29,66,true);}
        else{Cube(c,3,20,43,true);Cube(c,54,20,43,false);Cube(c,4,51,43,true);Cube(c,53,51,43,true);Cube(c,28,1,44,true);}
    }
    private static void Owl(DrawingContext c)
    {
        // Angular amber silhouette and two high-contrast eyes keep the owl readable at 16 px.
        var shadow=new RadialGradientBrush(ColorOf("3AB66416"),Colors.Transparent);
        c.DrawEllipse(shadow,null,new Point(50,89),40,9);
        Path(c,"M5 9 L31 21 50 16 69 21 95 9 86 41 91 64 69 84 50 95 31 84 9 64 14 41 Z","FFC75E","DC6A13");
        Path(c,"M6 10 L29 23 50 18 50 95 26 75 13 41 Z","FFDB83","F3821C",true);
        Path(c,"M95 9 L86 42 91 64 69 84 50 95 74 58 50 41 Z","FFB039","C24C12");
        Path(c,"M21 53 L50 70 79 53 65 78 50 91 35 78 Z","FFF4C5","FFA62F");
        Path(c,"M13 31 L30 24 50 39 70 24 87 31 84 55 70 66 50 61 30 66 16 55 Z","E67416","A5410B");
        foreach(double x in new[]{32d,68d})
        {
            c.DrawEllipse(Gradient("FFFFFF","FFE6AB"),null,new Point(x,45),17,17);
            c.DrawEllipse(Gradient("573322","261C29"),null,new Point(x,45),9.6,10.4);
            c.DrawEllipse(Brushes.White,null,new Point(x-2.6,41.4),3.1,3.1);
        }
        Path(c,"M4 8 L32 20 50 36 68 20 96 8 84 28 68 27 50 43 32 27 16 28 Z","FFD96B","E68018");
        Path(c,"M43 56 L50 49 57 56 50 68 Z","FFE062","EC7818");
        Path(c,"M50 49 L57 56 50 68 Z","F8B834","BD490D");
    }
    private static void BasaltMini(DrawingContext c)
    {
        Path(c,"M24 81 L61 15 99 81Z","35838A","143444");
        Path(c,"M0 81 L27 38 54 81Z","8AD8D6","2CADA9");
    }
    private static void StackMini(DrawingContext c)
    {
        var pen=new Pen(Gradient("8EA9B4","344957"),7){LineJoin=PenLineJoin.Round};
        c.DrawGeometry(Gradient("BCCFD0","7394A5"),pen,Geometry.Parse("M4 31 L50 10 96 31 50 53Z"));
        c.DrawGeometry(null,pen,Geometry.Parse("M4 51 L50 73 96 51 M4 71 L50 93 96 71"));
    }
    private static void LlamaMini(DrawingContext c)=>Path(c,
        "M11 19 L11 4 18 14 22 3 26 18 Q32 20 32 29 L37 49 Q70 45 81 52 L91 43 88 56 82 62 85 94 76 94 68 71 61 94 55 94 56 72 41 73 39 96 30 96 31 72 Q17 67 16 44 L15 35 3 35 2 25Z",
        "79899B","344454");
}
