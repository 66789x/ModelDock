using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModelDock;

internal sealed record EngineCommand(string Exe, string Cwd, string Work, string[] Args, string[] Libs)
{
    static readonly string[] ContextFiles = ["serve/server.py", "python/python.exe"];

    static string? Terminal(string exe)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(exe)!);
        for (int i = 0; dir != null && i < 9; dir = dir.Parent,i++)
        {
            if(ContextFiles.All(x => File.Exists(Path.Combine(dir.FullName,x)))) return dir.FullName;
            if (dir.Name.Equals("components",StringComparison.OrdinalIgnoreCase) && dir.Parent!=null)
            {
                var adjacent=TerminalAt(Path.Combine(dir.Parent.FullName,"terminal"));
                if(adjacent!=null || File.Exists(Path.Combine(dir.Parent.FullName,"ModelDock.release.json"))) return adjacent;
            }
            if (dir.Name.Equals("Strata",StringComparison.OrdinalIgnoreCase) || dir.Name.StartsWith("strata-",StringComparison.OrdinalIgnoreCase))
            {
                var found = TerminalAt(Path.Combine(dir.FullName,"terminal"));
                if(found != null) return found;
            }
        }
        return null;
    }

    static string? TerminalAt(string root)
    {
        try
        {
            if (!Directory.Exists(root) || (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) return null;
            return Directory.EnumerateDirectories(root)
                .Where(x => (File.GetAttributes(x)&FileAttributes.ReparsePoint)==0 && !Path.GetFileName(x).StartsWith('.'))
                .OrderByDescending(x => Version.TryParse(Path.GetFileName(x).TrimStart('v','V'),out var v)?v:new Version())
                .FirstOrDefault(dir => ContextFiles.All(x => File.Exists(Path.Combine(dir,x))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string BasaltRoot(string exe)
    {
        var dir=new DirectoryInfo(Path.GetDirectoryName(exe)!);
        return dir.Name.Equals("bin",StringComparison.OrdinalIgnoreCase) && dir.Parent!=null ? dir.Parent.FullName : dir.FullName;
    }
    static string BasaltPython(string exe) => Path.Combine(BasaltRoot(exe),".venv","Scripts","python.exe");

    // Read headers only. Discovery must not run an executable or load any of its DLLs.
    static bool WindowsX64(string path)
    {
        try
        {
            using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var headers=new PEHeaders(stream);
            return headers.IsExe && !headers.IsDll && headers.CoffHeader.Machine==Machine.Amd64 &&
                headers.PEHeader is { Magic:PEMagic.PE32Plus, Subsystem:Subsystem.WindowsGui or Subsystem.WindowsCui } &&
                headers.SectionHeaders.Length>0 && headers.SectionHeaders.All(section=>
                    section.SizeOfRawData>=0 && section.PointerToRawData>=0 &&
                    (long)section.PointerToRawData+section.SizeOfRawData<=stream.Length);
        }
        catch(Exception e) when(e is BadImageFormatException or IOException or ArgumentException or OverflowException) { return false; }
    }

    static bool Present(string path) => new FileInfo(path) is { Exists:true, Length:>0 };

    static string? PackageIssue(EngineInfo engine,string? terminal)
    {
        string exe=engine.Path;
        string dir=Path.GetDirectoryName(exe)!;
        static bool Managed(string path)=>File.Exists(Path.Combine(path,"ModelDock.release.json"));
        try
        {
            if(!WindowsX64(exe)) return "主程序损坏或不是 Windows x64 程序";
            switch(engine.Kind)
            {
                case "Basalt":
                    string root=BasaltRoot(exe);
                    if(!Present(Path.Combine(root,"serve","server.py"))) return "缺少 Basalt 服务脚本";
                    if(!WindowsX64(BasaltPython(exe))) return "专用 Python 缺失或损坏";
                    // External installations can use their own CUDA and Python dependencies.
                    if(!Managed(root)) return null;
                    if(!Present(Path.Combine(root,".venv","Lib","site-packages","numpy","__init__.py"))) return "缺少 NumPy 依赖";
                    if(!Present(Path.Combine(dir,"cublas64_13.dll")) || !Present(Path.Combine(dir,"cublasLt64_13.dll")))
                        return "缺少 cuBLAS 13 运行库";
                    break;
                case "Strata":
                    if(terminal==null || !Present(Path.Combine(terminal,"serve","server.py")) ||
                        !WindowsX64(Path.Combine(terminal,"python","python.exe"))) return "Terminal 或专用 Python 缺失或损坏";
                    if(Path.GetFileName(exe).Equals("strata.exe",StringComparison.OrdinalIgnoreCase))
                    {
                        if(!Present(Path.Combine(dir,"engine-component.json"))) return "缺少推理组件清单";
                        if(!Present(Path.Combine(terminal,"setup.py")) || !Present(Path.Combine(terminal,"strata_control","qwen4_family.py")))
                            return "缺少 Strata Control 模块";
                        if(Directory.GetParent(terminal)?.Parent is {} suite && Managed(suite.FullName) &&
                           (!Present(Path.Combine(terminal,"BUNDLE.json")) || !Present(Path.Combine(terminal,"tools","qwen4_strata_to_gguf.py"))))
                            return "缺少 Control 清单或转换工具";
                    }
                    break;
                case "Gufo":
                    try { GufoEngine.CheckPackage(dir); }
                    catch(InvalidDataException) { return "缺少 HIP 运行库或内核"; }
                    break;
                case "llama.cpp":
                    if(engine.Backend=="CUDA" && Managed(dir) && (!Directory.EnumerateFiles(dir,"cudart*.dll").Any(Present) ||
                        !Directory.EnumerateFiles(dir,"cublas*.dll").Any(Present))) return "缺少 CUDA Runtime 或 cuBLAS";
                    break;
            }
            return null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return "无法读取引擎组件"; }
    }

    static EngineInfo Inspect(string exe,bool shared)
    {
        string kind=Path.GetFileName(exe).ToLowerInvariant() switch {
            "basalt.exe"=>"Basalt","gufo.exe"=>"Gufo","llama-server.exe"=>"llama.cpp",_=>"Strata"
        };
        var dir=new DirectoryInfo(kind=="Basalt"?BasaltRoot(exe):Path.GetDirectoryName(exe)!);
        // Only use the installation's own folder. A parent named "CPU" or "ship" says nothing about this build.
        string folder=dir.Name.Equals("bin",StringComparison.OrdinalIgnoreCase) && dir.Parent!=null ? dir.Parent.Name : dir.Name;
        string version=kind=="llama.cpp"
            ?Regex.Match(folder,@"(?i)(?<![a-z0-9])b\d{3,10}(?!\d)").Value.ToLowerInvariant()
            :Regex.Match(folder,@"(?i)\d+(?:\.\d+){2,3}(?:-rc[\d.]*)?").Value;
        string backend=kind switch {
            "Basalt"=>"CUDA","Gufo"=>"HIP",
            _=>Regex.Match(folder,@"(?i)(?:^|[-_. ])(hip|rocm|vulkan|cuda|cpu)(?=$|[-_. 0-9])").Groups[1].Value.ToLowerInvariant() switch {
                "hip" or "rocm"=>"HIP","vulkan"=>"Vulkan","cuda"=>"CUDA","cpu"=>"CPU",_=>"自动"
            }
        };
        string? terminal=kind=="Strata"?Terminal(exe):null;
        string? note=terminal!=null?"Terminal "+Path.GetFileName(terminal):kind=="Gufo"?"Strix Halo · gfx1151":null;
        var item=new EngineInfo(kind,version==""?"未知版本":version,exe,backend,note);
        return item with { Shared=shared, Issue=PackageIssue(item,terminal) };
    }

    public static IReadOnlyList<EngineInfo> Scan(string root)
    {
        var found = new Dictionary<string,EngineInfo>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool shared=DefaultFolders.IsShared(root);
        ScanFolder(root,0);
        return found.Values.OrderBy(x=>x.Kind switch {"Basalt"=>0,"Strata"=>1,_=>2})
            .ThenBy(x=>x.Issue!=null)
            .ThenByDescending(x=>Version.TryParse(x.Version,out var v)?v:new Version())
            .ThenByDescending(x=>x.Kind=="llama.cpp" && long.TryParse(x.Version.TrimStart('b','B'),out var n)?n:0)
            .ThenByDescending(x=>x.Version,StringComparer.OrdinalIgnoreCase).ToArray();

        void ScanFolder(string path,int depth)
        {
            if (!Directory.Exists(path) || depth>9 || seen.Count>2048) return;
            try
            {
                string dir = Path.GetFullPath(path);
                if (!seen.Add(dir)) return;
                foreach (var name in new[]{"basalt.exe","strata-q4-lite.exe","strata.exe","llama-server.exe","gufo.exe"})
                {
                    var exe=Path.Combine(dir,name);
                    if (!File.Exists(exe) || (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0) continue;
                    if(name=="strata.exe" && (File.Exists(Path.Combine(dir,"strata-q4-lite.exe")) ||
                       !string.Equals(new DirectoryInfo(dir).Parent?.Parent?.Name,"q4_lite",StringComparison.OrdinalIgnoreCase))) continue;
                    found[exe]=Inspect(exe,shared);
                }
                foreach(var child in Directory.EnumerateDirectories(dir))
                {
                    var d=new DirectoryInfo(child);
                    if ((d.Attributes&FileAttributes.ReparsePoint)!=0 || d.Name.StartsWith('.') ||
                        d.Name.ToLowerInvariant() is "backup" or "备份" or "下载" or "对比测试" or "models" or "model" or "docs" or "data" or "sd" or "serve" or "python" or "downloads" or "terminal" or "cache" or "logs") continue;
                    ScanFolder(child,depth+1);
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) {}
        }
    }

    public static void CheckFiles(RunPlan p)
    {
        if (p.Port is <1 or >65535 || p.Parallel is <1 or >64 || p.ContextK is <2 or >1024 || p.Gpu is <0 or >63)
            throw new ArgumentOutOfRangeException(nameof(p),"端口、上下文、并发或 GPU 编号超出支持范围。");
        if (p.MaxTokens<1 || p.MaxTokens>=p.ContextK*1024)
            throw new ArgumentException("输出上限必须小于每路上下文，请在高级参数中选择自动分配。");
        if(p.Effort is not ("default" or "on" or "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max")||
           p.Engine.Kind=="Basalt"&&p.Effort=="minimal")
            throw new ArgumentException("该版本不支持此启动思考档位，请在运行页重新选择。");
        if (!Regex.IsMatch(p.Alias,@"\A[A-Za-z0-9._-]{1,100}\z")) throw new ArgumentException("模型 ID 仅支持字母、数字、点、短横线或下划线。");
        Require(p.Engine.Path,"引擎主程序");
        if(PackageIssue(p.Engine,p.Engine.Kind=="Strata"?Terminal(p.Engine.Path):null) is string problem)
            throw new InvalidDataException(problem);
        if (!EngineHost.Compatible(p.Model,p.Engine)) throw new ArgumentException("选择的模型包与引擎不匹配。");
        if(p.Engine.Kind=="Gufo")
        {
            Require(p.Model.Path,"GGUF 主权重");
            if(!p.Model.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase) ||
               !Path.GetFileName(p.Engine.Path).Equals("gufo.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 Gufo 与兼容的 GGUF 主权重。");
            if(GufoEngine.HardwareIssue() is string issue) throw new PlatformNotSupportedException(issue);
            _=GufoEngine.Arguments(p);
            return;
        }
        if (p.Vision is not ("off" or "dynamic" or "cpu" or "gpu") || !ModelCapabilities.CacheFormats(p).Contains(p.KV) || p.Draft is not ("auto" or "off" or "mtp" or "dflash2"))
            throw new ArgumentException("图片、缓存或推测解码选项无效。");
        var (extension,exe) = p.Engine.Kind switch {
            "Basalt"=>(".basalt","basalt.exe"),
            "Strata"=>(".strata",IsMain(p)?"strata.exe":"strata-q4-lite.exe"),
            "llama.cpp"=>(".gguf","llama-server.exe"),
            _=>throw new NotSupportedException("当前引擎类型未适配。")
        };
        Require(p.Model.Path,"主权重");
        if (!p.Model.Path.EndsWith(extension,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(p.Engine.Path),exe,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("引擎可执行文件或模型包扩展名不匹配。");
        if(p.Engine.Kind=="Basalt")
        {
            if(p.Vision!="off"&&p.Model.HasEmbeddedVision==false)
                throw new ArgumentException("当前 Basalt 模型未内置视觉权重，请关闭图片理解。");
            if(p.Vision is "cpu" or "gpu")
                Require(Path.Combine(Path.GetDirectoryName(p.Engine.Path)!,"basalt-vision.exe"),"独立视觉编码器，或改用动态 GPU");
        }
        else
        {
            if(p.Vision!="off") Require(p.Model.Vision,"视觉附件，补齐后重试或关闭图片理解");
            if (p.Engine.Kind=="Strata")
            {
                _=StrataModel(p);
                Require(p.Model.Ple,"Strata PLE 权重");
                if (p.KV is not ("int8" or "fp16")) throw new ArgumentException("Strata 缓存请选择 INT8 或 FP16。");
                if (p.Draft=="mtp") Require(p.Model.Mtp,"MTP 权重");
                if (p.Draft=="dflash2") throw new ArgumentException("此 Strata 适配器尚未配置 DFlash2，请选自动或 MTP。");
                if(IsMain(p)) _=RawTokenizer(p.Model);
                else _=Tokenizer(p.Model);
            }
            else if (p.KV=="nvfp4" || p.Draft is "mtp" or "dflash2")
                throw new ArgumentException("llama.cpp 请选 INT8、Q4 或 FP16 缓存，并将推测解码设为自动或关闭。");
        }
    }

    static bool IsMain(RunPlan p)=>Path.GetFileName(p.Engine.Path).Equals("strata.exe",StringComparison.OrdinalIgnoreCase);
    static string RawTokenizer(ModelPack model)
    {
        string dir=Path.GetDirectoryName(model.Path)!;
        foreach(string? folder in new[]{Path.Combine(dir,"tokenizer"),Path.Combine(dir,"tokenizer-hf"),model.Tokenizer,dir})
            if(folder!=null && new[]{"tokenizer.json","tokenizer_config.json","generation_config.json","chat_template.jinja"}
                .All(n=>File.Exists(Path.Combine(folder,n)))) return folder;
        throw new DirectoryNotFoundException("新版 Strata 首次准备需要原始 tokenizer 文件夹及完整配置。仍可单独应用旧版引擎。");
    }

    // Resolve the prepared vocabulary, never ask Strata to export into the original model folder.
    static string Tokenizer(ModelPack pack)
    {
        string dir=Path.GetDirectoryName(pack.Path)!;
        var candidates=new[]{pack.Tokenizer,Path.Combine(dir,"tokenizer-runtime"),Path.Combine(dir,"tokenizer"),dir};
        foreach(string? path in candidates)
            if(path!=null && Directory.Exists(path) && new[]{"vocab.json","merges.txt","token_type.json"}.All(f=>File.Exists(Path.Combine(path,f))))
                return path;
        foreach(string? path in candidates)
            if(path!=null && Directory.Exists(path) && !File.Exists(Path.Combine(path,"vocab.json")) &&
               File.Exists(Path.Combine(path,"tokenizer.json")) && File.Exists(Path.Combine(path,"chat_template.jinja")))
                return path;
        throw new DirectoryNotFoundException("缺少 Strata 分词器，请补齐 tokenizer-runtime，或下载 tokenizer.json 及 chat_template.jinja。");
    }

    static void Require(string? path,string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException("缺少"+label+(path==null?"":"\n"+path));
    }

    // Strata derives feature gates (vision, MTP and parallel scheduling) from
    // its canonical build name. Keep user-facing model IDs as explicit aliases.
    internal static string StrataModel(RunPlan p)
    {
        string name=Path.GetFileName(p.Model.Path);
        var tier=Regex.Match(name,@"(?i)(?:^|[-_. ])(compact|balanced|ultra)(?:[-_. ]|$)");
        if(!tier.Success) throw new NotSupportedException("当前适配器仅支持 Qwen4-35B-A3B 的 Compact、Balanced、Ultra Strata 模型包。");
        return "qwen4-35b-a3b-"+tier.Groups[1].Value.ToLowerInvariant();
    }

    public static EngineCommand Build(RunPlan p,string work)
    {
        CheckFiles(p);
        if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==p.Port))
            throw new InvalidOperationException($"端口 {p.Port} 已被占用，请更换端口或等待原服务退出。");
        try
        {
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){ExclusiveAddressUse=true};
            socket.Bind(new IPEndPoint(IPAddress.Loopback,p.Port));
        }
        catch(SocketException e) { throw new InvalidOperationException($"系统不允许绑定本机端口 {p.Port}，请更换端口。",e); }
        var exe=p.Engine.Path;
        var lib=Path.GetDirectoryName(exe)!;
        work=Directory.CreateDirectory(Path.Combine(work,p.Engine.Kind)).FullName;
        if(p.Engine.Kind=="Gufo") return new(exe,work,work,GufoEngine.Arguments(p),[lib]);
        string Write(string name,object obj)
        {
            var cfg=Path.Combine(work,name+".json");
            File.WriteAllText(cfg+".new",JsonSerializer.Serialize(obj,new JsonSerializerOptions {WriteIndented=true}));
            File.Move(cfg+".new",cfg,true);
            return cfg;
        }
        if (p.Engine.Kind=="Basalt")
        {
            var model=new Dictionary<string,object> {
                ["model"]=p.Model.Path,["alias"]=p.Alias,["gpu"]=p.Gpu,["kv"]=p.KV,
                ["max-context"]=p.ContextK*1024,["max-running"]=p.Parallel,
                ["vision"]=p.Vision=="gpu"?(object)p.Gpu:p.Vision,["fit-max-tokens"]=p.Fit
            };
            if(p.Effort!="default"&&ModelCapabilities.ServerEffort(p))
                model["reasoning-effort"]=p.Effort=="on"?"high":p.Effort;
            if (p.Draft is "mtp" or "dflash2") model["drafter"]=p.Draft;
            if (p.Draft=="off") model["spec"]=0;
            var py=BasaltPython(exe);
            var cfg=Write("modeldock",new {version=2,models=new[]{model},server=new {port=p.Port}});
            var libs = new List<string>{Path.GetDirectoryName(py)!,lib};
            var ffmpeg = Environment.GetEnvironmentVariable("MODELDOCK_FFMPEG_DIR")
                ?? Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "ffmpeg6.0", "shared");
            if(Path.IsPathFullyQualified(ffmpeg) && File.Exists(Path.Combine(ffmpeg,"avformat-63.dll"))) libs.Add(ffmpeg);
            return new(exe,BasaltRoot(exe),work,["serve","--python",py,"--config",cfg,"--host","127.0.0.1"],libs.ToArray());
        }
        if(p.Engine.Kind=="Strata")
        {
            var folder=Terminal(exe)!;
            var py=Path.Combine(folder,"python","python.exe");
            bool main=IsMain(p);
            string tokenizerSource=main?RawTokenizer(p.Model):Tokenizer(p.Model);
            bool convert=!main && !File.Exists(Path.Combine(tokenizerSource,"vocab.json"));
            if(convert) Require(Path.Combine(folder,"tools","strata_tokenizer.py"),"Strata 分词器转换组件");
            var args=new List<string>{"--model",p.Model.Path,"--ple-gguf",p.Model.Ple!,"--max-ctx",(p.ContextK*1024).ToString(),"--kv",p.KV};
            if(p.Vision!="off") args.AddRange(["--vision",p.Model.Vision!]);
            if(p.Vision=="cpu") args.AddRange(["--vision-device","cpu"]);
            var obj=new Dictionary<string,object>{
                ["exe"]=exe,["args"]=args,["cwd"]=work,["tokenizer"]=convert?Path.Combine(work,"tokenizer"):tokenizerSource,
                ["model_name"]=StrataModel(p),["aliases"]=new[]{p.Alias},["arch"]="qwen4exp_q4_lite",["log"]=Path.Combine(work,"strata.log"),
                ["lib_dirs"]=new[]{lib},["gpu"]=p.Gpu,["gpus_asked"]=true,["port"]=p.Port,
                ["parallel"]=p.Parallel,["ui_vision_enabled"]=p.Vision!="off",["fit_max_tokens"]=p.Fit,
                ["drafting"]="off",["backend"]=p.Engine.Backend.Equals("HIP",StringComparison.OrdinalIgnoreCase)?"hip":"cuda"
            };
            if(p.Effort!="default"&&ModelCapabilities.ServerEffort(p))obj["reasoning_effort"]=p.Effort;
            if(p.Draft!="off" && File.Exists(p.Model.Mtp))
            {
                obj["qwen4_mtp"]=p.Model.Mtp!;
                obj["qwen4_mtp_mode"]=p.Draft=="mtp"?"on":"auto";
            }
            else obj["mtp"]=false;
            var cfg=Write(main?"strata-input":"strata",obj);
            if(main)
            {
                var prepared=Path.Combine(work,"strata.json");
                string source=Path.GetFullPath(p.Model.Path);
                string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(source+"\n"+p.Engine.Version)))[..16];
                var cache=Path.Combine(work,"prepared",key);
                return new(py,work,work,["-I","-B","-X","utf8","-c",StrataInstaller.MainLaunch,folder,cfg,cache,
                    Path.Combine(folder,"serve","server.py"),"--engine","strata","--config",prepared,
                    "--host","127.0.0.1","--port",p.Port.ToString(),"--offline"],[lib,Path.GetDirectoryName(py)!]);
            }
            // q4-lite reads image filenames from a narrow-character native API.
            // Both processes share our private CWD. Keep image paths ASCII even
            // if the parent folder uses Chinese. The installed server stays intact.
            string start = "import tempfile,sys,runpy; tempfile.tempdir='tmp'; sys.argv.pop(0); ";
            if(convert)
                start+="sys.path.insert(0,sys.argv.pop(0)); import strata_tokenizer; strata_tokenizer.extract_hf(sys.argv.pop(0),'.',pre='qwen35'); sys.path.pop(0); ";
            start+="runpy.run_path(sys.argv[0],run_name='__main__')";
            var run=new List<string>{"-I","-B","-c",start};
            if(convert) run.AddRange([Path.Combine(folder,"tools"),tokenizerSource]);
            run.AddRange([Path.Combine(folder,"serve","server.py"),"--engine","strata","--config",cfg,"--host","127.0.0.1","--port",p.Port.ToString(),"--offline"]);
            return new(py,work,work,run.ToArray(),[lib,Path.GetDirectoryName(py)!]);
        }
        string kv=p.KV switch{"int8"=>"q8_0","q4"=>"q4_0",_=>"f16"};
        var flags=new List<string>{"-m",p.Model.Path,"--alias",p.Alias,"--host","127.0.0.1","--port",p.Port.ToString(),
            "--metrics","--slots","--parallel",p.Parallel.ToString(),"--ctx-size",checked(p.ContextK*1024*p.Parallel).ToString(),
            "-ctk",kv,"-ctv",kv,"-fa","on"};
        if(p.Gpu>0) flags.AddRange(["--main-gpu",p.Gpu.ToString()]);
        if(ModelCapabilities.ServerEffort(p))
        {
            if(p.Effort is "none" or "on")flags.AddRange(["--reasoning",p.Effort=="on"?"on":"off"]);
            else if(p.Effort!="default")flags.AddRange(["--reasoning-effort",p.Effort]);
            if(p.Vision=="off")flags.Add("--no-mmproj");
        }
        if(p.Vision!="off") flags.AddRange(["--mmproj",p.Model.Vision!]);
        if(p.Vision=="cpu") flags.Add("--no-mmproj-offload");
        return new(exe,work,work,flags.ToArray(),[lib]);
    }
}
