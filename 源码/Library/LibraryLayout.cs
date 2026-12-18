using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace ModelDock;

public sealed partial class LibraryController
{
    private static Brush BrushOf(string color)
    {
        if(!Colors.TryGetValue(color,out var b))
        {
            b=(Brush)new BrushConverter().ConvertFromString(color)!;
            b.Freeze();Colors[color]=b;
        }
        return b;
    }
    private static Grid Columns(string spec,double first=1)
    {
        Grid g=new();
        if(spec=="")return g;
        foreach(string part in spec.Split(','))
        {
            GridLength w=part=="*"?new(g.ColumnDefinitions.Count==0?first:1,GridUnitType.Star):
                (GridLength)new GridLengthConverter().ConvertFromInvariantString(part)!;
            g.ColumnDefinitions.Add(new(){Width=w});
        }
        return g;
    }
    private static Grid GridOf(string rows)
    {
        Grid g=new();
        foreach(string part in rows.Split(','))
            g.RowDefinitions.Add(new(){Height=(GridLength)new GridLengthConverter().ConvertFromInvariantString(part)!});
        return g;
    }
    private static void Add(Grid grid,UIElement node,int column=0,int row=0)
    {
        Grid.SetColumn(node,column);Grid.SetRow(node,row);grid.Children.Add(node);
    }
    private static TextBlock Text(string label,double size=13,string color=Ink,bool bold=false)=>new()
    {
        Text=label,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        Foreground=BrushOf(color),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis
    };
    private static StackPanel Stack(bool vertical)=>new(){Orientation=vertical?Orientation.Vertical:Orientation.Horizontal};
    private static Button ButtonOf(string title,Action click,string? style=null)
    {
        var button=new Button{Content=title,FontSize=13,FontWeight=FontWeights.Normal,Padding=new Thickness(9,4,9,4),VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center};
        if(style!=null)button.SetResourceReference(FrameworkElement.StyleProperty,style);
        button.Click+=(_,_)=>click();return button;
    }
    private static ComboBox Choice(params string[] items)=>new(){FontSize=13,Height=34,ItemsSource=items,SelectedIndex=0,VerticalContentAlignment=VerticalAlignment.Center};
    private static Border Line(int top,int bottom)=>new(){Height=1,Background=BrushOf(Rule),Margin=new Thickness(0,top,0,bottom)};
    private static Border Card(UIElement node)
    {
        var result=new Border{Child=node};
        result.SetResourceReference(FrameworkElement.StyleProperty,"Card");return result;
    }
    private static ScrollViewer Scroll(UIElement child)=>new(){Content=child,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    private static Border Tag(string value)=>new()
    {
        Child=Text(value,12,Teal),Background=BrushOf(Pale),CornerRadius=new CornerRadius(5),
        HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(9,3,9,3)
    };
    private static Border RowBorder(Grid row)=>new()
    {
        Child=row,BorderThickness=new Thickness(0,1,0,0),BorderBrush=BrushOf(Rule),Background=Brushes.Transparent
    };
    private static TextBlock Empty(string text)
    {
        var t=Text(text,13,Muted);t.TextWrapping=TextWrapping.Wrap;t.Margin=new Thickness(24);t.TextAlignment=TextAlignment.Center;return t;
    }
    private static Border Hint(string title,string message,bool warning)
    {
        var panel=Stack(true);
        var name=Text(title,13,warning?"#B34C26":Txt,true);
        var detail=Text(message,12,Txt);detail.TextWrapping=TextWrapping.Wrap;
        detail.Margin=new Thickness(0,6,0,0);panel.Children.Add(name);panel.Children.Add(detail);
        return new Border{Background=BrushOf(warning?"#FFF1E7":"#F3F5F2"),Child=panel,Padding=new Thickness(12,9,12,9),
            CornerRadius=new CornerRadius(8),Margin=new Thickness(0,10,0,0)};
    }
    private static Grid SearchBox(TextBox query,string placeholder)
    {
        Grid g=new();
        query.FontSize=13;query.Padding=new Thickness(32,3,10,3);query.VerticalContentAlignment=VerticalAlignment.Center;
        g.Children.Add(query);
        var icon=Text("\uE721",13,Muted);
        icon.FontFamily=new FontFamily("Segoe MDL2 Assets");icon.Margin=new Thickness(12,0,0,0);
        icon.IsHitTestVisible=false;g.Children.Add(icon);
        var label=Text(placeholder,13,Muted);label.Margin=new Thickness(34,0,6,0);
        label.IsHitTestVisible=false;g.Children.Add(label);
        void Reset()=>label.Visibility=query.Text.Length>0?Visibility.Collapsed:Visibility.Visible;
        query.TextChanged+=(_,_)=>Reset();Reset();return g;
    }

    private const string Blue="#34669F",BlueTint="#EAF1FA",Amber="#AB531C";
    private static TextBlock Caption(string title,string color=Muted)=>Text(title,12,color);
    private static TextBlock Right(string title,string color=Txt,double size=13,bool semibold=false)
    {
        var t=Text(title,size,color,semibold);t.TextAlignment=TextAlignment.Right;
        return t;
    }
    private static TextBlock Icon(string glyph,string color=Teal,double size=14)
    {
        var t=Text(glyph,size,color);t.FontFamily=new FontFamily("Segoe MDL2 Assets");t.HorizontalAlignment=HorizontalAlignment.Center;
        return t;
    }
    private static Button IconButton(string label,string glyph,Action click,string? style=null)
    {
        var b=ButtonOf(label,click,style);var panel=Stack(false);
        string color=style=="Primary"?"#FFFFFF":style=="Link"||style=="Soft"?Teal:Txt;
        var symbol=Icon(glyph,color,13);symbol.Margin=new Thickness(0,0,7,0);
        panel.Children.Add(symbol);panel.Children.Add(Text(label,13,color));b.Content=panel;
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        return b;
    }
    private static readonly (string,string,Action) MenuDivider=("","",static()=>{});
    private static ContextMenu Actions(params (string caption,string icon,Action execute)[] items)
    {
        var menu=new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty,"DockContextMenu");
        foreach(var (title,glyph,run) in items)
        {
            if(title==""){menu.Items.Add(new Separator());continue;}
            bool remove=glyph=="\uE738";
            var entry=new MenuItem{Header=title,Icon=Icon(glyph,remove?"#AA413A":Teal,14)};
            if(remove){entry.Tag="Remove";entry.Foreground=BrushOf("#AA413A");}
            entry.Click+=(_,_)=>run();menu.Items.Add(entry);
        }
        return menu;
    }
    private static void Copy(string text)
    {
        try{Clipboard.SetText(text);}catch(System.Runtime.InteropServices.COMException){Tell("剪贴板正忙，请重试。");}
    }
    private static Border SymbolBox(string glyph,bool blue=false)
        =>new(){Child=Icon(glyph,blue?Blue:Teal,16),Width=33,Height=33,Background=BrushOf(blue?BlueTint:Pale),CornerRadius=new CornerRadius(8),HorizontalAlignment=HorizontalAlignment.Left};
    private static Grid Pair(string label,string value,string color=Ink,string? tooltip=null)
    {
        var line=Columns("83,*");line.Height=27;Add(line,Caption(label));
        var v=Text(value,13,color);v.ToolTip=tooltip??value;Add(line,v,1);
        return line;
    }
    private sealed class RowList:ListBox
    {
        internal required Func<object,FrameworkElement> Render;
        protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            if(element is ListBoxItem row)
            {
                var visual=Render(item);row.Content=visual;row.ContextMenu=visual.ContextMenu;
                visual.ContextMenu=null;
            }
        }
    }
    private static ListBox Rows(Func<object,FrameworkElement> render,Action<object> selected)
    {
        var list=new RowList{Render=render,Background=Brushes.White,BorderThickness=new Thickness(0),
            Margin=new Thickness(7,0,7,7),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Disabled);
        list.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Auto);
        list.SetValue(ScrollViewer.CanContentScrollProperty,true);
        VirtualizingPanel.SetIsVirtualizing(list,true);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
        var style=new Style(typeof(ListBoxItem));
        var template=new ControlTemplate(typeof(ListBoxItem));
        var border=new FrameworkElementFactory(typeof(Border),"container");
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(7));
        border.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty,new Thickness(3,0,0,0));
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree=border;
        Trigger hover=new(){Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,BrushOf("#F2F7F5"),"container"));
        template.Triggers.Add(hover);
        Trigger current=new(){Property=ListBoxItem.IsSelectedProperty,Value=true};
        current.Setters.Add(new Setter(Border.BackgroundProperty,BrushOf("#E7F4EF"),"container"));
        current.Setters.Add(new Setter(Border.BorderBrushProperty,BrushOf(Teal),"container"));template.Triggers.Add(current);
        style.Setters.Add(new Setter(Control.TemplateProperty,template));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty,new Binding("ActualWidth"){RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(ScrollContentPresenter),1)}));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty,Cursors.Hand));list.ItemContainerStyle=style;
        list.PreviewMouseRightButtonDown+=(_,e)=>
        {
            if(e.OriginalSource is DependencyObject d&&ItemsControl.ContainerFromElement(list,d) is ListBoxItem row)
            {row.IsSelected=true;row.Focus();}
        };
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem!=null)selected(list.SelectedItem);};
        return list;
    }
}
