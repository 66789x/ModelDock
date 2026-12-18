using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ModelDock;

public sealed partial class LibraryController
{
    private Dictionary<string,string> locationStates=new(StringComparer.OrdinalIgnoreCase);
    private string scanStatus="";
    private event Action? ScanUpdated;

    private void UpdateScanStatus(string status)
    {
        scanStatus=status;
        if(tab==0)UpdateFooter();
        ScanUpdated?.Invoke();
    }

    private StackPanel LocationRows()
    {
        var rows=Stack(true);
        if(roots.Length==0)
        {
            rows.Children.Add(new Border{Height=36,Child=Caption("还没有扫描位置，可添加目录或导入单个模型文件。")});
        }
        foreach(string path in roots)
        {
            var row=Columns("64,*,60,60");row.Height=36;
            string state=locationStates.GetValueOrDefault(path,"待检测");
            var shared=(state is "目录" or "文件")&&DefaultFolders.IsShared(path);
            var badge=Tag(shared?"共享":state);badge.HorizontalAlignment=HorizontalAlignment.Left;
            if(shared)badge.ToolTip="共享"+state;
            if(state=="离线")
            {
                badge.Background=BrushOf("#FFF0E6");
                ((TextBlock)badge.Child).Foreground=BrushOf(Amber);
            }
            Add(row,badge);
            // Keep the final directory or file distinguishable when two long paths share a prefix.
            var label=Columns("*,Auto");label.HorizontalAlignment=HorizontalAlignment.Left;label.ToolTip=path;
            int split=Math.Max(path.LastIndexOf('\\'),path.LastIndexOf('/'));
            if(split<0)split=path.Length;
            Add(label,Text(path[..split]));
            var name=Text(path[split..]);name.MaxWidth=320;Add(label,name,1);
            label.ContextMenu=Actions(("复制路径","\uE8C8",()=>Copy(path)));
            Add(row,label,1);
            var open=ButtonOf("打开",()=>Open(state=="文件"?Path.GetDirectoryName(path)!:path),"Link");
            open.IsEnabled=state is "文件" or "目录";Add(row,open,2);
            var remove=ButtonOf("移除",()=>RemoveRoot(path),"Link");
            remove.Foreground=BrushOf("#AA413A");remove.ToolTip="仅移除扫描位置，保留磁盘上的文件";
            Add(row,remove,3);rows.Children.Add(row);
        }
        return rows;
    }

    internal FrameworkElement LocationSettings()
    {
        var body=Stack(true);
        var actions=Columns("*,104,8,104,8,104");actions.Height=34;
        var status=Caption("");Add(actions,status);
        Add(actions,IconButton("立即扫描","\uE72C",RescanModels,"Link"),1);
        Add(actions,IconButton("添加文件","\uE898",Import),3);
        Add(actions,IconButton("添加目录","\uE838",ImportFolders,"Soft"),5);
        body.Children.Add(actions);
        var rows=new Border{Margin=new Thickness(0,8,0,0)};body.Children.Add(rows);
        void Render()
        {
            status.Text=$"{roots.Length} 个位置"+(scanStatus.Length==0?"":$"   ·   {catalog.Packs.Length} 套模型   ·   {scanStatus}");
            rows.Child=LocationRows();
        }
        body.Loaded+=(_,_)=>{ScanUpdated+=Render;Render();};
        body.Unloaded+=(_,_)=>ScanUpdated-=Render;
        Render();return body;
    }
}
