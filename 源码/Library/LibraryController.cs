using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ModelDock;

public sealed partial class LibraryController:ILibrary,IDisposable
{
    private const string Ink="#202C35",Txt="#42515A",Muted="#65727A",Teal="#087767",Pale="#E2F2EC",Rule="#E2E8ED";
    private static readonly Dictionary<string,Brush> Colors=new();
    private readonly string data;
    private readonly SemaphoreSlim scanLock=new(1,1);
    private readonly HubClient hub;
    private readonly Dictionary<string,ModelIndex.Header> cache;
    private ModelIndex.Catalog catalog=new(Array.Empty<ModelIndex.PackInfo>(),0,0,0,0);
    private string[] roots=Array.Empty<string>();
    private bool rebuildIndex;
    private readonly Border scanButton=new();
    private int tab;
    private bool disposed;
    private readonly Grid view=GridOf("47,42,*,Auto"), local=GridOf("68,*");
    private readonly Border content=new(), footer=new(), details=new(),localEmpty=new();
    private readonly StackPanel navigation=Stack(false);
    private readonly TextBox localQuery=new(){Height=34,FontSize=13};
    private readonly ComboBox engine=Choice("全部引擎","Basalt","Strata","llama.cpp","Gufo"),
        format=Choice("全部格式","GGUF","Basalt","Strata"),
        feature=Choice("能力与标签","有视觉附件","无视觉附件","Abliterated","Uncensored","有 MTP","多处引用"),
        order=Choice("按模型系列分组","按主文件大小","按名称排序");
    private ListBox packRows=null!;
    private string? selected;
    public FrameworkElement View=>view;
    public FrameworkElement Downloads=>tasks;
    public event Action<string[]>? RootsChanged;
    public event Action? Rescan;
    public event Action<ModelPack>? SelectPack;
    public int ActiveDownloads=>queue.Count(d=>d.Queued||d.Token!=null);

    public LibraryController(string dataDir):this(dataDir,new HubClient()) {}
    internal LibraryController(string dataDir,HubClient client)
    {
        hub=client;
        data=Path.Combine(dataDir,"模型库");
        cache=Read<Dictionary<string,ModelIndex.Header>>("索引")??new();
        prefs=Read<Preferences>("筛选")??new();
        prefs.Sources??=new();
        prefs.Queries??=new();prefs.Packs??=new();prefs.Repos??=new();
        prefs.Packs.RemoveAll(string.IsNullOrWhiteSpace);prefs.Repos.RemoveAll(string.IsNullOrWhiteSpace);
        prefs.Queries.RemoveAll(q=>q==null||q.Text==null||q.Sort<0||q.Sort>=sort.Items.Count||q.Engine<0||q.Engine>=kind.Items.Count||q.Label<0||q.Label>=tag.Items.Count);
        queue=Read<List<TransferItem>>("下载")??new();
        MigrateLibraryPaths();
        view.Margin=new Thickness(28,22,28,18);
        var header=Columns("*,105,9,105,9,111");header.Margin=new Thickness(0,-8,0,0);
        Add(header,Text("模型仓库",23,Ink,true));
        var import=IconButton("导入文件","\uE898",Import,"Primary");
        var folder=IconButton("添加目录","\uE838",ImportFolders);
        scanButton.Height=import.Height=folder.Height=34;
        Add(header,scanButton,1);Add(header,folder,3);Add(header,import,5);
        Add(view,header);
        var bar=new Border{BorderBrush=BrushOf(Rule),BorderThickness=new Thickness(0,0,0,1),Child=navigation};
        Add(view,bar,row:1);Add(view,content,row:2);Add(view,footer,row:3);
        SetupLocal();SetupSearch();SetupTasks();ShowTab(0);
    }
    private void MigrateLibraryPaths()
    {
        static string Local(string path)
        {
            try{return DefaultFolders.ToLocal(path);}
            catch(Exception e) when(e is InvalidDataException or ArgumentException or IOException or NotSupportedException){return "";}
        }
        prefs.DownloadRoot=Local(prefs.DownloadRoot);
        if(!DownloadSpec.LocalRoot(prefs.DownloadRoot) ||
            (!prefs.PortablePaths && DefaultFolders.MissingOldDefault(prefs.DownloadRoot,"models")))prefs.DownloadRoot="";
        prefs.Packs=prefs.Packs.Select(Local).Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (path,id) in prefs.Sources)
            if(Local(path) is { Length:>0 } full && Path.IsPathFullyQualified(full))sources[full]=id;
        prefs.Sources=sources;
        queue.RemoveAll(item=>item?.Spec?.Root==null);
        foreach(var item in queue)item.Spec=item.Spec with{Root=Local(item.Spec.Root)};
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        lookup?.Cancel();manifestLookup?.Cancel();
        foreach(var job in queue)job.Token?.Cancel();
        SaveQueue();hub.Dispose();
    }
    public void SetRoots(string[] paths)
    {
        roots=NormalizeRoots(paths);
        UpdateScanStatus("");
    }
    private static string[] NormalizeRoots(IEnumerable<string> paths)=>paths.Where(x=>!string.IsNullOrWhiteSpace(x))
        .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    internal void RescanModels()
    {
        ResetLocalFilters();
        rebuildIndex=true;
        Rescan?.Invoke();
    }
    public async Task<IReadOnlyList<ModelPack>> ScanAsync(string[] paths,CancellationToken ct)
    {
        var startedWith=roots;
        await scanLock.WaitAsync(ct);
        try
        {
            if(disposed||roots!=startedWith)return [];
            bool rebuild=rebuildIndex;
            rebuildIndex=false;
            UpdateScanStatus("正在扫描…");
            var (result,locations)=await Task.Run(()=>
            {
                if(rebuild)cache.Clear();
                var index=ModelIndex.Scan(paths,cache,ct);
                var states=startedWith.ToDictionary(x=>x,x=>File.Exists(x)?"文件":Directory.Exists(x)?"目录":"离线",StringComparer.OrdinalIgnoreCase);
                ct.ThrowIfCancellationRequested();
                if(roots==startedWith)Save("索引",cache);
                return (index,states);
            },ct);
            ct.ThrowIfCancellationRequested();
            if(!disposed&&roots==startedWith)
            {
                locationStates=locations;
                catalog=result;
                RefreshTabs();FilterLocal();UpdateScanStatus($"{DateTime.Now:HH:mm:ss} 已扫描");
                if(tab==1&&hasSearched)FilterSearch();else searchDirty=true;
                if(tab==2)RefreshSaved();
            }
            return result.Packs.Select(x=>x.Model).ToArray();
        }
        catch
        {
            if(!disposed&&roots==startedWith)UpdateScanStatus(ct.IsCancellationRequested?"":"扫描失败");
            throw;
        }
        finally{scanLock.Release();}
    }
    public void ShowSearch()=>ShowTab(1);
    public string? PreferredEngine=>tab==0&&engine.SelectedIndex>0?(string)engine.SelectedItem:null;
    public void ShowEngine(string kind)
    {
        ResetLocalFilters(kind);
        ShowTab(0);
    }

    internal void Import()
    {
        var picker=new OpenFileDialog{Title="选择模型主文件，可多选",Multiselect=true,CheckFileExists=true,
            Filter="模型包|*.gguf;*.strata;*.basalt"};
        if(picker.ShowDialog()!=true)return;
        if(picker.FileNames.Any(ModelIndex.Auxiliary)){Tell("请选择主权重，视觉和推测解码附件会自动匹配。");return;}
        ResetLocalFilters();selected=picker.FileNames[0];ShowTab(0);AddRoots(picker.FileNames);
    }
    private bool applyingLocal;
    private void ResetLocalFilters(string? requested=null)
    {
        applyingLocal=true;
        localQuery.Clear();format.SelectedIndex=feature.SelectedIndex=0;
        engine.SelectedItem=engine.Items.Cast<string>().FirstOrDefault(x=>x.Equals(requested,StringComparison.OrdinalIgnoreCase))??engine.Items[0];
        applyingLocal=false;
        FilterLocal();
    }
    internal void ImportFolders()
    {
        var picker=new OpenFolderDialog{Title="选择语言模型所在目录，可多选",Multiselect=true};
        if(picker.ShowDialog()!=true)return;
        ResetLocalFilters();ShowTab(0);AddRoots(picker.FolderNames);
    }
    private void AddRoot(string path)
    {
        // A completed download inside a scanned folder needs a rescan, not another root.
        if(roots.Any(r=>path.StartsWith(r.TrimEnd('\\','/')+"\\",StringComparison.OrdinalIgnoreCase)))
            Rescan?.Invoke();
        else AddRoots([path]);
    }
    internal void AddRoots(IEnumerable<string> added)=>ChangeRoots(roots.Concat(added));
    private void RemoveRoot(string path)=>ChangeRoots(roots.Where(r=>!r.Equals(path,StringComparison.OrdinalIgnoreCase)));
    private void ChangeRoots(IEnumerable<string> paths)
    {
        var update=NormalizeRoots(paths);
        if(!roots.SequenceEqual(update,StringComparer.OrdinalIgnoreCase))
        { roots=update;UpdateScanStatus("");RootsChanged?.Invoke(roots); }
        Rescan?.Invoke();
    }
    public string DownloadFolder=>DownloadRoot();
    public void SetDownloadFolder(string path)
    {
        if(string.IsNullOrWhiteSpace(path)){prefs.DownloadRoot="";SavePrefs();refreshTarget?.Invoke();return;}
        if(!DownloadSpec.LocalRoot(path)||File.Exists(path))
            throw new ArgumentException("请选择本机磁盘上的模型目录。");
        prefs.DownloadRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        SavePrefs();refreshTarget?.Invoke();
    }
    private Action? refreshTarget;
    private RunPlan? currentPlan,configuredPlan;
    public void SetPlan(RunPlan? current,RunPlan? configured)
    {
        if(currentPlan==current&&configuredPlan==configured)return;
        bool change=currentPlan?.Model.Path!=current?.Model.Path||configuredPlan?.Model.Path!=configured?.Model.Path||currentPlan?.Engine.Kind!=current?.Engine.Kind||configuredPlan?.Engine.Kind!=configured?.Engine.Kind;
        currentPlan=current;configuredPlan=configured;
        if(change)packRows.Items.Refresh();
        if(packRows.SelectedItem!=null)PackDetail(packRows.SelectedItem);
    }
    private void ShowTab(int index)
    {
        tab=index;
        if(index==1)
            scanButton.Child=IconButton("刷新列表","\uE72C",RetryPage);
        else
            scanButton.Child=IconButton("重新扫描","\uE72C",RescanModels);
        scanButton.ToolTip=index==1?"重新获取当前页的在线模型和文件":"清除本地筛选，重新读取扫描位置中的模型文件";
        RefreshTabs();
        if(index==0)content.Child=local;
        else if(index==1)
        {
            content.Child=search;
            if(!hasSearched&&!applying)_=LoadPageAsync(0,newSearch:true);
            else if(searchDirty&&!applying)FilterSearch();
        }
        else{content.Child=savedView;RefreshSaved();}
        UpdateFooter();
    }
    private void RefreshTabs()
    {
        navigation.Children.Clear();
        string[] items={"已安装","在线搜索","我的收藏"};
        for(int i=0;i<items.Length;i++)
        {
            int n=i;
            var b=ButtonOf(items[i],()=>ShowTab(n),"Link");
            b.Foreground=BrushOf(i==tab?Teal:Txt);b.FontSize=13;b.Width=90;b.Height=32;b.Padding=new Thickness(0);b.FontWeight=i==tab?FontWeights.SemiBold:FontWeights.Normal;
            b.HorizontalContentAlignment=HorizontalAlignment.Center;
            if(i==0)
            {
                var row=Stack(false);row.Children.Add(Text(items[i],13,i==tab?Teal:Txt,i==tab));
                var total=Tag(catalog.Packs.Length.ToString());total.Margin=new Thickness(6,0,0,0);
                total.Padding=new Thickness(6,1,6,1);total.CornerRadius=new CornerRadius(9);row.Children.Add(total);b.Content=row;
            }
            navigation.Children.Add(new Border{Child=b,BorderThickness=new Thickness(0,0,0,2),BorderBrush=i==tab?BrushOf(Teal):Brushes.Transparent,Margin=new Thickness(0,0,12,0)});
        }
    }
    private void UpdateFooter()
    {
        footer.MinHeight=42;
        if(tab==1){SearchFooter();return;}
        if(tab==2){footer.Child=Caption("收藏保存在本机，取消收藏不会删除模型文件。");return;}
        var bottom=GridOf("40,Auto");
        var summary=Columns("*,Auto");
        var line=Stack(false);
        var totals=Text($"{catalog.Packs.Length} 套模型     ·     {Size(catalog.Size)}",13,Txt);
        totals.ToolTip=$"已识别的模型权重与附件共 {catalog.Paths} 条路径，总大小按去重后的 {catalog.Files} 个文件计算";
        totals.Margin=new Thickness(0,0,14,0);line.Children.Add(totals);
        if(catalog.Skipped>0)
        {
            var skipped=Text($"跳过 {catalog.Skipped}",13,"#A24D2A");
            skipped.ToolTip="包括无权限、无法读取、格式异常或缺少分卷的条目。";line.Children.Add(skipped);
        }
        Add(summary,line);Add(summary,Caption(scanStatus),1);Add(bottom,summary);
        var locations=Columns("104,*,104");
        Add(locations,Text($"扫描位置  {roots.Length}",13,Txt,true));
        var paths=Scroll(LocationRows());paths.MaxHeight=72;Add(locations,paths,1);
        var add=IconButton("添加目录","\uE838",ImportFolders,"Link");
        add.Height=34;Add(locations,add,2);
        var card=Card(locations);card.Padding=new Thickness(14,3,8,3);
        Add(bottom,card,row:1);footer.Child=bottom;
    }

    private static bool SamePack(ModelIndex.PackInfo p,RunPlan? plan)=>plan!=null&&p.Aliases.Contains(plan.Model.Path,StringComparer.OrdinalIgnoreCase);
    private static string Tier(ModelPack m)=>System.Text.RegularExpressions.Regex.Match(Path.GetFileName(m.Path),@"(?i)(Balanced|Compact|Ultra|Lite)(?:-v\d+)?").Value;
    private static string Quant(ModelPack model)
    {
        var quant=ModelIndex.Quantization(Path.GetFileName(model.Path));
        if(quant.Length!=0)return quant;
        return model.Kind=="Strata"&&Tier(model)!=""?Tier(model)+" 档":"未标明";
    }
    private static bool Qwen4(ModelPack m)=>m.Family.Equals("Qwen4-35B-A3B",StringComparison.OrdinalIgnoreCase);
    private static string Source(ModelPack m)
    {
        if(Qwen4(m))return "阿里巴巴  ·  Qwen";
        if(m.Family.StartsWith("Qwen",StringComparison.OrdinalIgnoreCase))return "Qwen";
        if(m.Family.StartsWith("DeepSeek",StringComparison.OrdinalIgnoreCase))return "DeepSeek";
        if(m.Family.StartsWith("Llama",StringComparison.OrdinalIgnoreCase))return "Meta";
        if(m.Family.StartsWith("Gemma",StringComparison.OrdinalIgnoreCase))return "Google";
        return "待确认";
    }
    private static string AddedBy(ModelPack m)=>Contains(m.Path,"SC117")?"SC117":"";
    private static string Mode(ModelPack m)=>Contains(m.Path,"abliterated")?"Abliterated":
        Contains(m.Path,"uncensored")?"Uncensored":m.Kind=="llama.cpp"?"GGUF":m.Kind=="Strata"?"标准版":m.Kind;
    private static string TokenLength(long tokens)=>tokens>=1024&&tokens%1024==0?$"{tokens/1024:N0}K":tokens.ToString("N0");
    private void SetupLocal()
    {
        var filters=Columns("2.6*,10,1.08*,10,1.05*,10,1.12*,10,1.36*");
        Add(filters,SearchBox(localQuery,"搜索模型、量化或出品方"));
        int i=2;
        foreach(var combo in new[]{engine,format,feature,order})
        {
            Add(filters,combo,i);i+=2;
            combo.SelectionChanged+=(_,_)=>FilterLocal();
        }
        localQuery.TextChanged+=(_,_)=>FilterLocal();
        Add(local,filters);
        var panes=Columns("1.38*,14,*");panes.ColumnDefinitions[2].MinWidth=383;
        var left=GridOf("49,*");
        var head=Columns("*,90,45,75,35");head.Margin=new Thickness(18,0,10,0);
        Add(head,Text("模型",13,Txt,true));Add(head,Text("引擎",13,Txt,true),1);
        var vision=Text("图片",13,Txt,true);vision.TextAlignment=TextAlignment.Center;Add(head,vision,2);
        Add(head,Right("整包大小",Txt,13,true),3);
        Add(left,new Border{Background=BrushOf("#F5F7F9"),CornerRadius=new CornerRadius(12,12,0,0),Child=head},row:0);
        packRows=Rows(PackRow,PackDetail);packRows.Margin=new Thickness(2,2,2,4);
        packRows.KeyDown+=(_,args)=>{if(args.Key==Key.Enter&&packRows.SelectedItem is ModelIndex.PackInfo p)SelectPack?.Invoke(p.Model);};
        Add(left,packRows,row:1);Add(left,localEmpty,row:1);
        Add(panes,Card(left));Add(panes,details,2);details.VerticalAlignment=VerticalAlignment.Stretch;
        Add(local,panes,row:1);
    }
    private string DisplayEngine(ModelIndex.PackInfo pack)
    {
        if(pack.Model.Kind!="llama.cpp"||!GufoModels.Supports(pack.Model))return pack.Model.Kind;
        if(engine.SelectedIndex==4)return "Gufo";
        if(engine.SelectedIndex==3)return "llama.cpp";
        if(SamePack(pack,currentPlan))return currentPlan!.Engine.Kind;
        if(SamePack(pack,configuredPlan))return configuredPlan!.Engine.Kind;
        return pack.Model.Kind;
    }
    private static bool Alternate(ModelPack m)=>m.Kind=="Strata"?Contains(m.Path,"abliterated"):Contains(m.Variant,"V1");
    private static ContextMenu LocalMenu(LibraryController owner,ModelIndex.PackInfo p)
    {
        ModelPack m=p.Model;
        return Actions(("应用并配置","\uE768",()=>owner.SelectPack?.Invoke(m)),
            (owner.IsPinned(m.Path)?"取消收藏":"收藏模型","\uE734",()=>owner.TogglePin(m.Path)),
            MenuDivider,
            ("查看文件与路径","\uE8A5",()=>owner.ShowPaths(p)),
            ("打开所在目录","\uE8B7",()=>Open(Path.GetDirectoryName(m.Path)!)),
            ("复制模型路径","\uE8C8",()=>Copy(m.Path)),
            ("复制模型名称","\uE8C8",()=>Copy(m.Family)));
    }
    private FrameworkElement PackRow(object obj)
    {
        var p=(ModelIndex.PackInfo)obj;var m=p.Model;
        var row=Columns("*,90,45,75,35");
        row.Height=70;row.Margin=new Thickness(13,0,6,0);
        var name=Columns("41,*");
        var displayKind=DisplayEngine(p);
        var mark=PackArt.Mark(displayKind,41,Alternate(m));mark.HorizontalAlignment=HorizontalAlignment.Left;
        Add(name,mark);
        var description=Stack(true);description.VerticalAlignment=VerticalAlignment.Center;description.Margin=new Thickness(7,0,6,0);
        var main=Text(m.Family,15,"#111A22",true);main.Margin=new Thickness(0,0,0,3);description.Children.Add(main);
        string sub=m.Variant==m.Family?Mode(m)+"  ·  "+Quant(m):
            m.Kind=="Strata"?m.Variant+(Contains(m.Path,"abliterated")?"  ·  Abliterated":"  ·  标准版"):m.Variant;
        if(SamePack(p,currentPlan))sub+="   ·   运行中";
        else if(SamePack(p,configuredPlan))sub+="   ·   已应用";
        else if(IsPinned(m.Path))sub+="   ·   已收藏";
        description.Children.Add(Caption(sub,SamePack(p,currentPlan)?Teal:"#53616D"));
        Add(name,description,1);
        Add(row,name);
        var engine=Stack(false);engine.VerticalAlignment=VerticalAlignment.Center;
        var logo=PackArt.Mini(displayKind,20);logo.Margin=new Thickness(0,0,7,0);engine.Children.Add(logo);
        engine.Children.Add(Text(displayKind));Add(row,engine,1);
        var vision=Icon(p.Images?"\uEB9F":"\uE738",p.Images?Txt:Muted,18);
        vision.ToolTip=p.Images?(m.Kind=="Basalt"?"内置视觉权重":"已找到视觉附件"):"未找到视觉权重";
        Add(row,vision,2);Add(row,Right(Size(m.Bytes),Ink,13),3);
        var more=ButtonOf("",()=>{},"Link");more.Content=Icon("\uE712",Txt,14);more.Width=32;more.Height=30;more.Padding=new Thickness(0);
        more.HorizontalAlignment=HorizontalAlignment.Right;more.ToolTip="更多操作";
        more.Click+=(_,e)=>{
            e.Handled=true;packRows.SelectedItem=p;
            var menu=LocalMenu(this,p);menu.PlacementTarget=more;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;
        };
        Add(row,more,4);
        var border=RowBorder(row);border.ToolTip=m.Path;
        border.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2&&!more.IsMouseOver){e.Handled=true;SelectPack?.Invoke(m);}};
        border.ContextMenu=LocalMenu(this,p);return border;
    }
    private bool IsPinned(string path)=>prefs.Packs.Contains(path,StringComparer.OrdinalIgnoreCase);
    private void TogglePin(string path)
    {
        if(IsPinned(path))prefs.Packs.RemoveAll(x=>string.Equals(x,path,StringComparison.OrdinalIgnoreCase));else prefs.Packs.Add(path);
        SavePrefs();packRows.Items.Refresh();if(packRows.SelectedItem!=null)PackDetail(packRows.SelectedItem);
        if(tab==2)RefreshSaved();
    }
    private void FilterLocal()
    {
        if(applyingLocal)return;
        string q=localQuery.Text.Trim();
        var packs=catalog.Packs.Where(x=>(engine.SelectedIndex<=0||(engine.SelectedIndex==4?x.Model.Kind=="llama.cpp"&&GufoModels.Supports(x.Model):x.Model.Kind==(string)engine.SelectedItem))&&
            (format.SelectedIndex<=0||Path.GetExtension(x.Model.Path).Equals("."+(string)format.SelectedItem,StringComparison.OrdinalIgnoreCase))&&
            (q==""||Contains(x.Model.Name+" "+x.Model.Kind+" "+x.Model.Path+" "+Source(x.Model)+(GufoModels.Supports(x.Model)?" Gufo":"")+(Qwen4(x.Model)?" 千问四 通义千问":"") ,q))&&
            (feature.SelectedIndex switch{1=>x.Images,2=>!x.Images,3=>Contains(x.Model.Path,"abliterated"),4=>Contains(x.Model.Path,"uncensored"),
                5=>x.Model.Mtp!=null,6=>x.Aliases.Length>1,_=>true}));
        var list=(order.SelectedIndex switch{1=>packs.OrderByDescending(x=>x.Files[0].Size),2=>packs.OrderBy(x=>x.Model.Name),_=>packs}).ToArray();
        string? old=selected;
        packRows.ItemsSource=list;
        localEmpty.Child=null;
        if(list.Length==0)
        {
            var prompt=Stack(true);prompt.VerticalAlignment=VerticalAlignment.Center;
            prompt.Children.Add(Empty(catalog.Packs.Length==0?"尚未发现本地模型。":"没有符合当前筛选的模型。"));
            var localAction=catalog.Packs.Length==0?IconButton("导入文件","\uE898",Import,"Soft"):
                ButtonOf("清除筛选",()=>ResetLocalFilters(),"Soft");
            localAction.Width=118;localAction.Height=35;prompt.Children.Add(localAction);localEmpty.Child=prompt;
            var online=Stack(true);online.VerticalAlignment=VerticalAlignment.Center;
            online.Children.Add(new Viewbox{Height=110,Child=PackageIllustration("search")});
            var browse=IconButton("在线搜索","\uE721",()=>Apply(new("",0,engine.SelectedIndex,0,true,false,false,false)),"Primary");
            browse.Width=121;browse.Height=35;online.Children.Add(browse);details.Child=Card(online);
            return;
        }
        packRows.SelectedItem=list.FirstOrDefault(x=>x.Aliases.Contains(old,StringComparer.OrdinalIgnoreCase))??list[0];
        packRows.ScrollIntoView(packRows.SelectedItem);
    }
    private static Border PackBanner()
    {
        var fill=new LinearGradientBrush();
        fill.StartPoint=new Point(0,1);fill.EndPoint=new Point(1,0);
        fill.GradientStops.Add(new(Color.FromRgb(246,241,255),0));
        fill.GradientStops.Add(new(ColorsOf("#FEFDFF"),0.45));
        fill.GradientStops.Add(new(ColorsOf("#F2EAFE"),1));
        var art=new Canvas{Width=440,Height=132,ClipToBounds=true};
        void Stroke(string geometry,string color)=>art.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse(geometry),Fill=BrushOf(color)});
        Stroke("M366,0 H396 L440,44 V72 Z","#42E1C9FF");
        Stroke("M391,0 H392 L440,48 V49 Z M311,0 H312 L391,79 H390 Z","#6CD6B4FF");
        Stroke("M0,83 L49,132 H27 L0,105 Z M376,132 L440,82 V132 Z","#48E8D4FE");
        Stroke("M0,86 L46,132 H44 L0,88 Z M0,72 L60,132 H59 L0,73 Z M390,132 L440,82 V84 L392,132 Z","#83CFB0FA");
        var box=new Viewbox{Child=art,Stretch=Stretch.Fill};
        return new Border{Background=fill,CornerRadius=new CornerRadius(12,12,0,0),Child=box,IsHitTestVisible=false};
        static Color ColorsOf(string hex)=>((SolidColorBrush)BrushOf(hex)).Color;
    }
    private void PackDetail(object obj)
    {
        var p=(ModelIndex.PackInfo)obj;
        var model=p.Model;selected=model.Path;
        var pane=GridOf("*,74");
        var info=Stack(true);
        var banner=new Grid{Height=133};Add(banner,PackBanner());
        var hero=Columns("86,*");hero.Margin=new Thickness(13,0,13,0);
        var art=PackArt.Mark(DisplayEngine(p),74,Alternate(model));art.ToolTip=model.Name;Add(hero,art);
        var meta=Stack(true);meta.VerticalAlignment=VerticalAlignment.Center;
        var title=Columns("*,34");title.Height=35;
        var name=Text(model.Family,22,"#101424",true);name.ToolTip=model.Name;Add(title,name);
        bool pinned=IsPinned(model.Path);
        var pin=ButtonOf("",()=>TogglePin(model.Path),"Link");
        pin.Padding=new Thickness(0);pin.Content=Icon(pinned?"\uE735":"\uE734",Teal,19);pin.ToolTip=pinned?"取消收藏":"收藏模型";
        System.Windows.Automation.AutomationProperties.SetName(pin,(string)pin.ToolTip);
        Add(title,pin,1);meta.Children.Add(title);
        var labels=new WrapPanel{Margin=new Thickness(0,5,0,2)};
        void Label(string label,string color,string fill,string tip)
        {
            var tag=Tag(label);tag.Background=BrushOf(fill);tag.ToolTip=tip;tag.Margin=new Thickness(0,0,5,4);
            tag.Padding=new Thickness(6,3,6,3);((TextBlock)tag.Child).Foreground=BrushOf(color);labels.Children.Add(tag);
        }
        if(Qwen4(model))Label("通义千问四","#6141AE","#E8DFFE","基础模型  ·  "+model.Family);
        Label(Qwen4(model)?"阿里巴巴":Source(model),"#265AA2","#E0EDFF","出品方  ·  "+Source(model));
        var live=SamePack(p,currentPlan)?currentPlan:null;
        var chosen=SamePack(p,configuredPlan)?configuredPlan:null;
        Label(DisplayEngine(p),Teal,Pale,GufoModels.Supports(model)?"此 GGUF 可由 llama.cpp 或 Gufo 加载，具体引擎在运行页选择。":(live??chosen)?.Engine.ToString()??"模型包引擎");
        string quant=Quant(model).Replace(" 档","");
        Label(quant,"#53506C","#ECEAF7",model.Kind=="Strata"?"文件标注档位，实际精度以权重为准":"文件标注量化");
        meta.Children.Add(labels);
        var download=queue.FirstOrDefault(d=>d.Completed&&model.Path.StartsWith(d.Spec.Destination+"\\",StringComparison.OrdinalIgnoreCase));
        string packer=download?.Spec.Id.Split('/')[0]??AddedBy(model);
        string formatName=Path.GetExtension(model.Path).TrimStart('.').ToUpperInvariant();
        var caption=Caption((packer==""?"":packer+"  ·  ")+formatName+(Mode(model).Equals(formatName,StringComparison.OrdinalIgnoreCase)?"":"  ·  "+Mode(model))+"  /  文本输出",Txt);
        caption.ToolTip="模型包  ·  "+model.Name+"\n"+model.Path;meta.Children.Add(caption);
        Add(hero,meta,1);Add(banner,hero);info.Children.Add(banner);
        var body=Stack(true);body.Margin=new Thickness(17,0,17,0);info.Children.Add(body);
        var input=Columns("54,*,8,*,8,*");input.Height=70;Add(input,Text("输入"));
        void Capability(int index,string glyph,string title,bool? available,string help)
        {
            string color=available==true?Teal:available==false?"#78828C":Txt;
            var item=Stack(false);item.HorizontalAlignment=HorizontalAlignment.Center;
            var icon=Icon(glyph,color,16);icon.Margin=new Thickness(0,0,7,0);
            item.Children.Add(icon);item.Children.Add(Text(title,13,color));
            var label=new Border{Child=item,CornerRadius=new CornerRadius(7),Height=37,ToolTip=help,
                Background=BrushOf(available==true?Pale:available==false?"#F4F5F7":"#FFFFFF"),
                BorderBrush=BrushOf(available==true?"#B3E0D9":"#D7DFE7"),BorderThickness=new Thickness(1)};
            Add(input,label,index);
        }
        Capability(1,"\uE8BD","文字",true,"模型包面向文字推理，输出为文本。");
        bool closed=(live??chosen)?.Vision=="off";
        Capability(3,"\uEB9F",p.Images?closed?"图片已关":"图片":"图片未知",p.Images&&!closed,
            p.Images?"已识别视觉权重，需引擎支持。":"未发现视觉附件，尚未验证。");
        Capability(5,"\uE714",Qwen4(model)&&p.Images?"视频待验":"视频未知",Qwen4(model)&&p.Images?null:false,
            Qwen4(model)?"基础模型含视频配置，视频输入取决于引擎支持。":"未验证视频能力。");
        body.Children.Add(input);body.Children.Add(Line(0,0));
        var ctx=Columns("*,1,*,1,*");ctx.Height=85;
        // https://huggingface.co/Qwen/Qwen4-35B-A3B/blob/main/config.json
        int? native=p.Files[0].Context??(Qwen4(model)?1048576:null);
        void Cell(int n,string key,string value,string tip)
        {
            var stack=Stack(true);stack.ToolTip=tip;stack.VerticalAlignment=VerticalAlignment.Center;
            var display=Text(value,value.StartsWith("未",StringComparison.Ordinal)?17:22,"#101624",true);
            display.TextAlignment=TextAlignment.Center;stack.Children.Add(display);
            var label=Text(key,13,Txt);label.TextAlignment=TextAlignment.Center;label.Margin=new Thickness(0,2,0,0);stack.Children.Add(label);
            Add(ctx,stack,n);
            if(n!=0)Add(ctx,new Border{Background=BrushOf(Rule),Height=42},n-1);
        }
        var plan=chosen??live;
        Cell(0,"原生上下文",native.HasValue?TokenLength(native.Value):"未标明",
            p.Files[0].Context!=null?"本地模型文件头中的上下文长度":native.HasValue?"Qwen 官方配置为 1,048,576 token，当前引擎可能低于此值。":"未读取到可信上下文上限。");
        Cell(2,chosen!=null?"配置上下文":live!=null?"运行上下文":"配置上下文",plan==null?"未应用":plan.ContextK+"K","当前方案的上下文设置。");
        Cell(4,"对话输出上限",plan==null?"未应用":TokenLength(plan.MaxTokens),"内置对话单次思考与正文合计上限，还受剩余上下文限制。外部调用由客户端指定。");
        body.Children.Add(ctx);
        if(live!=null&&chosen!=null&&(live.ContextK!=chosen.ContextK||live.MaxTokens!=chosen.MaxTokens))
            body.Children.Add(Caption($"运行中   ·   上下文 {live.ContextK}K    最大输出 {TokenLength(live.MaxTokens)}",Teal));
        body.Children.Add(Line(0,10));
        var row=Columns("49,88,*");row.Height=32;
        Add(row,Text("存储",15,Ink,true));Add(row,ButtonOf("文件明细  ›",()=>ShowPaths(p),"Link"),1);
        Add(row,Right(Size(model.Bytes),Ink,15,true),2);body.Children.Add(row);
        var segments=Columns("");segments.Height=14;segments.Margin=new Thickness(0,9,0,10);body.Children.Add(segments);
        string[] colors={"#07917E","#4794F3","#9D9CEB","#D6936D"};
        int i=0;
        void Section(string label,long bytes,string tip,bool last)
        {
            string color=colors[i%colors.Length];
            var part=Columns("22,*,106,66");part.Height=27;
            Add(part,new Border{Background=BrushOf(color),Width=13,Height=13,HorizontalAlignment=HorizontalAlignment.Left,CornerRadius=new CornerRadius(3)});
            Add(part,Text(label,13,Txt),1);Add(part,Right(Size(bytes),Ink),2);
            Add(part,Right((bytes*1d/Math.Max(1,model.Bytes)).ToString("P1"),Txt,12),3);part.ToolTip=tip;body.Children.Add(part);
            segments.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0,bytes),GridUnitType.Star),MinWidth=5});
            Add(segments,new Border{Background=BrushOf(color),CornerRadius=new CornerRadius(i==0?7:0,last?7:0,last?7:0,i==0?7:0)},i++);
        }
        var primary=p.Files[0];long split=primary.ConfigSize+primary.VisionSize;
        if(model.Kind=="Basalt"&&p.Files.Length==1&&split>0&&split<primary.Size)
        {
            Section("主权重与其他",primary.Size-split,primary.Path,false);
            if(primary.VisionSize>0)Section("内置视觉权重",primary.VisionSize,"包内视觉组件",primary.ConfigSize==0);
            if(primary.ConfigSize>0)Section("配置与分词器",primary.ConfigSize,"包内元数据",true);
        }
        else
        {
            var groups=p.Files.GroupBy(x=>ModelIndex.PleFile(x.Name)?"PLE  扩展权重":ModelIndex.VisionFile(x.Name)?"视觉权重":ModelIndex.MtpFile(x.Name)?"MTP  推测解码":"模型权重").ToArray();
            foreach(var group in groups)
            {
                bool shared=group.Any(e=>catalog.Packs.Any(other=>p!=other&&other.Files.Any(f=>f.Key==e.Key)));
                Section(group.Key+(group.Count()>1?"  ·  "+group.Count()+" 分卷":"")+(shared?"  ·  共用":""),group.Sum(x=>x.Size),group.First().Path,i==groups.Length-1);
            }
        }
        if(model.Kind=="Strata"&&(model.Ple==null||model.Tokenizer==null))body.Children.Add(Caption("未找到完整的 PLE 和分词器，请核对文件。",Amber));
        Add(pane,Scroll(info));
        var actions=GridOf("1,*");actions.Margin=new Thickness(15,0,15,0);Add(actions,Line(0,0));
        var use=IconButton("应用并配置","\uE768",()=>SelectPack?.Invoke(model),"Primary");use.Height=43;
        foreach(TextBlock text in ((StackPanel)use.Content).Children){text.FontSize=15;text.FontWeight=FontWeights.SemiBold;}
        Add(actions,use,row:1);Add(pane,actions,row:1);
        var card=Card(pane);card.BorderBrush=BrushOf("#DED5F3");details.Child=card;
    }
    private void ShowPaths(ModelIndex.PackInfo p)
    {
        var dialog=Dialog("文件明细",790,490);
        var pane=GridOf("35,30,*,45");pane.Margin=new Thickness(20);
        Add(pane,Text(p.Model.Name,16,Ink,true));Add(pane,Caption("共用文件只计一次。总计为权重与附件的逻辑大小，不含分词器。"),row:1);
        var list=Stack(true);var paths=p.Aliases.Concat(p.Files.Skip(1).Select(f=>f.Path));
        if(p.Model.Tokenizer is string tokenizer)paths=paths.Append(tokenizer);
        foreach(string path in paths)
        {
            var line=Columns("*,78");line.Height=60;
            var file=Stack(true);file.VerticalAlignment=VerticalAlignment.Center;
            var label=Text(Path.GetFileName(path),13,Ink,true);label.Margin=new Thickness(0,0,0,4);file.Children.Add(label);file.Children.Add(Caption(path));
            file.ToolTip=path;Add(line,file);
            line.Background=Brushes.Transparent;
            line.ContextMenu=Actions(("复制路径","\uE8C8",()=>Copy(path)),("打开所在目录","\uE8B7",()=>Open(Directory.Exists(path)?path:Path.GetDirectoryName(path)!)));
            Add(line,ButtonOf("复制路径",()=>Copy(path),"Link"),1);list.Children.Add(line);list.Children.Add(Line(0,0));
        }
        Add(pane,Scroll(list),row:2);var button=ButtonOf("复制全部路径",()=>Copy(string.Join(Environment.NewLine,paths)),"Soft");
        button.HorizontalAlignment=HorizontalAlignment.Right;button.Height=34;Add(pane,button,row:3);dialog.Content=pane;dialog.ShowDialog();
    }

    private T? Read<T>(string file) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(data,file+".json")));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    private bool Save(string file,object value)
    {
        try
        {
            Directory.CreateDirectory(data);
            string path=Path.Combine(data,file+".json");
            File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(value));
            File.Move(path+".tmp",path,true);return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
    }
    internal static string Size(long bytes)=>bytes>=1073741824?(bytes/1073741824d).ToString("0.00")+" GiB":
        bytes>=1048576?(bytes/1048576d).ToString("0.0")+" MiB":bytes>=1024?(bytes/1024d).ToString("0.0")+" KiB":bytes+" B";
    private static bool Contains(string source,string query)=>source.Contains(query,StringComparison.OrdinalIgnoreCase);
    private static void Tell(string text)=>MessageBox.Show(text,"ModelDock · 模型库",MessageBoxButton.OK,MessageBoxImage.Information);
    private static void Open(string path)
    {
        try
        {
            if(!Directory.Exists(path)&&!path.StartsWith("https://huggingface.co/",StringComparison.Ordinal))throw new IOException("目录不存在。");
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
        }
        catch(Exception e){Tell(e.Message);}
    }
    private Window Dialog(string title,int w,int h)
    {
        var win=new Window{Title=title,Width=w,Height=h,Owner=Window.GetWindow(view)??Window.GetWindow(tasks),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,MinWidth=400,MinHeight=240};
        win.SetResourceReference(FrameworkElement.StyleProperty,"Surface");return win;
    }
}
