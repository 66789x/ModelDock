#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
using System.Collections.Generic;

namespace ModelDock;
public partial class Shell
{
    async Task VerifyPortable(string log,Func<FrameworkElement,string,Task> shot)
    {
        void Check(bool success,string name)
        {
            if(!success)throw new Exception(name+" "+error);
            File.AppendAllText(log,"PASS "+name+"\n");
        }
        static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T t)yield return t;
                foreach(var nested in All<T>(child))yield return nested;
            }
        }
        void Click(string label)
        {
            Page.UpdateLayout();
            All<Button>(Page).First(b=>b.IsEnabled&&(b.Content as string==label||AutomationProperties.GetName(b)==label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Check(models.Count==0&&detected.Count==0&&draft==null&&active==null&&settings.Last==null&&
            Engines.SelectedItem==null&&Models.SelectedItem==null&&settings.Profiles.Count==0,"clean first launch");
        Check(settings.Roots.SequenceEqual([DefaultFolders.Models])&&settings.EngineRoot==DefaultFolders.Engines&&
            library.DownloadFolder==DefaultFolders.Models&&new[]{Store.Data,Store.Logs,Store.Temp,DefaultFolders.Models,DefaultFolders.Engines,
            Path.Combine(Store.Data,"用量"),Path.Combine(Store.Data,"性能记录"),Path.Combine(Store.Data,"模型库")}.All(Directory.Exists),
            "portable folders ready before use");
        Check(!Directory.EnumerateFileSystemEntries(Store.Temp).Any(),"no runtime cache on first launch");
        Check(Profiles.Items.Count==2&&Profiles.SelectedIndex==0&&Models.SelectedIndex==-1,"context presets available before choosing a model");
        await shot(Frame,"首次运行");
        var desktop=Directory.CreateDirectory(Path.Combine(Store.Root,"测试桌面")).FullName;
        var exe=Path.Combine(Store.Root,"ModelDock.exe");
        File.Copy(Environment.ProcessPath!,exe);
        Check(PortableSetup.CreateShortcut(settings,desktop,exe)&&!PortableSetup.CreateShortcut(settings,desktop,exe),
            "desktop link created only once");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        var link=Path.Combine(desktop,"ModelDock.lnk");
        dynamic shortcut=shell.CreateShortcut(link);
        Check(string.Equals((string)shortcut.TargetPath,exe,StringComparison.OrdinalIgnoreCase)&&
            string.Equals((string)shortcut.WorkingDirectory,Store.Root,StringComparison.OrdinalIgnoreCase),
            "desktop shortcut points to this copy");
        File.Move(link,link+".removed");
        Check(!PortableSetup.CreateShortcut(settings,desktop,exe)&&!File.Exists(link),"respect manually removed link");
        File.Move(link+".removed",link);
        Check(PortableSetup.CreateShortcut(settings,desktop,Environment.ProcessPath!)&&File.Exists(Path.Combine(desktop,"ModelDock (2).lnk"))
            &&string.Equals((string)shell.CreateShortcut(link).TargetPath,exe,StringComparison.OrdinalIgnoreCase),"keep unrelated existing shortcut");

        string Put(string relative,bool executable=false)
        {
            var file=Path.Combine(Store.Root,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if(executable)File.Copy(exe,file);
            else File.WriteAllText(file,"fixture");
            return file;
        }
        Put(@"缓存\本机\another\other.bin");
        Check(Store.CacheSize(Store.Temp)==0,"cache excludes other computers");
        var cacheItem=Put(@"缓存\Gufo\demo.bin");
        Check(Store.CacheSize(Store.Temp)==new FileInfo(cacheItem).Length,"cache counts actual files under this computer");
        settingTab=0;Navigate(7);await shot(Frame,"设置-缓存");Navigate(0);
        var orphan=Put(@"models\mmproj-BF16.gguf");
        File.WriteAllBytes(orphan,"GGUF0000"u8.ToArray());
        var missing=Put(@"models\Incomplete-00001-of-00002.gguf");
        File.WriteAllBytes(missing,"GGUF0000"u8.ToArray());
        var empty=ModelIndex.Scan(settings.Roots,new(),default);
        Check(empty.Packs.Length==0&&empty.Size==0&&empty.Files==0,"unmatched attachments and missing shards are not installed bytes");
        var model=Put(@"models\demo\renamed-Q4.gguf");
        using(var file=new BinaryWriter(File.Create(model)))
        {
            file.Write("GGUF"u8);file.Write(3);file.Write(0L);file.Write(2L);
            void Text(string value){file.Write((long)value.Length);file.Write(System.Text.Encoding.ASCII.GetBytes(value));}
            Text("general.name");file.Write(8);Text("Qwen4-35B-A3B");
            Text("llama.context_length");file.Write(4);file.Write(262144);
        }
        var llama=Put(@"engines\llama.cpp\b1234-cpu\llama-server.exe",true);
        var bad=Put(@"engines\Basalt\basalt-v1.2.3\bin\basalt.exe",true);
        Put(@"engines\Strata\strata-q4-lite.exe");
        await Refresh();
        Check(models.Count==1&&detected.Count==3&&engines.Count==1&&draft==null&&Models.SelectedIndex==-1&&
            Engines.Items.Count==3,"discovery does not auto-apply a version");
        var release=new StableRelease("Basalt","1.2.3","",["basalt-v1.2.3-windows-x64.zip"]);
        var broken=detected.Single(e=>e.Path==bad);
        Check(broken.Issue!=null&&Available(release,[broken])=="组件不完整"&&Available(release,[])=="可安装"&&
            Available(release,[broken with{Shared=true,Issue=null}])=="共享目录已发现"&&DefaultFolders.IsShared(@"\\server\apps"),
            "shared or incomplete engines never count as a local current installation");
        Check(GufoModels.Supports(models.Single()),"GGUF metadata identifies a renamed GUFO model");
        Models.SelectedIndex=0;
        Check(draft?.Engine.Path==llama&&draft.ContextK==128&&Profiles.SelectedIndex==0&&StartText.Text=="开始运行",
            "select model and 128K default");
        CheckContextProfiles(draft!);
        Check(draft?.ContextK==128,"128K / 256K preserve other fields and user profiles");
        Profiles.SelectedIndex=1;
        var gufo=Put(@"engines\Gufo\v0.43.0\gufo.exe",true);
        await Refresh();
        ComboBoxItem GufoItem()=>Engines.Items.Cast<ComboBoxItem>().Single(i=>i.Tag is EngineInfo {Kind:"Gufo"});
        Check(!GufoItem().IsEnabled&&GufoItem().Content.ToString()!.Contains("组件不完整"),"GUFO visible with missing components");
        foreach(string file in new[]{@"amdhip64.dll","rocblas.dll","hipblas.dll",@"hipblaslt\library\gfx1151\demo.hsaco",@"rocblas\library\gfx1151\demo.hsaco"})
            Put(Path.Combine(@"engines\Gufo\v0.43.0",file));
        var first=Refresh();
        await Refresh();
        Check(first.IsCompleted&&draft?.Engine.Path==llama&&draft.ContextK==256&&
            detected.Single(e=>e.Path==gufo).Issue==null&&GufoItem().IsEnabled==(gufoHardwareIssue==null),
            "fresh install refreshes engine list without replacing the active selection");
        File.AppendAllText(log,"Actual hardware check "+(gufoHardwareIssue??"supported")+"\n");
        // Simulate the compatible device in the UI only. Never start a fixture executable.
        gufoHardwareIssue=null;
        engines=detected.Where(e=>e.Issue==null).ToArray();
        changing=true;BindEngines(draft!.Model,draft.Engine);changing=false;
        Engines.SelectedItem=GufoItem();
        Check(draft?.Engine.Path==gufo&&draft.ContextK==256&&draft.KV=="auto"&&draft.Gpu==0&&!draft.Fit&&Start.IsEnabled&&StartText.Text=="开始运行"
            &&active==null,"simulation: GUFO selectable for compatible GGUF + Strix Halo, start action ready");
        Profiles.SelectedIndex=1;
        var chosen=draft!;
        var actual=info;
        var memory=new Hardware.Info("AMD Radeon 8060S Graphics","模拟","Ryzen AI MAX+ 395",48,6,48,13,40,0,true,null,null,null,null,64,96,24,2);
        Check(memory.SeparateVram==48&&(memory with{Vram=0}).SeparateVram==0&&(memory with{InstalledRam=48}).SeparateVram==0,
            "UMA budget counts reserved GPU memory once and excludes dynamic sharing");
        UpdateDeviceMeters(memory with{Vused=null,SharedUsed=null});
        Check(VramLabel.Text=="— / 48 GiB","capacity still visible without GPU utilization counters");
        info=memory;UpdateDeviceMeters(memory);
        Check(InstalledRamLabel.Text.Contains("96")&&VramLabel.Text.Contains("48")&&RamLabel.Text.Contains("48"),
            "simulation: installed 96, OS 48, reserved GPU 48");
        await shot(Frame,"GUFO-常用方案");
        info=memory;UpdateDeviceMeters(memory);Navigate(5);Page.UpdateLayout();
        Check(All<TextBlock>(Page).Any(t=>t.Text.Contains("物理安装  96 GiB"))&&All<TextBlock>(Page).Any(t=>t.Text=="2 GiB  /  24 GiB"),
            "hardware page separates dynamic shared quota from reserved memory");
        await shot(Frame,"硬件-共享内存");
        Check(info==memory&&All<TextBlock>(Page).Any(t=>t.Text.Contains("物理安装  96 GiB")),
            "simulated hardware display remains isolated from real sensor readings");
        info=actual;if(actual!=null)UpdateDeviceMeters(actual);
        online["Basalt"]=release;checkedAt["Basalt"]=DateTime.Now;
        engineTab="Basalt";Navigate(2);await shot(Frame,"引擎-缺组件");
        Check(!engineActions[broken].IsEnabled&&cardStatus["Basalt"].Text=="组件不完整","incomplete engine cannot be applied");
        var cpu="llama-b1234-bin-win-cpu-x64.zip";
        var vulkan="llama-b1234-bin-win-vulkan-x64.zip";
        online["llama.cpp"]=new("llama.cpp","b1234","",[cpu,vulkan]){BuildVersion="b1234",DownloadSizes=new Dictionary<string,long>{{cpu,540L*1048576}}};
        checkedAt["llama.cpp"]=DateTime.Now;
        engineTab="llama.cpp";Navigate(2);await shot(Frame,"引擎-本机检测");
        var assets=All<ComboBox>(Page).Single(x=>x.Items.Contains(cpu));
        assets.SelectedItem=cpu;
        Check(All<TextBlock>(Page).Any(t=>t.Text=="已是最新版")&&All<TextBlock>(Page).Any(t=>t.Text.StartsWith("下载约 540")),
            "matching backend and download label");
        assets.SelectedItem=vulkan;Page.UpdateLayout();
        Check(All<TextBlock>(Page).Any(t=>t.Text=="可安装")&&!All<TextBlock>(Page).Any(t=>t.Text=="已是最新版"),
            "changing backend updates release comparison");
        settings.Profiles["personal"]=chosen;settings.Favorites.Add("personal");
        settings.Voice=settings.Voice with{Executable=exe,Weights=model};
        Store.Save(settings);
        var config=Path.Combine(Store.Data,"设置.json");
        var json=File.ReadAllText(config);
        Check(!json.Contains(Path.GetPathRoot(Store.Root)![..2])&&Store.Load().Profiles["personal"].Model.Path==model,
            "saved model, engine, voice and profile use portable paths");
        var originalRoot=Store.Root;
        saveTimer.Stop();
        try
        {
            Store.Root=Path.Combine(originalRoot,"换目录");
            Store.Initialize();
            File.WriteAllText(Path.Combine(Store.Data,"设置.json"),json);
            var moved=Store.Load();
            Check(moved.Profiles["personal"].Model.Path==Path.Combine(DefaultFolders.Models,"demo",Path.GetFileName(model))
                &&moved.Last?.Engine.Path==Path.Combine(DefaultFolders.Engines,@"Gufo\v0.43.0\gufo.exe")
                &&moved.Voice.Executable==Path.Combine(Store.Root,"ModelDock.exe"),"relocated copy resolves internal paths");
            var ownerDir=Store.Data;
            File.WriteAllText(Path.Combine(ownerDir,".本机"),"other");
            Store.Initialize();
            var fresh=Store.Load();
            Check(Store.Data!=ownerDir&&fresh.Profiles.Count==0&&fresh.Last==null&&fresh.Roots.SequenceEqual([DefaultFolders.Models])
                &&File.ReadAllText(Path.Combine(ownerDir,"设置.json"))==json&&Store.Temp!=Path.Combine(Store.Root,"缓存"),
                "simulated foreign computer isolates old data and cache without deleting files");
            var custom=Path.Combine(Store.Root,"离线移动盘");
            var drives=DriveInfo.GetDrives().Select(d=>d.Name);
            var unused=Enumerable.Range('D',23).Select(c=>$"{(char)c}:\\").Except(drives,StringComparer.OrdinalIgnoreCase).Last();
            var legacy=new Settings{Roots=[Path.Combine(unused,"AI","models"),custom],EngineRoot=Path.Combine(unused,"AI","大模型推理引擎")};
            File.WriteAllText(Path.Combine(Store.Data,"设置.json"),JsonSerializer.Serialize(legacy));
            var migrated=Store.Load();
            Check(migrated.Roots.SequenceEqual([DefaultFolders.Models,custom])&&migrated.EngineRoot==DefaultFolders.Engines,
                "unavailable 1.6 defaults replaced while custom offline paths remain editable");
        }
        finally{Store.Root=originalRoot;Store.Initialize();Store.Load();}
        settingTab=1;Navigate(7);await shot(Frame,"设置-位置");
        Click("移除");await refreshTask;
        Check(Store.Load().Roots.Length==0&&models.Count==0&&draft==null&&Models.SelectedItem==null&&File.Exists(model)&&
            settings.Profiles.ContainsKey("personal"),"removing last scan folder persists and clears stale selection, leaving files and saved profiles");
        library.AddRoots([DefaultFolders.Models]);await refreshTask;
        Navigate(1);await shot(Frame,"仓库-位置");
        Click("重新扫描");await refreshTask;
        Check(models.Count==1&&Store.Load().Roots.Length==1,"adding back a location and refreshing updates the run page");
        File.AppendAllText(log,"OK\n");
    }
}
#endif
