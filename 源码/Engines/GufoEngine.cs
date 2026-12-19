using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ModelDock;

// Windows x64 Gufo is a HIP bundle for Strix Halo (gfx1151). Detect the
// physical PCI device, not a marketing string from the primary display.
internal static class GufoEngine
{
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_ID_List_SizeW(out uint size,string filter,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_ID_ListW(string filter,[Out] char[] buffer,uint size,uint flags);

    public static string? HardwareIssue()
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture!=Architecture.X64)
            return "Gufo 需要 Windows x64。";
        const uint presentPci=0x101; // CM_GETIDLIST_FILTER_PRESENT | CM_GETIDLIST_FILTER_ENUMERATOR
        for(int i=0;i<2;i++)
        {
            if(CM_Get_Device_ID_List_SizeW(out var n,"PCI",presentPci)!=0 || n is 0 or >2_000_000) break;
            var buffer=new char[n];
            if(CM_Get_Device_ID_ListW("PCI",buffer,n,presentPci)!=0) continue;
            return new string(buffer).Split('\0').Any(x=>x.StartsWith(@"PCI\VEN_1002&DEV_1586",StringComparison.OrdinalIgnoreCase))
                ?null:"未检测到 AMD Strix Halo（gfx1151）。请在配有该芯片的主机上启动 Gufo。";
        }
        return "暂时无法识别 AMD Strix Halo 设备，请检查显卡驱动后重试。";
    }

    public static void CheckPackage(string folder)
    {
        static bool Present(string path)=>new FileInfo(path) is { Exists:true, Length:>0 };
        if(!Present(Path.Combine(folder,"gufo.exe")) ||
           !Directory.EnumerateFiles(folder,"amdhip64*.dll").Any(Present) ||
           !Present(Path.Combine(folder,"rocblas.dll")) ||
           !Present(Path.Combine(folder,"hipblas.dll")) ||
           !HasKernels("hipblaslt") || !HasKernels("rocblas"))
            throw new InvalidDataException("缺少 Gufo HIP 运行库或 gfx1151 内核，请完整解压官方 Windows x64 包。");
        bool HasKernels(string name)
        {
            var dir=Path.Combine(folder,name,"library","gfx1151");
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir,"*.hsaco").Any(Present);
        }
    }

    static string Sidecar(RunPlan p,string pattern,string label)
    {
        foreach(var folder in GufoTuning.Folders(p.Model.Path))
        foreach(var candidate in new[]{folder,Path.Combine(folder,label)})
        {
            if(!Directory.Exists(candidate)||(File.GetAttributes(candidate)&FileAttributes.ReparsePoint)!=0)continue;
            var family=GufoTuning.FamilyOf(p.Model);
            var items=Directory.EnumerateFiles(candidate,pattern).Where(x=>
                (File.GetAttributes(x)&FileAttributes.ReparsePoint)==0 &&
                (GufoTuning.FamilyOf(Path.GetFileName(x)) is not string source||source==family)).Take(2).ToArray();
            if(items.Length==1) return items[0];
            if(items.Length>1) throw new InvalidDataException("找到多个 "+label+"，请只在模型目录放置与主权重匹配的附件。");
        }
        throw new FileNotFoundException($"未找到 {label} GGUF。请补齐对应的 {pattern} 文件或关闭推测解码。");
    }

    // Keep command preparation independent from PCI probing so that the CLI,
    // model mapping and API protocol can also be tested on a non-Halo machine.
    internal static string[] Arguments(RunPlan p)
    {
        string main=p.Model.Path;
        string dir=Path.GetDirectoryName(main)!;
        string parent=Directory.GetParent(dir)?.FullName??dir;
        string family=Regex.Replace(p.Model.Name+" "+p.Model.Family+" "+main,"[^a-zA-Z0-9]","").ToLowerInvariant();
        var knownFamily=GufoTuning.FamilyOf(p.Model);
        bool next=knownFamily==GufoTuning.Flash;
        bool ds=family.Contains("deepseekv41flash");
        if(p.KV!="auto" || p.Fit || p.Gpu!=0)
            throw new ArgumentException("Gufo 使用原生 KV 缓存和默认 GPU，请关闭自动适配，直接设置上下文。");
        if(p.Vision is not ("off" or "dynamic" or "gpu")) throw new ArgumentException("Gufo 视觉仅支持 GPU。");
        if(!double.IsFinite(p.Temperature) || p.Temperature<0 || p.MaxTokens<1) throw new ArgumentException("生成温度或最大输出长度不正确。");
        var shards=Regex.Match(Path.GetFileName(main),@"(?i)^(.+)-(\d{5})-of-(\d{5})\.gguf$");
        if(shards.Success)
        {
            if(shards.Groups[2].Value!="00001") throw new ArgumentException("Gufo 需要使用第一片 GGUF 权重。");
            int total=int.Parse(shards.Groups[3].Value,CultureInfo.InvariantCulture);
            if(total is <1 or >4096) throw new InvalidDataException("GGUF 分片数量异常。");
            for(int n=2;n<=total;n++)
            {
                string part=Path.Combine(dir,$"{shards.Groups[1].Value}-{n:00000}-of-{total:00000}.gguf");
                if(!File.Exists(part)) throw new FileNotFoundException("缺少 GGUF 分片 "+Path.GetFileName(part));
            }
        }
        var c=CultureInfo.InvariantCulture;
        var flags=new List<string>{"serve","llm","--model",main,"--host","127.0.0.1","--port",p.Port.ToString(c),
            "--served-model-name",p.Alias,"--context",(p.ContextK*1024).ToString(c),"--sessions",p.Parallel.ToString(c),
            "--temperature",p.Temperature.ToString(c),"--max-tokens",p.MaxTokens.ToString(c)};
        if(next && p.ContextK>256) flags.Add("--enable-yarn");
        if(ds)
        {
            if(p.Parallel!=1) throw new ArgumentException("DeepSeek V4.1 Flash 的专家流式加载需使用 1 路并发。");
            flags.Add("--stream-experts");
        }
        if(p.Vision!="off")
        {
            if(p.Model.Vision==null || !Path.IsPathFullyQualified(p.Model.Vision) || !File.Exists(p.Model.Vision) ||
                !p.Model.Vision.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Gufo 图片理解需要配套的 mmproj GGUF，请优先选择 mmproj-BF16.gguf。");
            flags.AddRange(["--mmproj",p.Model.Vision]);
        }
        else if(new[]{dir,parent}.Any(d=>File.Exists(Path.Combine(d,"mmproj-BF16.gguf"))))
            throw new InvalidOperationException("Gufo 会自动加载同目录或父目录的 mmproj-BF16.gguf，无法保证关闭图片。请开启视觉，或改用 llama.cpp。");
        if(ModelCapabilities.ServerEffort(p))switch(p.Effort)
        {
            case "none": flags.AddRange(["--think","off"]); break;
            case "on": flags.AddRange(["--think","on"]); break;
            case "minimal": case "low": case "medium": case "high": case "xhigh": case "max":
                flags.AddRange(["--reasoning-effort",p.Effort]); break;
            case "default": break;
            default: throw new ArgumentException("Gufo 思考强度无效。");
        }
        var tune=GufoTuning.Inspect(p.Model);
        var mode=p.Draft=="auto"&&tune?.Supported(p.Engine)==true?tune.Recommended:p.Draft;
        switch(mode)
        {
            case "auto": break; // unknown engine/format: retain its defaults
            case "off": flags.AddRange(["--speculative","off"]); break;
            case "mtp" when (tune?.Family??knownFamily) is GufoTuning.Qwen4 or GufoTuning.Flash:
                flags.AddRange(["--speculative","mtp"]);
                if(tune?.Family==GufoTuning.Flash||tune==null&&next)
                    flags.AddRange(["--mtp-model",tune?.Mtp??Sidecar(p,"*mtp*shared*.gguf","MTP")]);
                break;
            case "dflash2" when tune!=null || knownFamily!=null:
                if(tune!=null&&tune.D2==null)
                    throw new InvalidDataException($"请将完整的 {tune.D2Name} 放到主模型旁，或选择自动推测解码。");
                flags.AddRange(["--speculative","dflash2","--dflash-model",tune?.D2??Sidecar(p,"*dflash2*.gguf","DFlash2")]);
                break;
            default: throw new ArgumentException("此 Gufo 模型不支持所选推测解码方式，请用自动或关闭。");
        }
        return flags.ToArray();
    }
}
