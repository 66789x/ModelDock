using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModelDock;

internal sealed record StartAdvice(RunPlan? Candidate,string Label,string Reason,bool Warning,bool ChangeEngine=false);

// A safe starting configuration, not a model of peak allocation. Pack bytes on disk include
// optional accessories and cannot predict the engine's offloading, mmap or KV requirements.
internal static class StartupAdvisor
{
    private const double GiB=1073741824d;
    internal static string VisionName(string mode)=>ModelCapabilities.VisionName(mode);
    internal static string CacheName(string mode)=>mode=="auto"?"自动":mode.ToUpperInvariant();
    internal static string DecodeName(string mode)=>mode switch{"dflash2"=>"DFlash 2","mtp"=>"MTP","off"=>"关闭",_=>"自动"};
    internal static bool BasaltReference(RunPlan p)=>p.Engine.Kind=="Basalt"&&
        p.Model.Family.Equals("Qwen4-35B-A3B",StringComparison.OrdinalIgnoreCase)&&
        p.Model.Variant.Contains("NVFP4",StringComparison.OrdinalIgnoreCase);
    internal static bool PreferNvfp4(RunPlan p,Hardware.Info? info)=>BasaltReference(p)&&info!=null&&
        (info.Gpu.Contains("5090 Laptop",StringComparison.OrdinalIgnoreCase)&&
         p.Engine.Version.TrimStart('v','V') is "0.7.2" or "0.7.3" ||
         p.Engine.Version.TrimStart('v','V')=="0.8.0"&&info.Vram is >0 and <=16.5&&p.ContextK>=256);
    internal static bool PreferBasalt(Hardware.Info? device)=>
        device is {Shared:false} && device.Gpu.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(device.Gpu,@"(?i)(?:\bRTX\s*50\d{2}|\bBlackwell\b)")
        && int.TryParse(device.Driver.Split('.')[0],out int driver) && driver>=580;

    private static bool SameFiles(RunPlan p,RunPlan? old)=>old!=null&&p.Model==old.Model&&
        p.Engine.Kind==old.Engine.Kind&&p.Engine.Version==old.Engine.Version&&p.Engine.Backend==old.Engine.Backend&&
        p.Engine.Path.Equals(old.Engine.Path,StringComparison.OrdinalIgnoreCase)&&p.Gpu==old.Gpu;

    internal static StartAdvice Evaluate(Hardware.Info? info,RunPlan p,RunPlan? known,RunPlan? active,string? gufoIssue=null,GufoTuning? tuning=null)
    {
        StartAdvice Block(string reason,bool change=false)=>new(null,change?"后端不匹配":"暂不推荐",reason,true,change);
        if(!EngineHost.Compatible(p.Model,p.Engine))return Block("当前模型格式与引擎不匹配。",true);
        if(info==null||info.Index!=p.Gpu||info.Ram<=0||info.Commit<=0)return Block("未取得目标设备的内存与提交额度，请刷新后再试。");
        string backend=p.Engine.Backend.ToUpperInvariant();
        bool gufo=p.Engine.Kind=="Gufo",basalt=p.Engine.Kind=="Basalt";
        bool cpu=backend=="CPU";
        bool nvidia=info.Gpu.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase);
        bool amd=Regex.IsMatch(info.Gpu,@"(?i)(?:AMD|Radeon)");
        if(gufo&&gufoIssue!=null)return Block(gufoIssue,true);
        if(gufo&&p.Gpu!=0)return Block("Gufo 仅支持 Strix Halo 的默认 GPU。",true);
        if(!cpu&&!gufo&&!nvidia&&!amd&&!info.Gpu.Contains("Intel",StringComparison.OrdinalIgnoreCase))
            return Block("未识别目标 GPU，请核对运行页的设备编号。",true);
        if((basalt||backend.Contains("CUDA"))&&!nvidia)return Block("当前 CUDA 版本需要 NVIDIA 显卡。",true);
        if((backend.Contains("HIP")||backend.Contains("ROCM"))&&!amd&&!gufo)return Block("当前 HIP 版本需要 AMD 设备。",true);
        if(basalt&&(!Regex.IsMatch(info.Gpu,@"(?i)(?:\bRTX\s*50\d{2}|\bBlackwell\b)")||info.Shared))
            return Block("这套 Basalt 面向 Blackwell 显卡，当前设备未确认匹配。",true);
        if(basalt&&int.TryParse(info.Driver.Split('.')[0],out int branch)&&branch>=400&&branch<580)
            return Block("当前 NVIDIA 驱动低于 Basalt 所需的 R580 分支。",true);
        if(!cpu&&!gufo&&backend is "" or "自动")return Block("引擎未标明 CPU、CUDA、Vulkan 或 HIP 后端，无法核对设备。",true);
        bool shared=info.Shared||gufo;
        bool discrete=!cpu&&!shared;
        double ram=Math.Max(0,info.Ram-info.Used),commit=Math.Max(0,info.CommitLeft);
        double? graphics=discrete&&info.Vram>0&&info.Vused.HasValue?Math.Max(0,info.Vram-info.Vused.Value):null;
        bool proven=SameFiles(p,known);
        bool live=proven&&SameFiles(p,active)&&active==known;
        if(p.Model.Bytes<=0)return Block("未读到模型包大小，请重新扫描模型仓库。");
        // Shared pages are already part of host RAM. Count only a separately
        // reported reservation outside Windows RAM with known free capacity.
        double hostBudget=Math.Max(0,Math.Min(ram-4,commit-2));
        double reserved=shared&&!cpu&&info.Shared&&info.Vused is double used?Math.Max(0,info.SeparateVram-used-2):0;
        double cardBudget=discrete?Math.Max(0,(graphics??0)-2):reserved;
        double package=p.Model.Bytes/GiB;
        double margin=hostBudget+cardBudget-package;
        bool constrained=margin<0||ram<6||commit<4||discrete&&(graphics==null||graphics<3);
        if(!live&&(ram<2||commit<1||discrete&&graphics<1))
            return Block("当前可用资源过低，请先释放内存或显存，再刷新建议。");

        if(proven&&(live||!constrained)&&known!.ContextK==p.ContextK&&p.ContextK>=128&&known.Parallel==1)
        {
            var good=known!;
            var restored=p with{Parallel=good.Parallel,KV=good.KV,Draft=good.Draft,Fit=basalt||p.Engine.Kind=="Strata"};
            return new(restored,"沿用已加载参数","同一模型、引擎和设备已加载过该长度。沿用单路、缓存和推测解码设置，保留当前图片与思考选择。",false);
        }
        bool testedGufo=gufo&&tuning?.Supported(p.Engine)==true;
        bool strataMtp=p.Engine.Kind=="Strata"&&p.Model.Mtp!=null&&
            p.Model.Family.Equals("Qwen4-35B-A3B",StringComparison.OrdinalIgnoreCase);
        bool measured=testedGufo||BasaltReference(p)||strataMtp;
        // Do not use short benchmark lengths as production defaults. A user's
        // CC source is authoritative, even when it requests a smaller window.
        int context=p.FollowCC?p.ContextK:TokenBudget.NativeDefault(p.Model,Math.Max(128,p.ContextK));
        string decode=constrained?"off":testedGufo?tuning!.Recommended:
            basalt||p.Engine.Kind=="Strata"&&p.Model.Mtp!=null||gufo?"auto":"off";
        var vision=ModelCapabilities.NormalizeVision(p,p.Vision);
        if(vision=="gpu"&&constrained&&ModelCapabilities.Visions(p).Contains("cpu"))vision="cpu";
        var start=TokenBudget.Resolve(p with{Parallel=1,ContextK=context,Vision=vision,
            KV=PreferNvfp4(p,info)?"nvfp4":ModelCapabilities.CacheFormats(p)[0],
            Fit=basalt||p.Engine.Kind=="Strata",Draft=decode},context);
        bool overflow=p.Model.NativeContext is int native&&context*1024>native;
        string reason=overflow?"CC 长度超过模型标注范围，需引擎支持扩展上下文。":
            discrete&&graphics==null?"设备未上报可用显存，无法确认能否装入。":
            constrained?"可用资源紧张，建议释放其他负载或换更小的权重。长输入仍可能超出可用内存。":
            shared?"共享显存只计一次，单路给长历史和工具调用留出余量。":
            cpu?"使用系统内存，建议单路处理长任务。":"单路优先保障长任务。多路并发会增加缓存占用。";
        reason+=(p.FollowCC?" 跟随 CC Switch。":context<128?" 模型标注的原生长度低于 128K。":"")+
            $" 内置输出上限 {TokenBudget.Size(start.MaxTokens)}（含思考）。";
        return new(start,constrained||overflow?"请留意容量":measured?"参考引擎配置":"长任务建议",reason,constrained||overflow);
    }

    // Validate the current on-disk package again when applying the suggestion. No tensor reads.
    internal static void Validate(RunPlan candidate)
    {
        EngineHost.Validate(candidate);
        var model=candidate.Model;
        string folder=Path.GetDirectoryName(model.Path)!;
        var shards=ModelIndex.ShardNames(Path.GetFileName(model.Path));
        if(shards.Length==0)throw new InvalidDataException("模型分卷数量异常，请重新扫描。");
        long total=shards.Select(s=>Path.Combine(folder,s)).Concat(new[]{model.Ple,model.Vision,model.Mtp}.OfType<string>())
            .Sum(path=>new FileInfo(path).Length);
        if(total!=model.Bytes)throw new InvalidDataException("模型包大小已变化，请重新扫描模型仓库。");
    }
}
