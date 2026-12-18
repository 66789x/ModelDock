using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ModelDock;

public sealed partial class LibraryController
{
    private static readonly string[] SortFields={"trendingScore","createdAt","lastModified","downloads","likes"};
    private readonly Dictionary<int,HubPage> pages=new();
    private readonly List<string?> cursors=new(){null};
    private readonly TextBlock pageTitle=Text("近期热门",15,Ink,true);
    private readonly Button previousPage=new(),nextPage=new(),refreshPage=new();
    private bool projecting,searchDirty,inspectingGufo;
    private int currentPage,activeSort,failedPage=-1;
    private string activeQuery="",pageSource="";
    private string? errorText;
    private DateTimeOffset loadedAt;
    private HubPage? popular;

    private FrameworkElement PageHeader()
    {
        var title=Columns("79,*,33,33,33");title.Margin=new Thickness(17,0,12,0);
        Add(title,pageTitle);matches.TextAlignment=TextAlignment.Right;
        matches.Margin=new Thickness(0,0,8,0);Add(title,matches,1);
        void Control(Button button,int col,string icon,string name,Action click)
        {
            button.SetResourceReference(FrameworkElement.StyleProperty,"Link");
            button.Width=30;button.Height=30;button.Padding=new Thickness(0);
            button.Content=Icon(icon,Txt,13);button.ToolTip=name;
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>click();Add(title,button,col);
        }
        Control(refreshPage,2,"\uE72C","刷新当前页",RetryPage);
        Control(previousPage,3,"\uE76B","上一页",()=>_=LoadPageAsync(currentPage-1));
        Control(nextPage,4,"\uE76C","下一页",()=>_=LoadPageAsync(currentPage+1));
        UpdatePageControls();
        return title;
    }
    private void UpdatePageControls()
    {
        bool idle=lookup==null;
        refreshPage.IsEnabled=idle;
        previousPage.IsEnabled=idle&&currentPage>0;
        nextPage.IsEnabled=idle&&cursors.Count>currentPage+1;
        foreach(var button in new[]{previousPage,nextPage,refreshPage})
            button.Opacity=button.IsEnabled?1:0.35;
        refreshPage.ToolTip=failedPage>=0?"重试第 "+(failedPage+1)+" 页":"刷新当前页";
        searchButton.Content=idle?"搜索":"取消";
    }
    private void RetryPage()=>_=LoadPageAsync(failedPage>=0?failedPage:currentPage,force:true);

    private static StackPanel RetryMessage(string message,Action retry)
    {
        var panel=Stack(true);panel.VerticalAlignment=VerticalAlignment.Center;
        var text=Empty(message);text.TextAlignment=TextAlignment.Center;
        var button=IconButton("重试","\uE72C",retry,"Soft");
        button.Height=34;button.Width=96;panel.Children.Add(text);panel.Children.Add(button);return panel;
    }
    private void ResetSearchFilters()
    {
        applying=true;
        kind.SelectedIndex=tag.SelectedIndex=0;
        supported.IsChecked=true;vision.IsChecked=hide.IsChecked=free.IsChecked=false;
        applying=false;
        FilterSearch();
    }

    // Persist only the unpersonalized first page. No typed queries or private manifests are saved here.
    private HubPage? CachedPopular()
    {
        var page=Read<HubPage>("公开热门");
        if(page?.Rows==null||page.Rows.Length is <1 or >150||page.FetchedAt>DateTimeOffset.UtcNow.AddMinutes(5)||
            page.Cursor?.Length>4096||page.Cursor?.Any(char.IsControl)==true)return null;
        try
        {
            foreach(var item in page.Rows)
            {
                if(item?.Id==null||item.Tags==null||item.Tags.Any(t=>t==null))return null;
                HubClient.CheckRepo(item.Id);
            }
        }
        catch(System.IO.InvalidDataException){return null;}
        return page;
    }
    private Task SearchAsync()
    {
        bool changed=!hasSearched||query.Text.Trim()!=activeQuery||sort.SelectedIndex!=activeSort;
        return LoadPageAsync(0,newSearch:changed,force:true);
    }
    private async Task LoadPageAsync(int page,bool newSearch=false,bool force=false)
    {
        if(disposed||page<0||page>=cursors.Count)return;
        lookup?.Cancel();
        using var cancel=new CancellationTokenSource();
        lookup=cancel;hasSearched=true;
        if(newSearch)
        {
            activeQuery=query.Text.Trim();activeSort=Math.Clamp(sort.SelectedIndex,0,SortFields.Length-1);
            currentPage=0;pages.Clear();cursors.Clear();cursors.Add(null);
            results=Array.Empty<Repository>();repoList.ItemsSource=null;
            manifestLookup?.Cancel();manifestLookup=null;refreshTarget=null;toggleBookmark=null;
            pageTitle.Text=activeQuery.Length==0?sort.Items[activeSort].ToString()!.Split('/')[^1].Trim():"搜索结果";
            if(activeQuery.Length==0&&activeSort==0)pageTitle.Text="近期热门";
            pageSource="";loadedAt=default;
        }
        failedPage=-1;errorText=null;UpdatePageControls();
        if(results.Length==0)
        {
            searchMessage.Child=Empty("正在获取 Hugging Face 模型列表…");
            inspector.Child=Empty("选中仓库后可查看量化版本与配套文件。");
        }
        matches.Text="正在加载第 "+(page+1)+" 页…";
        try
        {
            bool home=page==0&&activeSort==0&&activeQuery.Length==0;
            if(!force&&pages.TryGetValue(page,out var existing))
            {
                cancel.Token.ThrowIfCancellationRequested();
                UsePage(page,existing,"");return;
            }
            if(home&&!force)
            {
                var cached=popular??await Task.Run(CachedPopular,cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if(cached!=null)
                {
                    popular=cached;
                    if(DateTimeOffset.UtcNow-cached.FetchedAt<TimeSpan.FromMinutes(15))
                    {
                        UsePage(0,cached,"缓存");return;
                    }
                    // A stale page stays visible until the live refresh succeeds.
                    UsePage(0,cached,"缓存");matches.Text="正在更新热门…";
                }
            }
            if(force)hub.InvalidateManifests();
            var response=await hub.SearchPageAsync(activeQuery,SortFields[activeSort],cursors[page],cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if(home&&response.Rows.Length>0)
            {
                popular=response;
                _=Task.Run(()=>Save("公开热门",response));
            }
            UsePage(page,response,"");
        }
        catch(Exception ex)
        {
            if(lookup!=cancel||disposed)return;
            failedPage=page;
            errorText=cancel.IsCancellationRequested?"已取消请求":SafeError(ex);
            if(results.Length==0)
            {
                matches.Text=cancel.IsCancellationRequested?"请求已取消":"暂时无法连接";
                searchMessage.Child=RetryMessage(errorText,RetryPage);
                inspector.Child=Empty("已安装的模型可离线使用。");
            }
            else
            {
                pageSource=cancel.IsCancellationRequested?"已取消":"更新失败";
                FilterSearch(fromLoad:true);
            }
        }
        finally
        {
            if(lookup==cancel)
            {
                lookup=null;UpdatePageControls();
            }
        }
    }
    private void UsePage(int index,HubPage page,string source)
    {
        currentPage=index;loadedAt=page.FetchedAt;pageSource=source;results=page.Rows;
        if(!pages.TryGetValue(index,out var existing)||!ReferenceEquals(existing,page))
        {
            // Replace stale cursors when a page is explicitly refreshed.
            if(cursors.Count>index+1)cursors.RemoveRange(index+1,cursors.Count-index-1);
            foreach(int stale in pages.Keys.Where(i=>i>index).ToArray())pages.Remove(stale);
            if(page.Cursor!=null&&!cursors.Contains(page.Cursor))cursors.Add(page.Cursor);
            pages[index]=page;
            if(pages.Count>8)pages.Remove(pages.Keys.MaxBy(n=>Math.Abs(n-index)));
        }
        FilterSearch(fromLoad:true);
    }

    private void FilterSearch(bool fromLoad=false)
    {
        if(disposed||applying||!hasSearched||!fromLoad&&(lookup!=null||failedPage>=0&&results.Length==0))return;
        metricHeader.Text=activeSort switch{1=>"发布时间",2=>"更新时间",3=>"下载",4=>"下载",_=>"热度"};
        bool gufo=kind.SelectedIndex==4;
        searchDirty=false;
        bool exact=activeQuery.Contains('/');
        var rows=results.Where(r=>(supported.IsChecked!=true||Compatible(r)||exact)&&
            (kind.SelectedIndex<=0||(gufo?r.Engine=="llama.cpp"&&GufoModels.Supports(r.Id):r.Engine==(string)kind.SelectedItem))&&
            (vision.IsChecked!=true||Regex.IsMatch(r.Search,@"(vision|visual|image-text|vl-|multimodal|image-to-text|any-to-any)",RegexOptions.IgnoreCase))&&
            (free.IsChecked!=true||!r.Gated)&&(hide.IsChecked!=true||!LocalMatch(r))&&HasLabel(r.Search)).ToArray();
        var previous=repoList.SelectedItem as Repository;
        var next=rows.FirstOrDefault(x=>x.Id==previous?.Id)??rows.FirstOrDefault();
        projecting=true;
        try
        {
            repoList.ItemsSource=rows;repoList.SelectedItem=next;
            if(next!=null&&previous?.Id!=next.Id)repoList.ScrollIntoView(next);
        }
        finally{projecting=false;}
        string prefix=pageSource==""?"":pageSource+" · ";
        matches.Text=$"{prefix}第 {currentPage+1} 页  ·  {rows.Length} / {results.Length}";
        matches.Foreground=BrushOf(failedPage>=0?Amber:Muted);
        matches.ToolTip=(errorText==null?"":errorText+"，点击刷新重试。\n")+
            $"本页匹配 {rows.Length} 个仓库，共 {results.Length} 个。\n获取于 {loadedAt.LocalDateTime:MM-dd HH:mm}";
        if(next==null)
        {
            manifestLookup?.Cancel();manifestLookup=null;refreshTarget=null;toggleBookmark=null;
            var empty=Stack(true);empty.VerticalAlignment=VerticalAlignment.Center;
            empty.Children.Add(new Viewbox{Height=86,Child=PackageIllustration("search")});
            var message=Empty(results.Length==0?"没有找到模型，试试其他关键词。":"当前页没有匹配的仓库。");
            message.Margin=new Thickness(0,8,0,16);empty.Children.Add(message);
            void Clear()
            {
                applying=true;
                supported.IsChecked=vision.IsChecked=free.IsChecked=hide.IsChecked=false;
                tag.SelectedIndex=kind.SelectedIndex=0;applying=false;FilterSearch();
            }
            var action=results.Length==0?ButtonOf("浏览热门模型",()=>Apply(new("",0,0,0,true,false,false,false)),"Soft"):
                ButtonOf("显示本页全部",Clear,"Soft");
            action.Width=120;action.Height=34;empty.Children.Add(action);searchMessage.Child=empty;
            inspector.Child=Empty("选中一个仓库查看可下载文件。");
        }
        else
        {
            searchMessage.Child=null;
            if(previous?.Id!=next.Id||fromLoad&&failedPage<0||inspectingGufo!=gufo)_=InspectAsync(next);
        }
    }
}
