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
    internal static string VisionName(string mode)=>mode switch{"cpu"=>"CPU","gpu"=>"GPU","dynamic"=>"动态",_=>"关闭"};
    internal static string CacheName(string mode)=>mode=="auto"?"自动":mode.ToUpperInvariant();
    internal static bool PreferBasalt(Hardware.Info? device)=>
        device is {Shared:false} && device.Gpu.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(device.Gpu,@"(?i)(?:\bRTX\s*50\d{2}|\bBlackwell\b)")
        && int.TryParse(device.Driver.Split('.')[0],out int driver) && driver>=580;

    private static bool SameFiles(RunPlan p,RunPlan? old)=>old!=null&&p.Model==old.Model&&
        p.Engine.Kind==old.Engine.Kind&&p.Engine.Version==old.Engine.Version&&p.Engine.Backend==old.Engine.Backend&&
        p.Engine.Path.Equals(old.Engine.Path,StringComparison.OrdinalIgnoreCase)&&p.Gpu==old.Gpu;

    internal static StartAdvice Evaluate(Hardware.Info? info,RunPlan p,RunPlan? known,RunPlan? active,string? gufoIssue=null)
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

        if(proven&&(live||!constrained))
        {
            var good=known!;
            var restored=p with{Parallel=good.Parallel,ContextK=good.ContextK,Vision=good.Vision,KV=good.KV,
                Draft=good.Draft,Fit=good.Fit,Effort=good.Effort,MaxTokens=good.MaxTokens,FollowCC=false};
            return new(restored,"已验证",live?"沿用本次已加载的配置，当前余量已扣除其占用。":"同一模型包、引擎版本与 GPU 上次成功加载的配置。",false);
        }
        int context=basalt&&!constrained&&margin>=8&&graphics>=8?32:8;
        // Gufo automatically discovers a colocated projector. Its validated CLI owns that choice.
        string vision=gufo&&p.Model.Vision!=null?"dynamic":"off";
        var start=p with{Parallel=1,ContextK=context,FollowCC=false,Vision=vision,KV=gufo?"auto":"int8",
            Fit=basalt,Draft="off",Effort="default",MaxTokens=Math.Clamp(p.MaxTokens,1,context*512)};
        string reason=discrete&&graphics==null?"显存余量未上报，无法判断能否装入。建议先单路测试。":
            constrained?"余量偏紧，整包可能无法常驻。先释放其他负载，再用单路短上下文测试。":
            reserved>0?$"按系统可用内存和预留显存余量估算，预留显存可用预算 {reserved:N1} GiB。动态共享只计一次。":
            shared?"共享显存只计一次，按系统可用内存和提交余量从单路起步。":
            cpu?"CPU 后端仅使用系统内存预算，从单路短上下文起步。":
            context==32?"可用余量较宽，先用单路 32K，再按实测增加并发。":"为缓存和运行时预留空间，先用单路 8K。";
        return new(start,constrained?"谨慎试用":"保守起点",reason,constrained);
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
