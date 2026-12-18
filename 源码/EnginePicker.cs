using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell
{
    // Discovery, package completeness and compatibility with a chosen model are
    // separate facts. Keep the inventory visible even when a version cannot run.
    IReadOnlyList<EngineInfo> detected=[];
    string? gufoHardwareIssue;
    void UpdateDiscoveredEngines(IReadOnlyList<EngineInfo> found)
    {
        detected=found;
        gufoHardwareIssue=found.Any(e=>e.Kind=="Gufo")?EngineHost.GufoHardwareIssue():null;
        engines=found.Where(e=>Unavailable(e)==null).ToArray();
    }

    string? Unavailable(EngineInfo e)=>e.Issue??(e.Kind=="Gufo"?gufoHardwareIssue:null);

    void BindEngines(ModelPack? model,EngineInfo? selected)
    {
        var items=new List<ComboBoxItem>();
        ComboBoxItem? choice=null;
        foreach(var e in detected)
        {
            var problem=Unavailable(e);
            var reason=e.Issue!=null?"组件不完整":problem!=null?"需要 AMD Strix Halo":"";
            if(model!=null&&!EngineHost.Compatible(model,e)&&e.Issue==null)
            {
                string format=e.Kind switch{
                    "Gufo"=>"需要支持的 GGUF 系列","llama.cpp"=>"需要 GGUF",_=>"需要 "+e.Kind+" 模型"
                };
                reason=reason.Length==0?format:reason+"，"+format;
                problem=reason;
            }
            var title=e+(e.Shared?" · 共享":"")+(reason.Length==0?"":"   ·   "+reason);
            var row=new ComboBoxItem{
                Content=title,Tag=e,IsEnabled=problem==null,ToolTip=problem==null?e.Path:problem+"\n"+e.Path,
                Foreground=problem==null?Ink:Muted
            };
            ToolTipService.SetShowOnDisabled(row,true);
            AutomationProperties.SetName(row,title);
            items.Add(row);
            if(e==selected&&row.IsEnabled)choice=row;
        }
        Engines.ItemsSource=items;
        Engines.SelectedItem=choice;
        Engines.ToolTip=selected?.Path??(items.Count==0?"尚未检测到引擎":"可在列表中查看所有已检测的版本和适配条件");
        Engines.IsEnabled=items.Count!=0;
    }
}
