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
        File.Delete(link);
        Check(PortableSetup.CreateShortcut(settings,desktop,exe)&&File.Exists(link)
            &&!PortableSetup.CreateShortcut(settings,desktop,exe),"restore missing desktop link even when the location was recorded");
        var second=Path.Combine(desktop,"ModelDock (2).lnk");
        var other=new Settings();
        Check(PortableSetup.CreateShortcut(other,desktop,Environment.ProcessPath!)&&File.Exists(second)
            &&string.Equals((string)shell.CreateShortcut(link).TargetPath,exe,StringComparison.OrdinalIgnoreCase),"keep unrelated existing shortcut");
        File.Move(link,link+".removed");
        Check(!PortableSetup.CreateShortcut(other,desktop,Environment.ProcessPath!)&&!File.Exists(link)
            &&Directory.GetFiles(desktop,"*.lnk").Length==1,"reuse numbered shortcut after an earlier name becomes available");
        File.Move(link+".removed",link);
        dynamic special=shell.CreateShortcut(link);
        special.Arguments="--library";special.Save();
        Check(PortableSetup.CreateShortcut(settings,desktop,exe)&&File.Exists(Path.Combine(desktop,"ModelDock (3).lnk"))
            &&!PortableSetup.CreateShortcut(settings,desktop,exe)&&(string)shell.CreateShortcut(link).Arguments=="--library"
            &&Directory.GetFiles(desktop,"*.lnk").Length==3,"keep a custom launcher with arguments and avoid duplicate links");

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
        VerifyCcSwitch.Check();
        Check(true,"CC Switch read-only exact match, units, decimal windows, duplicate and invalid entries");
        VerifyCapabilities.Check(Store.Root,exe,Check);
        await VerifyBudgets(draft!,Check,shot);
        VerifyProgress.Check();
        Check(true,"engine loading progress and stage handling");
        await VerifySpeedChart(Check,shot);
        await VerifyLoadingLayout(draft!,Check,shot);
        CheckContextProfiles(draft!);
        Check(draft?.ContextK==128,"128K / 256K preserve other fields and user profiles");
        async Task ProfileActionsCheck(RunPlan original)
        {
            void Press(Button button)
            {
                if(!button.IsEnabled||!button.IsVisible)throw new Exception("Unavailable button "+button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Page.UpdateLayout();
            }
            Page.UpdateLayout();
            Check(!DeletePreset.IsVisible&&!UpdatePreset.IsVisible&&ProfileActionLabel.Text=="添加",
                "built-in profiles cannot be deleted or overwritten");
            Press(Star);
            var name=settings.Selected!;
            Check(DeletePreset.IsVisible&&ProfileActionLabel.Text=="修改","selected personal plan exposes modify and delete");
            Press(RenamePreset);
            Check(ProfileNameBox.Text==name&&SaveProfileEdit.IsVisible&&!DeletePreset.IsVisible,"inline editor pre-fills current name");
            ProfileNameBox.Text="取消的名称";
            Context.SelectedIndex=Array.IndexOf(kChoices,256)+1;
            Press(CancelProfileEdit);
            Check(draft==original&&settings.Selected==name&&settings.Profiles.Count==1&&!settings.Profiles.ContainsKey("取消的名称"),
                "cancel restores name and draft without replacing saved parameters");
            Press(RenamePreset);
            ProfileNameBox.Text="常用推理";
            Context.SelectedIndex=Array.IndexOf(kChoices,256)+1;
            DismissNotice();
            await shot(Frame,"方案-修改");
            Press(SaveProfileEdit);
            var saved=Store.Load();
            Check(saved.Profiles.Count==1&&saved.Selected=="常用推理"&&saved.Favorites.SetEquals(["常用推理"])&&
                saved.Profiles["常用推理"]==original with{ContextK=256,MaxTokens=65536},"inline rename and edit persist, keeping favorite");
            Context.SelectedIndex=Array.IndexOf(kChoices,128)+1;
            Check(UpdatePreset.IsVisible&&settings.Selected==null&&ProfileTarget=="常用推理"&&
                settings.Profiles["常用推理"].ContextK==256,"direct context edit keeps the original target without silently saving");
            SetPlan(draft! with{OutputOverride=7777},ProfileTarget,editing:true);
            DismissNotice();
            await shot(Frame,"方案-保存修改");
            Press(UpdatePreset);
            saved=Store.Load();
            Check(saved.Profiles.Count==1&&saved.Profiles["常用推理"]==original with{MaxTokens=7777,OutputOverride=7777}&&
                saved.Selected=="常用推理"&&!UpdatePreset.IsVisible,"one click saves basic and advanced changes under the same name");
            var beforeDelete=draft;
            Press(DeletePreset);
            saved=Store.Load();
            Check(saved.Selected==null&&saved.Favorites.Count==0&&saved.Profiles.Count==0&&draft==beforeDelete&&
                !DeletePreset.IsVisible&&UndoDelete.IsVisible&&UndoDelete.IsHitTestVisible&&File.Exists(original.Model.Path),
                "red cross immediately removes only the saved profile and its favorite");
            await shot(Frame,"方案-撤销");
            Check(Profiles.SelectedIndex==0&&Profiles.SelectionBoxItem as string=="默认方案 · 128K",
                "deleted profile falls back to a visible matching context preset");
            Press(UndoDelete);
            saved=Store.Load();
            Check(saved.Selected=="常用推理"&&saved.Favorites.Contains("常用推理")&&saved.Profiles["常用推理"]==beforeDelete&&
                !UndoDelete.IsVisible,"undo restores parameters, selection and favorite");
            Edit(p=>p with{MaxTokens=8888,OutputOverride=8888});
            Press(DeletePreset);
            Profiles.SelectedIndex=1;
            Press(UndoDelete);
            Check(ProfileTarget==null&&draft?.ContextK==256&&settings.Profiles["常用推理"]==beforeDelete,
                "undo restores saved values without disturbing a newly selected built-in");
            UseProfile("常用推理");
            settings.Profiles["已存在"]=original;
            Press(RenamePreset);
            ProfileNameBox.Text="已存在";
            Press(SaveProfileEdit);
            Check(ProfileNameBox.IsVisible&&settings.Profiles["已存在"]==original&&settings.Profiles["常用推理"]==beforeDelete,
                "duplicate rename does not overwrite another plan");
            Press(CancelProfileEdit);
            Press(DeletePreset);DismissNotice();
            Check(!Toast.IsHitTestVisible&&!UndoDelete.IsVisible&&deletedProfile==null,"dismissed toast cannot undo later changes");
            settings.Profiles.Remove("已存在");SetPlan(original,null);
        }
        await ProfileActionsCheck(draft!);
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
        var temporary="引擎切换验收";
        settings.Profiles[temporary]=chosen;SetPlan(chosen,temporary);
        BeginProfileEdit();
        Engines.SelectedItem=Engines.Items.Cast<ComboBoxItem>().Single(i=>i.Tag is EngineInfo {Kind:"llama.cpp"});
        Check(ProfileTarget==temporary&&editSnapshot==chosen&&draft?.Engine.Path==llama,
            "explicit profile editing keeps the target when switching engines");
        CancelProfileChanges();
        Check(draft==chosen&&((ComboBoxItem)Engines.SelectedItem).Tag is EngineInfo {Kind:"Gufo"}&&settings.Profiles[temporary]==chosen,
            "cancel restores both the selected engine and the original plan");
        settings.Profiles.Remove(temporary);SetPlan(chosen,null);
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
        await VerifyTuning(chosen,memory,Check,shot);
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
