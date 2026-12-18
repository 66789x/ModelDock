using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ModelDock;

partial class Checks
{
    private class HubFixture : HttpMessageHandler
    {
        internal int Searches,Manifests,Downloads;
        internal bool Offline,Block,FailManifest;
        internal volatile bool BlockDownload;
        private readonly byte[] sample="GGUF\u0003\0\0\0sample"u8.ToArray();
        private static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK)
            {Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value))};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            if(uri.Host!="huggingface.co"||uri.Scheme!="https"||request.Headers.Authorization!=null)
                throw new InvalidDataException("Unexpected host or credential");
            if(uri.AbsolutePath=="/api/models")
            {
                Searches++;
                if(Block)await Task.Delay(Timeout.Infinite,token);
                if(Offline)throw new HttpRequestException("offline");
                if(uri.Query.Contains("cursor="))
                {
                    if(!uri.Query.Contains("cursor=a%2Bb%3D"))throw new InvalidDataException("bad cursor");
                    return Json(new[]{new{id="one/second-GGUF",tags=new[]{"gguf"}}});
                }
                var response=Json(new[]{
                    new{id="one/Qwen4-35B-A3B-GGUF",tags=new[]{"gguf","vision"},gated=false},
                    new{id="two/test-basalt",tags=new[]{"basalt","coder"},gated=true},
                    new{id="three/uncensored-strata",tags=new[]{"strata"},gated=false},
                    new{id="four/other",tags=new[]{"diffusers"},gated=false}
                });
                response.Headers.TryAddWithoutValidation("Link","<https://huggingface.co/api/models?cursor=a%2Bb%3D>; rel=\"next\"");
                return response;
            }
            if(uri.AbsolutePath.StartsWith("/api/models/"))
            {
                Manifests++;
                if(FailManifest)throw new HttpRequestException("offline");
                string id=uri.AbsolutePath["/api/models/".Length..];
                return Json(new{id,tags=new[]{"gguf"},sha=new string('a',40),
                    siblings=new[]{new{rfilename="Qwen4-35B-A3B-Q4_K_M.gguf",size=sample.Length,lfs=new{sha256=Convert.ToHexString(SHA256.HashData(sample))}}}});
            }
            Downloads++;
            if(BlockDownload)await Task.Delay(Timeout.Infinite,token);
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(sample)};
        }
    }
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T:DependencyObject
    {
        if(parent is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var item in Children<T>(VisualTreeHelper.GetChild(parent,i)))yield return item;
    }
    private static void BrowseChecks(Action flush)
    {
        string folder=Path.Combine(Path.GetTempPath(),"browse-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var cachePath=Path.Combine(folder,"模型库","公开热门.json");
        var http=new HubFixture();
        using var library=new LibraryController(folder,new HubClient(http));
        var holder=new Border{Child=library.View};
        void Layout()
        {
            holder.Measure(new Size(1166,821));holder.Arrange(new Rect(0,0,1166,821));holder.UpdateLayout();flush();
        }
        var flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Read(string name,LibraryController? instance=null)=>typeof(LibraryController).GetField(name,flags)!.GetValue(instance??library);
        T Get<T>(string name)=>(T)Read(name)!;
        Button Find(string text)
        {
            Layout();
            return Children<Button>(holder).FirstOrDefault(x=>x.Content as string==text||AutomationProperties.GetName(x)==text)
                ??throw new InvalidDataException("Missing button: "+text);
        }
        void Click(ButtonBase button)
        {
            if(!button.IsEnabled)throw new InvalidOperationException("Button disabled");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Layout();
        }
        void Toggle(string name)
        {
            var check=Get<CheckBox>(name);check.IsChecked=check.IsChecked!=true;Click(check);
        }
        void Wait(Func<bool> ready)
        {
            for(int i=0;i<2000&&!ready();i++){flush();Thread.Sleep(2);}
            if(!ready())throw new TimeoutException("Fixture did not settle.");
            Layout();
        }
        void Idle()=>Wait(()=>Read("lookup")==null&&Read("manifestLookup")==null);
        var repos=Get<ListBox>("repoList");
        library.SetDevice("NVIDIA GeForce RTX 5070 Ti",64,16);
        library.SetDownloadFolder(folder);
        Require(http.Searches==0&&http.Manifests==0,"local tab never starts online requests");
        library.ShowSearch();Idle();
        Require(http.Searches==1&&repos.Items.Count==3&&http.Manifests==1,"automatic online discovery and device filter");
        library.ShowEngine("Gufo");
        Require(library.PreferredEngine=="Gufo","Gufo filter handoff");
        library.ShowSearch();Idle();
        Require(http.Searches==1&&http.Manifests==1&&library.PreferredEngine==null,"tab reuse without duplicate requests");
        Toggle("vision");Require(repos.Items.Count==1,"vision tags");
        Toggle("vision");Toggle("free");Require(repos.Items.Count==2,"gated repository filter");
        Toggle("supported");Require(repos.Items.Count==3,"show other formats");
        Click(Find("重置"));Require(repos.Items.Count==3&&Get<CheckBox>("supported").IsChecked==true,"reset filters");
        Get<ComboBox>("kind").SelectedIndex=4;Idle();
        Require(repos.Items.Count==1&&http.Searches==1,"Gufo family filter with local re-evaluation");
        Get<ComboBox>("kind").SelectedIndex=0;
        Get<ComboBox>("tag").SelectedIndex=1;Idle();Require(repos.Items.Count==1,"author labels");
        Get<ComboBox>("tag").SelectedIndex=0;Idle();
        Click(Get<Button>("nextPage"));Idle();
        Require(repos.Items.Count==1&&http.Searches==2&&!Get<Button>("nextPage").IsEnabled,"cursor navigation");
        Click(Get<Button>("previousPage"));Idle();
        Require(repos.Items.Count==3&&http.Searches==2,"return to cached previous page");
        http.Offline=true;Click(Get<Button>("refreshPage"));Idle();
        Require(repos.Items.Count==3&&Get<int>("failedPage")==0,"retain rows after failed refresh");
        http.Offline=false;Click(Get<Button>("refreshPage"));Idle();
        Require(repos.Items.Count==3&&Get<int>("failedPage")==-1,"retry refresh");
        int prior=http.Searches,priorFiles=http.Manifests;
        Click(Find("刷新列表"));Idle();
        Require(http.Searches==prior+1&&http.Manifests==priorFiles+1,"online header refresh reloads remote list and file metadata");
        Get<TextBox>("query").Text="secret-query";
        http.Block=true;Click(Get<Button>("searchButton"));
        Require(Read("lookup")!=null,"cancel action becomes available");
        Click(Get<Button>("searchButton"));Idle();http.Block=false;
        Require(Get<int>("failedPage")==0&&Get<Button>("searchButton").Content as string=="搜索","cancel search");
        Click(Find("重试"));Idle();
        Require(repos.Items.Count==3,"retry search after cancellation");
        http.FailManifest=true;Click(Get<Button>("refreshPage"));Idle();
        http.FailManifest=false;Click(Find("重试"));Idle();
        Require(Find("收藏").IsEnabled,"retry manifest after failure");
        Click(Find("收藏"));Click(Find("已收藏"));
        Click(Find("保存筛选"));Require(Get<int>("tab")==2,"save and reopen query");
        Click(Find("应用筛选"));Idle();
        Require(Get<int>("tab")==1&&Get<TextBox>("query").Text=="secret-query","apply query");
        var download=Children<Button>(holder).First(x=>x.Content is string t&&t.StartsWith("下载  "));
        http.BlockDownload=true;
        Click(download);Wait(()=>http.Downloads==1);
        holder.Child=library.Downloads;
        Click(Find("暂停"));Wait(()=>library.ActiveDownloads==0);
        Click(Find("继续"));Wait(()=>http.Downloads==2);
        Click(Find("全部暂停"));Wait(()=>library.ActiveDownloads==0);
        http.BlockDownload=false;
        Click(Find("全部继续"));Wait(()=>library.ActiveDownloads==0);
        Require(http.Downloads==3&&Directory.EnumerateFiles(folder,"*.gguf",SearchOption.AllDirectories).Any(),"download buttons, pause, resume and verify");
        holder.Child=library.View;
        void Scan(string[] roots)
        {
            library.SetRoots(roots);
            var scan=library.ScanAsync(roots,default);Wait(()=>scan.IsCompleted);scan.GetAwaiter().GetResult();
        }
        Scan([folder]);Toggle("hide");Require(repos.Items.Count==2,"hide completed repository");
        Scan([]);Require(repos.Items.Count==3,"download history alone does not mark removed models as installed");
        Scan([folder]);Toggle("hide");
        ModelPack? selection=null;library.SelectPack+=p=>selection=p;
        foreach(string kind in new[]{"Basalt","Strata","llama.cpp","Gufo"})
        {
            library.ShowEngine(kind);
            Require(Get<ListBox>("packRows").Items.Count==(kind is "Gufo" or "llama.cpp"?1:0),kind+" direct tab");
        }
        Click(Find("应用并配置"));Require(selection?.Kind=="llama.cpp"&&library.PreferredEngine=="Gufo","Gufo retains GGUF identity");
        Click(Find("收藏模型"));Click(Find("取消收藏"));
        var row=Get<ListBox>("packRows").ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        var menu=(MenuItem)row!.ContextMenu!.Items[0];
        selection=null;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(selection!=null,"local model context menu and favorite toggles");
        bool rescanned=false;library.Rescan+=()=>rescanned=true;Click(Find("重新扫描"));
        Require(rescanned,"rescan button");
        holder.Child=library.Downloads;Layout();
        Click(Find("应用"));Click(Find("清除已完成"));
        bool opened=false;library.GoSearch+=()=>opened=true;Click(Find("去在线搜索"));
        Require(opened&&Get<int>("tab")==1,"completed queue actions and return to search");
        holder.Child=library.View;
        Toggle("hide");Require(repos.Items.Count==2,"hide installed repo after clearing queue");Toggle("hide");
        Wait(()=>File.Exists(cachePath));
        Require(!File.ReadAllText(cachePath).Contains("secret-query"),"only public popular cache persisted");
        var cachedHttp=new HubFixture{Offline=true};
        using var cached=new LibraryController(folder,new HubClient(cachedHttp));
        cached.ShowSearch();Wait(()=>Read("lookup",cached)==null);
        Require(cachedHttp.Searches==0&&((ListBox)Read("repoList",cached)!).Items.Count==3,"offline startup with recent cache");
        var stale=JsonSerializer.Deserialize<HubPage>(File.ReadAllText(cachePath))! with{FetchedAt=DateTimeOffset.UtcNow.AddDays(-1)};
        File.WriteAllText(cachePath,JsonSerializer.Serialize(stale));
        var staleHttp=new HubFixture{Offline=true};
        using var staleLibrary=new LibraryController(folder,new HubClient(staleHttp));
        staleLibrary.ShowSearch();Wait(()=>Read("lookup",staleLibrary)==null);
        Require(staleHttp.Searches==1&&((ListBox)Read("repoList",staleLibrary)!).Items.Count==3,"stale offline fallback");
        var blocked=new HttpResponseMessage(HttpStatusCode.OK);
        blocked.Headers.TryAddWithoutValidation("Link","<https://huggingface.co.example.invalid/api/models?cursor=test>; rel=\"next\"");
        Require(HubClient.NextCursor(blocked)==null,"never follow third party pagination links");
    }
}
