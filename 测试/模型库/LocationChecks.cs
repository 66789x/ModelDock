using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ModelDock;

partial class Checks
{
    private static void LocationChecks(Action<Task> wait)
    {
        string data=Path.Combine(Path.GetTempPath(),"scan-"+Guid.NewGuid().ToString("N"));
        string models=Path.Combine(data,"models"),offline=Path.Combine(data,"已断开的磁盘");
        Directory.CreateDirectory(models);
        string file=Path.Combine(models,"Example-1B.gguf");
        var bytes=new Partial().Bytes;
        File.WriteAllBytes(file,new byte[bytes.Length]);
        var timestamp=File.GetLastWriteTimeUtc(file);
        using var library=new LibraryController(data);
        string[] roots=[offline];
        library.SetRoots(roots);
        library.RootsChanged+=paths=>roots=paths;
        Task pending=library.ScanAsync(roots,default);
        library.Rescan+=()=>pending=library.ScanAsync(roots,default);
        wait(pending);

        var panel=library.LocationSettings();
        var holder=new Border{Child=panel};
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Button Find(string name)
        {
            holder.Measure(new Size(935,640));holder.Arrange(new Rect(0,0,935,640));holder.UpdateLayout();
            return Children<Button>(holder).First(x=>x.Content as string==name||AutomationProperties.GetName(x)==name);
        }
        void Click(string name)
        {
            var button=Find(name);
            if(!button.IsEnabled)throw new InvalidOperationException(name+" disabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        T Field<T>(string name)=>(T)typeof(LibraryController).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(library)!;
        var rows=Field<ListBox>("packRows");
        Require(Find("添加目录").IsEnabled&&Find("添加文件").IsEnabled&&!Find("打开").IsEnabled&&Find("移除").IsEnabled,
            "inline settings actions include removal even for an offline root");
        Click("移除");wait(pending);
        Require(roots.Length==0&&!Directory.Exists(offline)&&Children<TextBlock>(panel).Any(x=>x.Text.StartsWith("0 个位置")),
            "removing the last offline root updates the settings count without recreating it");
        library.AddRoots([models,models.ToUpperInvariant()+"\\"]);wait(pending);
        Require(roots.SequenceEqual([models])&&rows.Items.Count==0,"deduplicate added paths and skip invalid model headers");
        File.WriteAllBytes(file,bytes);File.SetLastWriteTimeUtc(file,timestamp);
        Click("立即扫描");wait(pending);
        Require(rows.Items.Count==1,"manual scan reopens files even if size and modification time have not changed");

        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        holder.Child=library.View;
        Field<TextBox>("localQuery").Text="no-match";
        string second=Path.Combine(models,"Another-2B.gguf");
        File.WriteAllBytes(second,bytes);
        Click("重新扫描");wait(pending);
        Require(rows.Items.Count==2,"local header refresh clears stale filters and discovers new models");
        File.Move(second,second+".moved");
        Click("重新扫描");wait(pending);
        Require(rows.Items.Count==1,"local header refresh drops a moved model");

        // A queued scan must not reintroduce paths removed before it completes.
        var gate=Field<SemaphoreSlim>("scanLock");
        gate.Wait();
        var previous=library.ScanAsync(roots,default);
        try{Click("移除");}finally{gate.Release();}
        wait(previous);wait(pending);
        Require(roots.Length==0&&Field<string[]>("roots").Length==0&&rows.Items.Count==0&&File.Exists(file),
            "deleting the last root during a scan keeps the list empty without touching model files");
        Require(File.ReadAllText(Path.Combine(data,"模型库","索引.json"))=="{}","stale index entries are removed");
        library.AddRoots([file]);wait(pending);
        Require(roots.SequenceEqual([file])&&rows.Items.Count==1&&library.DownloadFolder==DefaultFolders.Models,
            "single files can be added back without changing the download destination");
    }
}
