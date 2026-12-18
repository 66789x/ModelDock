using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class LibraryController
{
    private sealed record Query(string Text,int Sort,int Engine,int Label,bool Supported,bool Vision,bool Public,bool Local);
    private sealed record Preferences
    {
        public bool PortablePaths {get;set;}
        public List<string> Packs {get;set;}=new();
        public List<string> Repos {get;set;}=new();
        public List<Query> Queries {get;set;}=new();
        public string DownloadRoot {get;set;}="";
        public Dictionary<string,string> Sources {get;set;}=new();
    }
    private readonly Preferences prefs;
    private readonly Grid search=GridOf("57,43,13,*");
    private readonly Border inspector=new(),savedView=new();
    private readonly TextBlock matches=Text("",12,Muted);
    private readonly TextBox query=new(){Height=35,FontSize=13};
    private readonly Button searchButton=new(){Height=35,Content="搜索"};
    private readonly ComboBox tag=Choice("全部作者标签","无审核 / Uncensored","Abliterated","Unfiltered","Amoral / 无道德","思考 / Reasoning","编程 / Coder"),
        sort=Choice("排序  /  热度最高","排序  /  最新发布","排序  /  最近更新","排序  /  下载最多","排序  /  点赞最多"),
        kind=Choice("全部引擎","Basalt","Strata","llama.cpp","Gufo");
    private readonly CheckBox supported=Check("支持格式",true),vision=Check("支持看图"),free=Check("无需申请"),hide=Check("隐藏已有");
    private ListBox repoList=null!;
    private CancellationTokenSource? lookup,manifestLookup;
    private Repository[] results=Array.Empty<Repository>();
    private bool applying,hasSearched;
    private readonly TextBlock metricHeader=Caption("热度");
    private readonly Border searchMessage=new();
    private string gpu="";
    private double ramGB,vramGB;
    public void SetDevice(string gpuName,double ramGiB,double vramGiB)
    {
        if(gpuName==gpu&&ramGB==ramGiB&&vramGB==vramGiB)return;
        gpu=gpuName;ramGB=ramGiB;vramGB=vramGiB;
        supported.Content=string.IsNullOrWhiteSpace(gpu)?" 支持格式":" 适合本机";
        supported.ToolTip="先按仓库标签、GPU 类型与模型参数量粗筛。显存、上下文、具体量化仍须启动前检查。";
        if(tab==1&&results.Length>0)FilterSearch();else searchDirty=true;
    }
    private bool Compatible(Repository repo)
    {
        if(repo.Engine=="待检查")return false;
        if(string.IsNullOrEmpty(gpu)||gpu.StartsWith("未"))return true;
        if(repo.Engine=="Basalt"&&!Regex.IsMatch(gpu,@"(?i)(?:RTX\s*50\d{2}|blackwell)"))return false;
        if(repo.Engine=="Strata"&&!Regex.IsMatch(gpu,@"(?i)(?:RTX|GTX|AMD|Radeon|Intel.*Arc)"))return false;
        var size=Regex.Match(repo.Id,@"(?i)(?:^|[./_-])(\d+(?:\.\d+)?)b(?=$|[-_./])");
        if(!size.Success||ramGB<=0)return true;
        // Coarse screen using a two-bit lower estimate. A positive match does not prove suitability.
        return !double.TryParse(size.Groups[1].Value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var parameters)
            ||parameters*.24<ramGB+vramGB;
    }
    private static CheckBox Check(string text,bool value=false)=>new()
    {
        Content=" "+text,IsChecked=value,VerticalAlignment=VerticalAlignment.Center,
        Foreground=BrushOf(Txt),VerticalContentAlignment=VerticalAlignment.Center,FontSize=13,Cursor=Cursors.Hand
    };

    private void SetupSearch()
    {
        var top=Columns("125,10,*,10,91,10,124");
        var source=Tag("Hugging Face");source.HorizontalAlignment=HorizontalAlignment.Stretch;
        source.Height=35;source.Child.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        source.Child.SetValue(TextBlock.FontSizeProperty,13d);
        Add(top,source);Add(top,SearchBox(query,"搜索模型名称或粘贴 Hugging Face 仓库地址"),2);
        searchButton.SetResourceReference(FrameworkElement.StyleProperty,"Primary");
        searchButton.Click+=async (_,_)=>{if(lookup!=null)lookup.Cancel();else await SearchAsync();};
        query.KeyDown+=async (_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await SearchAsync();}};
        Add(top,searchButton,4);
        var save=IconButton("保存筛选","\uE734",SaveQuery);save.Height=35;Add(top,save,6);
        Add(search,top);
        var options=Columns("Auto,*,112,8,158,8,145,8,53");
        var checks=Stack(false);
        foreach(var check in new[]{supported,vision,free,hide})
        {
            check.Click+=(_,_)=>FilterSearch();
            check.Margin=new Thickness(0,0,16,0);
            checks.Children.Add(check);
        }
        Add(options,checks);
        supported.ToolTip="按仓库标签、模型格式和设备信息粗筛，实际兼容性取决于量化与引擎。";
        vision.ToolTip="仓库名称或作者标签包含视觉、多模态线索。下载前请核对视觉组件。";
        free.ToolTip="只显示 Hugging Face 未要求申请的仓库。";
        hide.ToolTip="按本机模型目录与下载记录隐藏已安装的同一仓库。";
        kind.ToolTip="Gufo 与 llama.cpp 复用 GGUF。Gufo 按已知模型系列筛选。";
        kind.SelectionChanged+=(_,_)=>FilterSearch();tag.SelectionChanged+=(_,_)=>FilterSearch();
        sort.SelectionChanged+=async (_,_)=>{if(!applying&&hasSearched)await SearchAsync();};
        Add(options,kind,2);Add(options,tag,4);Add(options,sort,6);
        var reset=ButtonOf("重置",ResetSearchFilters,"Link");reset.Height=32;reset.ToolTip="清除附加筛选，保留关键词和排序";
        Add(options,reset,8);Add(search,options,row:1);
        var panels=Columns("*,16,410");
        var left=GridOf("51,32,*");Add(left,PageHeader());
        var head=Columns("*,76,85,59");head.Margin=new Thickness(18,0,33,0);
        metricHeader.TextAlignment=TextAlignment.Right;
        Add(head,Caption("模型与作者"));Add(head,Caption("引擎"),1);Add(head,metricHeader,2);Add(head,Right("点赞",Muted,12),3);
        Add(left,new Border{Background=BrushOf("#F4F7F6"),Child=head},row:1);
        repoList=Rows(RepoRow,obj=>{if(!projecting)_=InspectAsync((Repository)obj);});Add(left,repoList,row:2);
        Add(left,searchMessage,row:2);
        Add(panels,Card(left));Add(panels,Card(inspector),2);Add(search,panels,row:3);
    }
    private void SearchFooter()
    {
        var g=Columns("58,78,82,146,101,72,*");
        Add(g,Caption("快捷访问"));
        Add(g,ButtonOf("近期热门",()=>Apply(new("",0,0,0,true,false,false,false)),"Link"),1);
        Add(g,ButtonOf("最新发布",()=>Apply(new("",1,0,0,true,false,false,false)),"Link"),2);
        Add(g,ButtonOf("无审核 / Uncensored",()=>Quick("Uncensored",1),"Link"),3);
        Add(g,ButtonOf("Abliterated",()=>Quick("Abliterated",2),"Link"),4);
        Add(g,ButtonOf("无道德",()=>Quick("Amoral",4),"Link"),5);
        var note=Caption("按当前页的仓库名和作者标签筛选。");note.HorizontalAlignment=HorizontalAlignment.Right;
        Add(g,note,6);g.Margin=new Thickness(0,8,0,0);footer.Child=g;
    }
    private void Quick(string word,int index)=>Apply(new(word,0,0,index,true,false,false,false));
    private static string SafeError(Exception e)=>e switch
    {
        OperationCanceledException=>"请求已取消或超时，可重试。",
        System.Net.Http.HttpRequestException http when http.Message.StartsWith("Hugging Face")=>http.Message,
        System.Net.Http.HttpRequestException=>"无法连接 Hugging Face，请检查网络后重试。",
        _ when !e.Message.Contains("http",StringComparison.OrdinalIgnoreCase)=>e.Message,
        _=>"网络传输失败，请稍后重试。"
    };
    // Completed downloads are history. Only packs in the latest scan count as installed.
    private bool LocalMatch(Repository repo)=>
        catalog.Packs.Any(p=>p.Aliases.Any(path=>Contains(path,"\\"+repo.Id.Replace('/','\\')+"\\")))||
        prefs.Sources.Any(e=>String.Equals(e.Value,repo.Id,StringComparison.OrdinalIgnoreCase)&&
            catalog.Packs.Any(p=>p.Aliases.Any(a=>a.StartsWith(e.Key+"\\",StringComparison.OrdinalIgnoreCase))));
    private bool HasLabel(string text)=>tag.SelectedIndex switch
    {
        1=>Contains(text,"uncensored")||Contains(text,"无审核"),
        2=>Contains(text,"abliterated"),
        3=>Contains(text,"unfiltered"),
        4=>Contains(text,"amoral")||Contains(text,"无道德"),
        5=>Contains(text,"thinking")||Contains(text,"reasoning"),
        6=>Contains(text,"coder")||Contains(text,"code-generation"),
        _=>true
    };
    private FrameworkElement RepoRow(object obj)
    {
        var repo=(Repository)obj;
        var cols=Columns("*,76,85,59");
        cols.Margin=new Thickness(10,0,13,0);cols.Height=59;
        var owner=Stack(true);owner.VerticalAlignment=VerticalAlignment.Center;owner.Margin=new Thickness(0,0,8,0);
        var names=repo.Id.Split('/');
        owner.Children.Add(Text((names.Length>1?names[0]:"Hugging Face")+(LocalMatch(repo)?"   ·   已安装":""),12,Muted));
        owner.Children.Add(Text(names[^1],13,Ink,true));Add(cols,owner);
        var engineCell=Stack(false);engineCell.VerticalAlignment=VerticalAlignment.Center;
        if(repo.Engine!="待检查")
        {
            var mark=PackArt.Mini(kind.SelectedIndex==4?"Gufo":repo.Engine,15);mark.Margin=new Thickness(0,0,4,0);engineCell.Children.Add(mark);
        }
        engineCell.Children.Add(Text(kind.SelectedIndex==4?"Gufo":repo.Engine,12,Txt));Add(cols,engineCell,1);
        string rank=activeSort switch{1=>repo.Created?.ToString("yyyy-MM-dd")??"—",2=>repo.Modified?.ToString("yyyy-MM-dd")??"—",3 or 4=>repo.Downloads.ToString("N0"),_=>repo.Trend.ToString("0.##")};
        foreach(var pair in new[]{(2,rank),(3,repo.Likes.ToString("N0"))})
        {
            var value=Text(pair.Item2,12,Txt,pair.Item1==2);value.HorizontalAlignment=HorizontalAlignment.Right;Add(cols,value,pair.Item1);
        }
        var border=RowBorder(cols);
        border.ContextMenu=Actions(("查看模型卡","\uE8A7",()=>Open("https://huggingface.co/"+repo.Id)),
            ("复制仓库地址","\uE8C8",()=>Copy("https://huggingface.co/"+repo.Id)),("复制仓库名称","\uE8C8",()=>Copy(repo.Id)),
            ("切换收藏","\uE734",()=>ToggleRepo(repo.Id)));
        border.ToolTip=$"{repo.Id}\n下载 {repo.Downloads:N0}   ·   发布 {repo.Created:yyyy-MM-dd}   ·   更新 {repo.Modified:yyyy-MM-dd}\n{string.Join(" / ",repo.Tags.Take(9))}";
        return border;
    }
    private void ToggleRepo(string id)
    {
        if(!prefs.Repos.Remove(id))prefs.Repos.Insert(0,id);
        SavePrefs();toggleBookmark?.Invoke();
        if(tab==2)RefreshSaved();
    }
    private Action? toggleBookmark;
    private async Task InspectAsync(Repository selectedRepo)
    {
        inspectingGufo=kind.SelectedIndex==4;
        manifestLookup?.Cancel();refreshTarget=null;toggleBookmark=null;
        using var cancel=new CancellationTokenSource();
        manifestLookup=cancel;inspector.Child=Empty("正在检查仓库版本、模型文件与配套附件…");
        try
        {
            var manifest=await hub.FetchAsync(selectedRepo.Id,cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Inspect(manifest);
        }
        catch(Exception ex)
        {
            if(manifestLookup==cancel&&!disposed)inspector.Child=RetryMessage(SafeError(ex),()=>_=InspectAsync(selectedRepo));
        }
        finally{if(manifestLookup==cancel)manifestLookup=null;}
    }

    private void Inspect(HubManifest manifest)
    {
        var repo=manifest.Repo;
        var pane=GridOf("*,49");pane.Margin=new Thickness(18,9,18,15);
        var info=Stack(true);
        var heading=Columns("*,77,86");heading.Height=36;
        Add(heading,Text("下载选项",15,Ink,true));
        var star=ButtonOf("",()=>ToggleRepo(repo.Id),"Link");
        toggleBookmark=()=>star.Content=prefs.Repos.Contains(repo.Id)?"已收藏":"收藏";
        toggleBookmark();
        Add(heading,star,1);Add(heading,ButtonOf("模型卡  ›",()=>Open("https://huggingface.co/"+repo.Id),"Link"),2);
        info.Children.Add(heading);
        var title=Text(repo.Id.Split('/')[^1],14,Ink,true);title.Height=34;title.ToolTip=repo.Id;info.Children.Add(title);
        var meta=Caption(repo.Id.Split('/')[0]+"   ·   "+repo.Downloads.ToString("N0")+" 次下载   ·   更新 "+(repo.Modified?.ToString("yyyy-MM-dd")??"未知"));
        meta.Margin=new Thickness(0,0,0,10);info.Children.Add(meta);
        var tags=Stack(false);
        foreach(var status in new[]{repo.License,repo.Gated?"需要申请":"无需申请",kind.SelectedIndex==4?"Gufo · GGUF":repo.Engine})
        {
            var badge=Tag(status);badge.MaxWidth=170;badge.ToolTip=status;
            badge.Margin=new Thickness(0,0,8,0);tags.Children.Add(badge);
        }
        info.Children.Add(tags);info.Children.Add(Line(14,11));
        var models=manifest.Choices;
        var download=ButtonOf("选择可用的模型文件",()=>{},"Primary");download.Height=36;download.VerticalAlignment=VerticalAlignment.Bottom;
        download.IsEnabled=false;
        if(models.Length==0)
        {
            info.Children.Add(Empty("这个仓库没有可直接加载的主权重。请选择 GGUF、Basalt 或 Strata 仓库。"));
        }
        else
        {
            info.Children.Add(Caption("量化版本 / 主文件"));
            var shared=manifest.SharedTables;
            var sizes=manifest.Files.GroupBy(x=>x.Name,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First().Size,StringComparer.Ordinal);
            string Variant(HubFile file)
            {
                string quant=ModelIndex.Quantization(file.Name);
                var tier=Regex.Match(file.Name,@"(?i)(?:Balanced|Compact|Ultra|Lite)(?:-v\d+)?").Value;
                string label=quant!=""?quant:tier!=""?tier:Path.GetFileNameWithoutExtension(file.Name);
                if(Regex.IsMatch(file.Name,@"(?i)-00001-of-\d{5}\.(gguf|basalt)$"))
                {
                    string[] parts=ModelIndex.ShardNames(file.Name);
                    if(parts.Length==2&&!sizes.ContainsKey(parts[1])&&shared.Length>0)
                        return label+"    /    "+Size(file.Size)+"    ·    另配嵌入表";
                    if(parts.Length==0||parts.Any(x=>!sizes.ContainsKey(x)))return label+"    /    缺少分卷";
                    long total=0;
                    foreach(string name in parts)
                    {
                        if(sizes[name]<1||sizes[name]>long.MaxValue-total)return label+"    /    大小未知";
                        total+=sizes[name];
                    }
                    return label+"    /    "+Size(total)+"    ·    "+parts.Length+" 分卷";
                }
                return label+"    /    "+Size(file.Size);
            }
            var labels=models.Select(Variant).ToArray();
            var duplicates=labels.GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
            for(int i=0;i<labels.Length;i++)
                if(duplicates.Contains(labels[i]))labels[i]+="  /  "+models[i].Name;
            var variants=Choice(labels);variants.Height=34;
            variants.Margin=new Thickness(0,7,0,0);info.Children.Add(variants);
            var table=Choice(shared.Select(f=>"嵌入表  /  "+ModelIndex.Quantization(f.Name)+"    ·    "+Size(f.Size)).ToArray());
            if(shared.Length>0)
            {
                table.Margin=new Thickness(0,7,0,0);table.ToolTip="此仓库共用嵌入表，将按模型卡要求保存为第二分卷。";
                info.Children.Add(table);
                int recommended=Array.FindIndex(models,f=>Contains(f.Name,"-Q3_K-00001-"));
                if(recommended>=0)variants.SelectedIndex=recommended;
            }
            var attachments=manifest.Files.Where(f=>ModelIndex.VisionFile(f.Name)&&f.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)).ToArray();
            string ImageLabel(HubFile file)
            {
                string quant=ModelIndex.Quantization(file.Name);
                string label=quant!=""&&attachments.Count(f=>ModelIndex.Quantization(f.Name)==quant)==1?quant:file.Name;
                return "看图  /  "+label+"  ·  "+Size(file.Size);
            }
            var images=Choice(new[]{"只下载文本权重"}.Concat(attachments.Select(ImageLabel)).ToArray());
            images.Margin=new Thickness(0,7,0,0);info.Children.Add(images);
            var description=new Border();info.Children.Add(description);
            var row=Columns("*,88,54");row.Margin=new Thickness(0,10,0,0);row.Height=28;Add(row,Caption("保存至"));
            var destination=Text("",13,Txt);destination.Height=24;
            var browse=ButtonOf("更改",()=>{},"Link");
            DownloadSpec? pending=null;
            var viewFiles=ButtonOf("文件明细",()=>{if(pending!=null)FileDetails(pending,repo.Gated);},"Link");
            void Update()
            {
                int index=variants.SelectedIndex;
                download.IsEnabled=false;viewFiles.IsEnabled=false;pending=null;destination.Text="";
                if(index<0)return;
                var picked=models[index];variants.ToolTip=picked.Name;
                try
                {
                    var files=manifest.Bundle(picked,table.SelectedIndex>=0?shared[table.SelectedIndex]:null);
                    if(files.Any(f=>!f.HasDigest))throw new InvalidDataException("当前文件缺少可信校验信息。");
                    bool offer=attachments.Length>0&&picked.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase);
                    images.Visibility=offer?Visibility.Visible:Visibility.Collapsed;
                    if(offer)
                    {
                        files=files.Where(x=>!ModelIndex.VisionFile(x.Name)).ToArray();
                        images.ToolTip=images.SelectedIndex>0?attachments[images.SelectedIndex-1].Name:"只下载文本权重";
                        if(images.SelectedIndex>0)files=files.Append(attachments[images.SelectedIndex-1]).ToArray();
                    }
                    var spec=new DownloadSpec(repo.Id,manifest.Revision,files,DownloadRoot());spec.Validate();
                    destination.Text=Path.Combine(spec.Root,spec.Family,repo.Id.Split('/')[0]+"…");
                    destination.ToolTip=spec.Destination;
                    bool local=catalog.Packs.Any(p=>p.Files[0].Size==picked.Size);
                    bool incomplete=picked.Name.EndsWith(".strata",StringComparison.OrdinalIgnoreCase)&&
                        (!files.Any(f=>ModelIndex.PleFile(f.Name))||!files.Any(f=>f.Name=="tokenizer/tokenizer.json"));
                    string note=local?"同大小文件已存在，将分目录保存":$"共 {files.Length} 个文件   ·   {Size(spec.Bytes)}";
                    string detail="固定修订  "+manifest.Revision[..8]+"    ·    完成后自动校验";
                    if(incomplete){note="配套文件可能不完整";detail="缺少 PLE 或分词器，下载后需另行补齐。";}
                    if(files.Any(f=>!f.HasDigest)){note="仓库缺少校验信息";detail="暂不允许自动入库，请核实来源。";}
                    description.Child=Hint(note,detail,incomplete||local||files.Any(f=>!f.HasDigest));
                    pending=spec;viewFiles.IsEnabled=true;
                    download.Content=Directory.Exists(spec.Destination)?"该版本的目录已存在":"下载  "+Size(spec.Bytes);
                    download.IsEnabled=!Directory.Exists(spec.Destination)&&files.All(f=>f.HasDigest);
                    download.ToolTip=string.Join("\n",files.Select(f=>f.Name+"   "+Size(f.Size)));
                }
                catch(Exception e){description.Child=Hint("无法准备下载",SafeError(e),true);download.Content="检查文件";}
            }
            browse.Click+=(_,_)=>{
                var picker=new OpenFolderDialog{Title="选择模型库根目录，将自动创建独立版本目录"};
                if(picker.ShowDialog()==true){try{SetDownloadFolder(picker.FolderName);}catch(Exception e){Tell(SafeError(e));}}
            };
            Add(row,viewFiles,1);
            Add(row,browse,2);info.Children.Add(row);info.Children.Add(destination);
            if(attachments.Length==1)images.SelectedIndex=1;
            if(kind.SelectedIndex==4&&GufoModels.Supports(repo.Id))
            {
                int recommended=Array.FindIndex(models,f=>Contains(f.Name,"UD-Q4_K_XL"));
                if(recommended>=0)variants.SelectedIndex=recommended;
                if(attachments.Length>1)
                {
                    int bf16=Array.FindIndex(attachments,x=>Contains(x.Name,"mmproj-BF16"));
                    if(bf16>=0)images.SelectedIndex=bf16+1;
                }
            }
            refreshTarget=Update;
            variants.SelectionChanged+=(_,_)=>Update();images.SelectionChanged+=(_,_)=>Update();table.SelectionChanged+=(_,_)=>Update();
            var trial=Check("空闲时校验后试运行");trial.Margin=new Thickness(0,10,0,5);
            trial.ToolTip="仅本次有效。不会停止其他模型或覆盖正在运行的服务。";info.Children.Add(trial);
            download.Click+=(_,_)=>{if(pending!=null&&Enqueue(pending,trial.IsChecked==true)){download.Content="已加入下载任务";download.IsEnabled=false;}};
            Update();
        }
        Add(pane,Scroll(info));Add(pane,download,row:1);inspector.Child=pane;
    }
    private void FileDetails(DownloadSpec package,bool gated)
    {
        var dialog=Dialog("下载文件明细",760,525);
        var grid=GridOf("40,35,*,58");grid.Margin=new Thickness(21);
        Add(grid,Text(package.Id,16,Ink,true));
        Add(grid,Text("固定修订    "+package.Revision,12,Muted),row:1);
        var files=Stack(true);
        foreach(var f in package.Files)
        {
            var entry=Columns("*,112,104");entry.Height=44;
            var label=Text((f.RemoteName==null?"":"嵌入表  ·  ")+f.Name,13,Ink,true);label.ToolTip=f.RemoteName==null?f.Name:"仓库文件  "+f.RemoteName+"\n本地保存  "+f.Name;Add(entry,label);Add(entry,Text(Size(f.Size),13,Txt),1);
            if(!gated)
            {
                var copy=ButtonOf("复制链接",()=>{},"Link");
                copy.ToolTip="可粘贴到 IDM。链接仅指定公开文件和版本，不包含凭据。";
                copy.Click+=(_,_)=>{
                    try{Clipboard.SetText(HubClient.FileUrl(package.Id,package.Revision,f.RemoteName??f.Name).AbsoluteUri);copy.Content="已复制";}
                    catch(Exception){copy.Content="请重试";}
                };
                Add(entry,copy,2);
            }
            files.Children.Add(entry);
            string hash=f.Sha256!=null?"SHA-256   "+f.Sha256:"Git blob   "+f.BlobId;
            var digest=Text(hash,13,Muted);digest.ToolTip=hash;
            files.Children.Add(digest);files.Children.Add(Line(10,1));
        }
        Add(grid,Scroll(files),row:2);
        var dest=Text("保存目录    "+package.Destination,13,Txt);dest.ToolTip=package.Destination;
        dest.TextWrapping=TextWrapping.Wrap;Add(grid,dest,row:3);
        dialog.Content=grid;dialog.ShowDialog();
    }
    private string DownloadRoot()=>!string.IsNullOrWhiteSpace(prefs.DownloadRoot)?prefs.DownloadRoot:
        DefaultFolders.Models;
    private void SavePrefs()
    {
        var saved=prefs with{
            PortablePaths=true,DownloadRoot=DefaultFolders.ToStored(prefs.DownloadRoot),
            Packs=prefs.Packs.Select(DefaultFolders.ToStored).ToList(),
            Sources=prefs.Sources.ToDictionary(pair=>DefaultFolders.ToStored(pair.Key),pair=>pair.Value)
        };
        if(!Save("筛选",saved))Tell("无法保存筛选，请检查数据目录的写入权限。");
    }
    private void SaveQuery()
    {
        Query q=new(query.Text.Trim(),sort.SelectedIndex,kind.SelectedIndex,tag.SelectedIndex,supported.IsChecked==true,vision.IsChecked==true,free.IsChecked==true,hide.IsChecked==true);
        prefs.Queries.Remove(q);prefs.Queries.Insert(0,q);SavePrefs();ShowTab(2);
    }
    private void Apply(Query item)
    {
        applying=true;
        query.Text=item.Text;sort.SelectedIndex=item.Sort;kind.SelectedIndex=item.Engine;tag.SelectedIndex=item.Label;
        supported.IsChecked=item.Supported;vision.IsChecked=item.Vision;free.IsChecked=item.Public;hide.IsChecked=item.Local;
        ShowTab(1);applying=false;
        if(item.Sort==0&&item.Text.Length==0)_=LoadPageAsync(0,newSearch:true);
        else _=SearchAsync();
    }
    private int savedFilter;
    private void RefreshSaved()
    {
        var outer=GridOf("66,*");
        var filters=Stack(false);
        int[] counts={prefs.Packs.Count+prefs.Repos.Count+prefs.Queries.Count,prefs.Packs.Count,prefs.Repos.Count,prefs.Queries.Count};
        int n=0;
        foreach(string label in new[]{"全部","本地模型","在线仓库","搜索筛选"})
        {
            int filter=n++;
            var option=ButtonOf($"{label}    {counts[filter]}",()=>{savedFilter=filter;RefreshSaved();},savedFilter==filter?"Soft":"Link");
            option.Margin=new Thickness(0,0,9,0);option.Height=32;option.Padding=new Thickness(14,3,14,3);
            if(savedFilter!=filter)option.Foreground=BrushOf(Txt);
            filters.Children.Add(option);
        }
        Add(outer,filters);
        var list=Stack(true);list.Margin=new Thickness(20,0,20,0);
        void Item(string title,string note,string type,string icon,string action,Action open,Action remove,bool found=true)
        {
            var row=Columns("43,*,124,118,12,97");row.Height=73;row.Background=System.Windows.Media.Brushes.Transparent;
            Add(row,SymbolBox(icon,type=="在线仓库"));
            var names=Stack(true);names.VerticalAlignment=VerticalAlignment.Center;names.Margin=new Thickness(0,0,18,0);
            var name=Text(title,14,Ink,true);name.ToolTip=title;name.Margin=new Thickness(0,0,0,4);names.Children.Add(name);
            var desc=Caption(note,found?Muted:Amber);desc.ToolTip=note;names.Children.Add(desc);
            Add(row,names,1);Add(row,Text(type,13,Txt),2);
            var use=ButtonOf(action,open,"Soft");use.Height=33;Add(row,use,3);
            void Unstar(){remove();SavePrefs();RefreshSaved();}
            var forget=ButtonOf("取消收藏",Unstar,"Link");forget.Height=33;Add(row,forget,5);
            row.ContextMenu=Actions((action,"\uE76C",open),("复制名称","\uE8C8",()=>Copy(title)),("取消收藏","\uE735",Unstar));
            list.Children.Add(row);list.Children.Add(Line(0,0));
        }
        if(savedFilter is 0 or 1)
            foreach(string path in prefs.Packs)
            {
                var p=catalog.Packs.FirstOrDefault(p=>p.Aliases.Contains(path,StringComparer.OrdinalIgnoreCase));
                string info=p==null?"未在库中找到此文件，请检查扫描位置。":p.Model.Kind+"    /    "+Size(p.Model.Bytes)+"    /    "+Mode(p.Model);
                Item(p?.Model.Name??Path.GetFileName(path),info,"本地模型","\uE8A5",p==null?"查看扫描位置":"应用并配置",()=>{
                    if(p==null)ShowTab(0);
                    else SelectPack?.Invoke(p.Model);
                },()=>{prefs.Packs.Remove(path);packRows.Items.Refresh();if(packRows.SelectedItem!=null)PackDetail(packRows.SelectedItem);},p!=null);
            }
        if(savedFilter is 0 or 2)
            foreach(string repo in prefs.Repos)
                Item(repo.Split('/')[^1],"Hugging Face    /    "+repo.Split('/')[0],"在线仓库","\uE774","查看版本",
                    ()=>Apply(new(repo,0,0,0,false,false,false,false)),()=>{prefs.Repos.Remove(repo);toggleBookmark?.Invoke();});
        if(savedFilter is 0 or 3)
            foreach(var q in prefs.Queries)
            {
                string note=string.Join("    /    ",new[]{sort.Items[q.Sort].ToString()!.Split('/')[^1].Trim(),(string)kind.Items[q.Engine],(string)tag.Items[q.Label],
                    q.Supported?"适合本机":"",q.Vision?"支持看图":"",q.Public?"无需申请":"",q.Local?"隐藏已有":""}.Where(x=>x!=""));
                Item(q.Text==""?"全部模型":q.Text,note,"搜索筛选","\uE71C","应用筛选",()=>Apply(q),()=>prefs.Queries.Remove(q));
            }
        if(list.Children.Count==0)
        {
            var symbol=PackageIllustration("star");symbol.Margin=new Thickness(0,84,0,15);list.Children.Add(symbol);
            var name=Text("暂无收藏",15,Ink,true);name.HorizontalAlignment=HorizontalAlignment.Center;list.Children.Add(name);
            var tip=Caption("在模型详情中收藏常用版本，也可以保存在线搜索条件。");
            tip.Margin=new Thickness(0,7,0,19);tip.HorizontalAlignment=HorizontalAlignment.Center;list.Children.Add(tip);
            var browse=IconButton("浏览模型","\uE721",()=>ShowTab(0),"Soft");browse.Height=34;
            browse.HorizontalAlignment=HorizontalAlignment.Center;list.Children.Add(browse);
        }
        Add(outer,Card(Scroll(list)),row:1);savedView.Child=outer;
    }
}
