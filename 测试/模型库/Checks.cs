using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Security.Cryptography;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Collections;
using ModelDock;

partial class Checks
{
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string dest,string src,IntPtr unused);
    class BlockUntilCancelled:HttpMessageHandler
    {
        public volatile bool Started;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Started=true;
            await Task.Delay(Timeout.Infinite,token);
            throw new InvalidOperationException();
        }
    }
    class ForeignTarget:HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            var response=new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location=new Uri("https://huggingface.co.example.invalid/file");
            return Task.FromResult(response);
        }
    }
    static void Require(bool value,string item)
    {
        if(!value)throw new Exception("FAILED: "+item);
        Console.WriteLine("PASS "+item);
    }
    class Partial:HttpMessageHandler
    {
        internal byte[] Bytes="GGUF\u0003\0\0\0sample"u8.ToArray();
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.Headers.Authorization!=null)throw new Exception("unexpected auth");
            Calls++;
            int start=(int)(request.Headers.Range?.Ranges.Single().From??0);
            var response=new HttpResponseMessage(start==0?HttpStatusCode.OK:HttpStatusCode.PartialContent);
            response.Content=new ByteArrayContent(Calls==1?Bytes[..5]:Bytes[start..]);
            if(Calls==1)response.Content.Headers.ContentLength=Bytes.Length;
            if(start!=0)response.Content.Headers.ContentRange=new ContentRangeHeaderValue(start,Bytes.Length-1,Bytes.Length);
            return Task.FromResult(response);
        }
    }
    [STAThread]
    static void Main(string[] args)
    {
        var cache=new Dictionary<string,ModelIndex.Header>();
        var roots=new[]{FixtureFolder};
        Directory.CreateDirectory(FixtureFolder);
        File.WriteAllBytes(Path.Combine(FixtureFolder,"Example-1B-Q4_K_M.gguf"),new Partial().Bytes);
        var scan=ModelIndex.Scan(roots,cache,default);
        Require(scan.Packs.Length==1,"scan isolated GGUF fixture");
        Console.WriteLine($"{scan.Paths} paths, {scan.Files} files, {scan.Packs.Length} models, {scan.Size/1073741824d:0.00} GiB");
        var pack=scan.Packs.Single();
        var one=ModelIndex.Scan([pack.Model.Path],new(),default);
        Require(one.Packs.Single().Model==pack.Model,"import one weight by filename");
        var scan2=ModelIndex.Scan(roots,cache,default);
        Require(scan2.Size==scan.Size&&scan.Packs.Select(x=>x.Model).SequenceEqual(scan2.Packs.Select(x=>x.Model)),"cache + stable order");
        Backend(args.FirstOrDefault()=="True").GetAwaiter().GetResult();
        Layout(args.FirstOrDefault()=="True");
    }
    static readonly string FixtureFolder = Path.Combine(Path.GetTempPath(),"models-"+Guid.NewGuid().ToString("N"));
    static void Layout(bool network)
    {
        var app=new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/LibraryTests;component/Theme.xaml",UriKind.Relative)});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        string folder=Path.Combine(Path.GetTempPath(),"预览");
        using var library=new LibraryController(folder);
        void Flush()
        {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);
        }
        void Await(Task task){while(!task.IsCompleted){Flush();Thread.Sleep(5);}task.GetAwaiter().GetResult();}
        BrowseChecks(Flush);
        LocationChecks(Await);
        var holder=new Border{Child=library.View,Background=new SolidColorBrush(Color.FromRgb(248,250,251)),UseLayoutRounding=true};
        library.SetDevice("NVIDIA GeForce RTX 5070 Ti",64,16);
        holder.SetValue(TextElement.FontFamilyProperty,app.FindResource("UI"));
        holder.SetValue(TextElement.FontSizeProperty,14d);
        void Draw(string name,int w=1166,int h=821)
        {
            for(int i=0;i<3;i++){holder.Measure(new Size(w,h));holder.Arrange(new Rect(0,0,w,h));holder.UpdateLayout();Flush();}
            var image=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);image.Render(holder);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(folder,name+".png"));encoder.Save(stream);
        }
        object Field(string name)=>typeof(LibraryController).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(library)!;
        string[] roots=[FixtureFolder,Path.Combine(FixtureFolder,"已断开的移动硬盘")];
        library.SetRoots(roots);
        Await(library.ScanAsync(roots,default));
        var rows=(ListBox)Field("packRows");
        if(rows.SelectedItem is ModelIndex.PackInfo item)
            library.SetPlan(null,new(item.Model,new(item.Model.Kind,"fixture","")));
        library.SetDownloadFolder(folder);
        Require(library.DownloadFolder==folder,"per-library custom download path");
        library.SetDownloadFolder("");
        Draw("初始");
        if(rows.Items.Count>=3)rows.SelectedIndex=2;
        Draw("模型库");Draw("小屏",935,640);
        var tab=typeof(LibraryController).GetMethod("ShowTab",BindingFlags.Instance|BindingFlags.NonPublic)!;
        tab.Invoke(library,[2]);Draw("收藏");
        library.ShowEngine("Gufo");Draw("Gufo");
        library.ShowEngine("");
        if(network)
        {
            library.ShowSearch();
            int spins=0;
            while((Field("lookup")!=null||Field("manifestLookup")!=null)&&spins++<7500){Flush();Thread.Sleep(10);}
            Require(((ListBox)Field("repoList")).Items.Count>0,"automatic popular models on first online visit");
            var previous=Field("popular");
            ((Button)((Border)Field("scanButton")).Child).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            spins=0;
            while((Field("lookup")!=null||Field("manifestLookup")!=null)&&spins++<7500){Flush();Thread.Sleep(10);}
            Require(Field("popular") is HubPage fresh&&fresh.Rows.Length>0&&!ReferenceEquals(previous,fresh)
                &&((ListBox)Field("repoList")).Items.Count>0,"online refresh button retrieves new public results");
            Draw("搜索初始");Draw("小屏热门",935,640);
            ((TextBox)Field("query")).Text="Qwen4-35B-A3B";
            Await((Task)typeof(LibraryController).GetMethod("SearchAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(library,null)!);
            var repos=(ListBox)Field("repoList");
            if(repos.Items.Count>=2)repos.SelectedIndex=1;
            int k=0;
            while(Field("manifestLookup")!=null&&k++<4000){Flush();Thread.Sleep(10);}
            Draw("在线搜索");Draw("小屏搜索",935,640);
        }
        holder.Child=library.Downloads;Draw("下载");
        var uiQueue=(IList)Field("queue");
        var jobType=uiQueue.GetType().GetGenericArguments()[0];
        var job=Activator.CreateInstance(jobType)!;
        var demo=new DownloadSpec("local/Example",new string('b',40),[new HubFile("Example-Q4_K_M.gguf",32000000000,new string('a',64),null)],folder);
        jobType.GetProperty("Spec")!.SetValue(job,demo);
        jobType.GetProperty("Bytes")!.SetValue(job,12967812345L);
        uiQueue.Add(job);
        typeof(LibraryController).GetMethod("DrawTasks",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(library,null);
        Draw("下载进度");
        uiQueue.Remove(job);
        library.Dispose();
        string temp=Path.Combine(Path.GetTempPath(),"queue-"+Guid.NewGuid().ToString("N"));
        var fake=new Partial{Calls=1};
        var model=new HubFile("test.gguf",fake.Bytes.Length,Convert.ToHexString(SHA256.HashData(fake.Bytes)),null);
        var spec=new DownloadSpec("local/tiny",new string('a',40),new[]{model},temp);
        var slow=new BlockUntilCancelled();
        using(var paused=new LibraryController(temp,new HubClient(slow)))
        {
            var enqueue=typeof(LibraryController).GetMethod("Enqueue",BindingFlags.NonPublic|BindingFlags.Instance)!;
            enqueue.Invoke(paused,new object[]{spec,false});
            for(int i=0;i<500&&!slow.Started;i++){Flush();Thread.Sleep(5);}
            Require(paused.ActiveDownloads==1&&slow.Started,"queue started");
            paused.Dispose();
            for(int i=0;i<500&&paused.ActiveDownloads>0;i++){Flush();Thread.Sleep(5);}
            Require(paused.ActiveDownloads==0&&!Directory.Exists(spec.Destination),"cancel on disposal");
        }
        using(var retry=new LibraryController(temp,new HubClient(fake)))
        {
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var tasks=(IList)typeof(LibraryController).GetField("queue",flags)!.GetValue(retry)!;
            Require(tasks.Count==1&&retry.ActiveDownloads==0,"queue persisted and restored paused");
            typeof(LibraryController).GetMethod("Enqueue",flags)!.Invoke(retry,new object[]{spec,false});
            for(int i=0;i<500&&retry.ActiveDownloads>0;i++){Flush();Thread.Sleep(5);}
            Require(retry.ActiveDownloads==0&&Directory.Exists(spec.Destination),"resume restored download");
        }
        app.Shutdown();
        Console.WriteLine("Layout rendered "+folder);
    }
    private static async Task Backend(bool network)
    {
        var root=Path.Combine(Path.GetTempPath(),"download-"+Guid.NewGuid().ToString("N"));
        var handler=new Partial();
        using var http=new HubClient(handler);
        var item=new HubFile("Tiny-Q4_K_M.gguf",handler.Bytes.Length,Convert.ToHexString(SHA256.HashData(handler.Bytes)),null);
        var spec=new DownloadSpec("local/tiny",new string('a',40),new[]{item},root);
        var ud=Path.Combine(root,"package","UD-Q4_K_XL");
        Directory.CreateDirectory(ud);
        string gguf="Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf";
        foreach(string shard in ModelIndex.ShardNames(gguf))File.WriteAllBytes(Path.Combine(ud,shard),handler.Bytes);
        foreach(string attachment in new[]{"mmproj-BF16.gguf","mmproj-F16.gguf","Qwen4-35B-A3B-DFlash2-Q4_K_M.gguf","dspark-weights.gguf","mtp-Qwen4.gguf","dflash-Qwen4.gguf"})
            File.WriteAllBytes(Path.Combine(root,"package",attachment),handler.Bytes);
        var collected=ModelIndex.Scan([Path.Combine(root,"package")],new(),default);
        var one=ModelIndex.Scan([Path.Combine(ud,gguf)],new(),default);
        Require(collected.Packs.Length==1&&collected.Packs[0].Model.Vision?.EndsWith("mmproj-BF16.gguf")==true&&
            collected.Packs[0].Files.Length==3&&one.Packs.Single().Model==collected.Packs[0].Model&&
            ModelIndex.Quantization(gguf)=="Q4_K_XL","Gufo split weights, parent projector and auxiliary exclusions");
        bool rejected=false;
        try{(spec with{Files=new[]{item with{Name="../test.gguf"}}}).Validate();}catch(InvalidDataException){rejected=true;}
        Require(rejected,"reject traversal");
        rejected=false;
        try{(spec with{Files=[item with{RemoteName="../test.gguf"}]}).Validate();}catch(InvalidDataException){rejected=true;}
        Require(rejected,"reject unapproved remote filename mapping");
        Require(!DownloadSpec.LocalRoot("//server/share")&&!DownloadSpec.LocalRoot(@"\\server\share")&&
            !DownloadSpec.LocalRoot(@"C:\models:stream")&&!DownloadSpec.LocalRoot("relative")&&DownloadSpec.LocalRoot(root),"local download roots only");
        foreach(string bad in new[]{"NUL.gguf","nested\\..\\escape.gguf","../model.gguf","s.gguf:stream.gguf","/absolute.gguf","test.exe"})
        {
            rejected=false;
            try{(spec with{Files=new[]{item with{Name=bad}}}).Validate();}catch(InvalidDataException){rejected=true;}
            Require(rejected,"reject "+bad);
        }
        var redirects=new ForeignTarget();
        using(var redirected=new HubClient(redirects))
        {
            rejected=false;
            try{(await redirected.GetAsync(new Uri("https://huggingface.co/model"),0,false,default)).Dispose();}
            catch(IOException){rejected=true;}
            Require(rejected&&redirects.Calls==1,"block untrusted redirect");
        }
        var linked=spec with{Files=new[]{item with{Name="existing.gguf"}}};
        Directory.CreateDirectory(linked.Staging);
        string existing=Path.Combine(root,"source.txt");
        File.WriteAllText(existing,"must remain untouched");
        Require(CreateHardLink(Path.Combine(linked.Staging,"existing.gguf"),existing,IntPtr.Zero),"setup hardlink");
        rejected=false;
        try{await PackageDownload.RunAsync(linked,http,_=>{},default);}catch(IOException){rejected=true;}
        Require(rejected&&File.ReadAllText(existing)=="must remain untouched"&&handler.Calls==0,"hardlink left untouched");
        try{await PackageDownload.RunAsync(spec,http,_=>{},default);}catch(IOException){}
        Require(!Directory.Exists(spec.Destination)&&File.ReadAllBytes(Path.Combine(spec.Staging,item.Name)).Length==5,"interrupted, no publication");
        await PackageDownload.RunAsync(spec,http,_=>{},default);
        Require(handler.Calls==2&&File.ReadAllBytes(Path.Combine(spec.Destination,item.Name)).SequenceEqual(handler.Bytes),"resume, verify, atomic publish");
        rejected=false;
        try{await PackageDownload.RunAsync(spec,http,_=>{},default);}catch(IOException){rejected=true;}
        Require(rejected&&handler.Calls==2,"no overwrite");
        var broken=spec with {Files=new[]{item with{Name="bad.gguf",Sha256=new string('0',64)}}};
        rejected=false;
        try{await PackageDownload.RunAsync(broken,http,_=>{},default);}catch(InvalidDataException){rejected=true;}
        Require(rejected&&!Directory.Exists(broken.Destination),"bad checksum blocked");
        if(!network)return;
        using var hub=new HubClient();
        var popular=await hub.SearchPageAsync("","trendingScore",null,default);
        Require(popular.Rows.Length>0&&popular.Cursor!=null,"public trending cursor");
        var pageTwo=await hub.SearchPageAsync("","trendingScore",popular.Cursor,default);
        Require(pageTwo.Rows.Length>0&&pageTwo.Rows[0].Id!=popular.Rows[0].Id,"public pagination");
        var gufo=await hub.FetchAsync("unsloth/Qwen4-35B-A3B-GGUF",default);
        var first=gufo.Choices.First(x=>x.Name.StartsWith("UD-Q4_K_XL/"));
        Require(gufo.Bundle(first).Length>=2&&gufo.Choices.All(x=>!x.Name.StartsWith("MTP/")),"real Gufo GGUF group without drafter weights");
        var gsq=await hub.FetchAsync(HubManifest.SharedTableRepo,default);
        foreach(var table in gsq.SharedTables)
        {
            var parts=gsq.Bundle(gsq.Choices[0],table);
            var download=new DownloadSpec(gsq.Repo.Id,gsq.Revision,parts,root);download.Validate();
            Require(parts[1].RemoteName==table.Name&&parts[1].Name.EndsWith("-00002-of-00002.gguf"),"public shared embedding manifest");
        }
        var results=await hub.SearchAsync("Qwen4-35B-A3B","trendingScore",default);
        Require(results.Any(x=>x.Engine=="Basalt")&&results.Any(x=>x.Engine=="Strata"),"live public search + format detection");
        var pack=await hub.FetchAsync("SC117/Qwen4-35B-A3B-abliterated-Strata",default);
        var files=pack.Bundle(pack.Choices.First(x=>x.Name.Contains("Balanced-abliterated")));
        Require(files.Length>=5&&files.All(x=>x.HasDigest),"real immutable package metadata + checksums");
        Require(files.Any(f=>ModelIndex.PleFile(f.Name)&&f.Name.EndsWith(".gguf"))&&files.Any(f=>ModelIndex.VisionFile(f.Name))&&files.Any(f=>ModelIndex.MtpFile(f.Name)),"Strata PLE GGUF plus Vision and MTP");
        var meta=files.Single(x=>x.Name=="tokenizer/tokenizer_config.json");
        Require(meta.Size<100000,"bounded public metadata sample");
        var sample=spec with{Id=pack.Repo.Id,Revision=pack.Revision,Files=new[]{meta}};
        await PackageDownload.RunAsync(sample,hub,_=>{},default);
        Require(File.Exists(Path.Combine(sample.Destination,meta.Name)),"public metadata and Git SHA-1");
        var tokenizer=files.Single(x=>x.Name=="tokenizer/tokenizer.json");
        using var suffix=await hub.GetAsync(HubClient.FileUrl(pack.Repo.Id,pack.Revision,tokenizer.Name),tokenizer.Size-64,false,default);
        Require(suffix.StatusCode==HttpStatusCode.PartialContent&&suffix.Content.Headers.ContentRange?.From==tokenizer.Size-64&&suffix.Content.Headers.ContentLength==64,"public LFS tokenizer suffix range (64 bytes)");
    }
}
