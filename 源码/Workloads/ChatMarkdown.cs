using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ModelDock;

// A small local renderer. Never interprets HTML, opens links or retrieves remote images.
// Live messages remain plain text until completion; parsing work is bounded.
public sealed partial class WorkloadController
{
    static readonly Regex InlineMarker = new(@"`[^`\n]+`|\*\*[^*\n]+\*\*|__[^_\n]+__|~~[^~\n]+~~|\*[^*\n]+\*",
        RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(75));
    static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)+\|?\s*$",
        RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(75));

    static void AddInline(InlineCollection target,string text)
    {
        int before=0;
        foreach(Match m in InlineMarker.Matches(text))
        {
            if(m.Index>before)target.Add(new Run(text[before..m.Index]));
            var token=m.Value;
            var item=token[0] switch
            {
                '`'=>new Run(token[1..^1]){FontFamily=CodeFont,Background=Quiet,Foreground=Accent},
                '~'=>new Run(token[2..^2]){TextDecorations=TextDecorations.Strikethrough},
                '*' when token[1]!='*'=>new Run(token[1..^1]){FontStyle=FontStyles.Italic},
                _=>new Run(token[2..^2]){FontWeight=FontWeights.Bold,Foreground=Ink}
            };
            target.Add(item);
            before=m.Index+m.Length;
        }
        if(before<text.Length)target.Add(new Run(text[before..]));
    }

    FrameworkElement? FormatMarkdown(string text)
    {
        if(text.Length>90000 || text.Count(c=>c=='\n')>750 || text.Count(c=>c is '*' or '`' or '_' or '~')>2200)
            return null;
        string[] lines=text.ReplaceLineEndings("\n").Split('\n');
        var panel=new StackPanel();
        FlowDocument? doc=null;
        Paragraph? paragraph=null;
        int blocks=0;
        for(int i=0;i<lines.Length;i++)
        {
            if(blocks>100 || panel.Children.Count>48)return null;
            string value=lines[i].TrimStart();
            if(value.Length==0){paragraph=null;continue;}
            string? fence=value.StartsWith("```",StringComparison.Ordinal)?"```":value.StartsWith("~~~",StringComparison.Ordinal)?"~~~":null;
            if(fence!=null)
            {
                var language=value[3..].Trim();
                int first=i+1;
                while(++i<lines.Length && !lines[i].TrimStart().StartsWith(fence,StringComparison.Ordinal)){}
                panel.Children.Add(CodeBlock(language,string.Join("\n",lines,first,i-first)));
                paragraph=null;doc=null;continue;
            }
            if(i+1<lines.Length && value.Contains('|') && TableSeparator.IsMatch(lines[i+1]))
            {
                string[] cells=TableCells(value);
                if(cells.Length>10)return null;
                i++;
                var rows=new List<string[]>{cells};
                while(i+1<lines.Length && lines[i+1].Contains('|'))
                {
                    if(rows.Count>=40)return null;
                    var next=TableCells(lines[i+1]);
                    if(next.Length!=cells.Length)break;
                    rows.Add(next);i++;
                }
                panel.Children.Add(InlineTable(rows));
                paragraph=null;doc=null;continue;
            }
            if(value is "---" or "***" or "___")
            {
                panel.Children.Add(Gap(Rule(),0,7,0,8));
                paragraph=null;doc=null;continue;
            }
            if(doc==null)
            {
                doc=new FlowDocument{PagePadding=new Thickness(0),FontFamily=UiFont,Foreground=Ink,FontSize=14,
                    LineHeight=23,TextAlignment=TextAlignment.Left};
                panel.Children.Add(new RichTextBox(doc)
                {
                    IsReadOnly=true,IsUndoEnabled=false,IsDocumentEnabled=false,IsTabStop=false,Margin=new Thickness(-3,0,0,0),
                    Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),
                    VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
                });
            }
            int level=0;
            while(level<value.Length && value[level]=='#')level++;
            bool heading=level is >0 and <=6 && level<value.Length && value[level]==' ';
            bool bullet=value.StartsWith("- ") || value.StartsWith("* ") || value.StartsWith("+ ");
            bool quote=value.StartsWith("> ");
            int dot=value.IndexOf('.');
            bool numbered=dot is >0 and <=4 && value.Length>dot+1 && value[dot+1]==' ' && value[..dot].All(char.IsAsciiDigit);
            if(paragraph==null || heading || bullet || quote || numbered)
            {
                blocks++;
                paragraph=new Paragraph {Margin=new Thickness(0,0,0,bullet||numbered?3:7)};
                doc.Blocks.Add(paragraph);
            }
            else paragraph.Inlines.Add(new LineBreak());
            if(heading)
            {
                paragraph.FontSize=level==1?17:15;
                paragraph.LineHeight=26;
                paragraph.FontWeight=FontWeights.SemiBold;
                value=value[(level+1)..];
            }
            if(bullet||numbered)
            {
                paragraph.Padding=new Thickness(20,0,0,0);paragraph.TextIndent=-18;
                if(bullet){value=value[2..];paragraph.Inlines.Add(new Run("•   "){Foreground=Accent,FontWeight=FontWeights.Bold});}
            }
            if(quote)
            {
                paragraph.BorderBrush=Accent;
                paragraph.BorderThickness=new Thickness(2,0,0,0);
                paragraph.Padding=new Thickness(12,3,5,3);
                paragraph.Foreground=Body;
                value=value[2..];
            }
            AddInline(paragraph.Inlines,value);
            if(heading||bullet||numbered||quote)paragraph=null;
        }
        // A FlowDocument takes the entire available width by default, even for two short bullets.
        // Give compact replies a natural width without measuring long transcripts or tables twice.
        if(text.Length<=1200 && lines.Length<=24 && panel.Children.Count==1 && panel.Children[0] is RichTextBox rich)
        {
            var scale=VisualTreeHelper.GetDpi(chat).PixelsPerDip;
            var face=new Typeface(UiFont,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
            double widest=0;
            foreach(Paragraph block in rich.Document.Blocks.OfType<Paragraph>())
            {
                string raw=new TextRange(block.ContentStart,block.ContentEnd).Text;
                if(raw.Length==0)continue;
                double size=double.IsNaN(block.FontSize)?14:block.FontSize;
                var line=new FormattedText(raw,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,face,size,Ink,scale);
                widest=Math.Max(widest,line.Width+(block.TextIndent<0?20:0)+18);
            }
            if(widest>0)rich.MaxWidth=Math.Ceiling(widest);
        }
        return panel.Children.Count==0?null:panel;
    }

    static string[] TableCells(string line)=>line.Trim().Trim('|').Split('|',StringSplitOptions.TrimEntries);
    static Border InlineTable(List<string[]> rows)
    {
        var grid=Layout(new double[rows[0].Length],Enumerable.Repeat(-1d,rows.Count).ToArray());
        int r=0;
        foreach(var row in rows)
        {
            for(int i=0;i<row.Length;i++)
            {
                var cell=Label("",13,r==0?Ink:Body,r==0);
                cell.TextWrapping=TextWrapping.Wrap;
                AddInline(cell.Inlines,row[i]);
                Put(grid,new Border {Background=r==0?Quiet:Brushes.White,Padding=new Thickness(10,7,10,7),
                    BorderBrush=Line, BorderThickness=new Thickness(0,0,i==row.Length-1?0:1,r==rows.Count-1?0:1),Child=cell},i,r);
            }
            r++;
        }
        return Gap(new Border{BorderBrush=Line,BorderThickness=new Thickness(1),Child=grid},0,3,0,12);
    }

    Border CodeBlock(string language,string code)
    {
        var block=Layout(null,new double[]{34,-1});
        var header=Put(block,Layout(new double[]{-1,0,-1}));
        header.Background=Paint("#E8EFF2");
        Put(header,Gap(Icon("code",15),13,0,8));
        Put(header,Label(language.Length==0?"代码":language,12,Body,true),1);
        Put(header,Gap(Mini("copy","复制代码",()=>CopyText(code,"已复制代码")),0,0,6),2);
        var raw=Put(block,Transcript(code,Ink),0,1);
        raw.Padding=new Thickness(14,12,14,12);
        raw.FontFamily=CodeFont;raw.FontSize=13;
        raw.TextWrapping=TextWrapping.NoWrap;
        raw.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
        return Gap(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(7),
            BorderThickness=new Thickness(1),BorderBrush=Line,Child=block},0,4,0,10);
    }
}
