using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModelDock;

internal sealed record WorkloadCaps(bool? Vision,string[]? Efforts,string? DefaultEffort=null,bool? ThinkingSwitch=null);

// Keep the run page, chat controls and engine defaults on the same vocabulary.
// A matching server declaration takes precedence over a family-based estimate.
internal static class ModelCapabilities
{
    static readonly string[] Ordered=["none","default","minimal","low","medium","high","xhigh","max"];
    static string Family(RunPlan p)=>Regex.Replace(p.Model.Family+" "+p.Model.Name+" "+
        Path.GetFileName(p.Model.Path),"[^A-Za-z0-9]","").ToLowerInvariant();

    internal static string[] CacheFormats(RunPlan p)
    {
        if(p.Engine.Kind=="Gufo")return ["auto"];
        if(p.Engine.Kind=="llama.cpp")return ["int8","fp16","q4"];
        if(p.Engine.Kind=="Strata")return ["int8","fp16"];
        // Basalt model support matrix, docs/models/index.md, v0.8.0.
        string family=Family(p);
        if(family.Contains("glm53"))return ["fp16"];
        bool fp8=Version.TryParse(p.Engine.Version.TrimStart('v','V'),out var v)&&v>=new Version(0,8,0);
        if(family.Contains("deepseekv41")||family.Contains("ernie55"))return fp8?["fp8","fp16"]:["fp16"];
        if(family.Contains("hy4flash")||family.Contains("gemma4"))return fp8?["fp16","fp8"]:["fp16"];
        return ["int8","fp16","nvfp4"];
    }

    internal static bool ServerEffort(RunPlan p)
    {
        static bool AtLeast(string value,Version min)=>Version.TryParse(value.TrimStart('v','V'),out var v)&&v>=min;
        return p.Engine.Kind switch
        {
            "Basalt"=>AtLeast(p.Engine.Version,new Version(0,7,3)),
            "Strata"=>p.Engine.Note is string note&&AtLeast(note.Replace("Terminal ",""),new Version(0,1,78)),
            "Gufo"=>AtLeast(p.Engine.Version,new Version(0,43,0)),
            "llama.cpp"=>int.TryParse(p.Engine.Version.TrimStart('b','B'),out var build)&&build>=13171,
            _=>false
        };
    }

    internal static string[] Efforts(RunPlan p,WorkloadCaps? caps=null,bool chat=false)
    {
        string family=Family(p);
        bool basalt=p.Engine.Kind=="Basalt";
        // Basalt Gemma 4 advertises ["none"] for tiers yet has an independent on/off switch.
        if(basalt&&family.Contains("gemma4"))return ["none","default","on"];
        if(caps?.Efforts is { } offered)
        {
            // Basalt lists the highest client spelling of each distinct level.
            // Keep Qwen4's native "xhigh" stable before and after it reports "max".
            if(basalt&&family.Contains("qwen4")&&offered.Contains("max"))
                offered=offered.Select(x=>x=="max"?"xhigh":x).ToArray();
            // Basalt 0.8 flags.toml accepts “minimal” on an HTTP request only.
            var allowed=Ordered.Where(x=>x=="default"||offered.Contains(x)||x=="none"&&caps.ThinkingSwitch==true)
                .Where(x=>!basalt||chat||x!="minimal").ToArray();
            if(allowed.All(x=>x is "none" or "default"))
                return caps.ThinkingSwitch==true||offered.Contains("on")?["none","default","on"]:["default"];
            return allowed;
        }
        if(caps?.ThinkingSwitch is bool toggle)return toggle?["none","default","on"]:["default"];
        if(p.Engine.Kind=="Strata"||family.Contains("qwen4"))
            return ["none","default","low","high","xhigh"];
        if(family.Contains("deepseekv41"))return ["none","default","low","high","max"];
        if(family.Contains("inkling2"))return basalt&&!chat?["none","default","low","medium","high","max"]:
            ["none","default","minimal","low","medium","high","max"];
        if(basalt&&family.Contains("hy4"))return ["none","default","high","max"];
        if(basalt&&(family.Contains("qwen3")||family.Contains("ernie55")))
            return ["none","default","low","medium","max"];
        if(family.Contains("qwen38"))return ["none","default","low","medium","xhigh"];
        if(family.Contains("gptoss"))return ["default","low","medium","high"];
        if(family.Contains("qwen3")||family.Contains("gemma4")||basalt)return ["none","default","on"];
        return ["default"];
    }

    internal static string NormalizeEffort(RunPlan p,string value,WorkloadCaps? caps=null,bool chat=false)
    {
        var options=Efforts(p,caps,chat);
        if(options.Contains(value))return value;
        if(value=="off"&&options.Contains("none"))return "none";
        if(value=="medium"&&options.Contains("high"))return "high";
        if(value=="max"&&options.Contains("xhigh"))return "xhigh";
        if(value is "xhigh" or "high"&&options.Contains("max"))return "max";
        if(value=="high"&&options.Contains("xhigh"))return "xhigh";
        if(value is "low" or "medium" or "high" or "xhigh" or "max"&&options.Contains("on"))return "on";
        return "default";
    }

    internal static string EffortName(string value)=>value switch
    {
        "none"=>"关","on"=>"开","minimal"=>"极低","low"=>"低","medium"=>"中","high"=>"高",
        "xhigh"=>"超高","max"=>"最高",_=>"默认"
    };

    internal static string DefaultEffortName(RunPlan p,WorkloadCaps? caps=null)
    {
        string family=Family(p);
        if(caps?.DefaultEffort is string value&&Ordered.Contains(value)&&value!="default")
            return EffortName(value=="max"&&p.Engine.Kind=="Basalt"&&family.Contains("qwen4")?"xhigh":value);
        if(p.Engine.Kind=="Strata"||family.Contains("qwen4")&&p.Engine.Kind is "Basalt" or "Gufo")return "高";
        if(p.Engine.Kind=="Gufo"&&(family.Contains("deepseekv41")||family.Contains("inkling2")))return "高";
        if(p.Engine.Kind=="Gufo"&&family.Contains("qwen38"))return "超高";
        if(p.Engine.Kind=="Basalt"&&family.Contains("gemma4"))return "开";
        return "由模板决定";
    }

    internal static string EffortHint(RunPlan p,WorkloadCaps? caps=null)
    {
        string family=Family(p);
        string source=caps?.DefaultEffort is {Length:>0}?"服务报告的默认档":"模型默认";
        string note=Efforts(p,caps).Length==1?"当前模型未声明可调思考档位。":
            family.Contains("inkling2")?"此模型无法完全关闭，关对应最低档，仍可能返回简短思考。":
            family.Contains("qwen4")&&p.Engine.Kind!="llama.cpp"?"Qwen4 原生协议把中映射到高，兼容模板的默认值可能不同。":
            caps?.Efforts!=null?"仅显示引擎报告的可用档位。":"具体效果取决于模型模板。";
        string mode=DefaultEffortName(p,caps);
        return (mode=="由模板决定"?"默认档由模型模板决定。":$"{source}为{mode}。")+note+"\n"+
            (ServerEffort(p)?"重载后作为服务默认值，外部客户端可按请求覆盖。":"此版本仅设置内置对话，外部客户端请自行指定。")+
            "思考和答案共用输出上限。";
    }

    // Basalt v0.8 documents the separate CPU/GPU encoder only for Flash-Next.
    // Gufo's “dynamic” and “gpu” previously produced exactly the same --mmproj.
    internal static string[] Visions(RunPlan p)
    {
        if(p.Engine.Kind=="Basalt")
        {
            if(p.Model.HasEmbeddedVision==false)return ["off"];
            string family=Family(p);
            return family.Contains("qwen38flashnext")||family.Contains("qwen38fn")
                ?["off","dynamic","gpu","cpu"]:["off","dynamic"];
        }
        if(string.IsNullOrEmpty(p.Model.Vision))return ["off"];
        if(p.Engine.Kind=="Gufo")return ["off","gpu"];
        if(p.Engine.Backend=="CPU"||p.Engine.Kind=="Strata"&&p.Engine.Backend=="HIP"&&
           Path.GetFileName(p.Engine.Path).Equals("strata.exe",StringComparison.OrdinalIgnoreCase))return ["off","cpu"];
        return ["off","gpu","cpu"];
    }

    internal static string NormalizeVision(RunPlan p,string value)
    {
        var options=Visions(p);
        if(options.Contains(value))return value;
        return value is "gpu" or "cpu" or "dynamic"&&options.Length>1?options[1]:"off";
    }

    internal static string VisionName(string value)=>value switch
    {
        "gpu"=>"GPU","cpu"=>"CPU","dynamic"=>"动态 GPU",_=>"关闭"
    };

    internal static string VisionHint(RunPlan p,WorkloadCaps? caps=null)
    {
        var options=Visions(p);
        if(options.Length==1)return p.Engine.Kind=="Basalt"?"模型包内未发现视觉权重，仅支持文本。":
            p.Engine.Kind=="Strata"?"未找到配套的视觉 .strata 文件。":"未找到配套的 mmproj GGUF 文件。";
        var state=caps?.Vision switch {true=>"服务报告可接收图片。",false=>"服务报告当前不接收图片。",_=>"重载后按所选方式处理图片。"};
        string detail=p.Engine.Kind switch
        {
            "Basalt"=>"选择动态 GPU 即开启看图，收到图片才临时占用主显卡显存，空闲时释放。"+
                (options.Contains("cpu")?"固定 GPU 编码快但常占显存，CPU 节省显存但较慢。":"此模型按官方建议使用动态 GPU。"),
            "Gufo"=>"仅支持 GPU。若同目录或上级目录有 mmproj-BF16.gguf，引擎会自动加载，无法保证关闭。",
            _=>options.Contains("gpu")?"优先选 GPU 加快看图。显存紧张时选 CPU，编码较慢。":"当前后端使用 CPU 处理图片。"
        };
        return state+"\n"+detail+"只影响图片编码，不切换文本推理设备。";
    }
}
