using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

internal static class StrataInstaller
{
    // Since Control 0.1.84, the .strata experts are consumed via a derived
    // dense view. Invoke only the vendor's local conversion functions, with
    // explicit sources, private outputs and network acquisition disabled.
    internal const string MainLaunch="""
import sys,os,json,runpy,tempfile
from pathlib import Path
base,source,cache=map(Path,sys.argv[1:4])
sys.argv=sys.argv[4:]
sys.path.insert(0,str(base))
cfg=json.loads(source.read_text(encoding="utf-8"))
args=cfg["args"]
def opt(key):
    return args[args.index(key)+1] if key in args else None
import setup as control
from strata_control import qwen4_family as Q
build=cfg["model_name"].rsplit("-",1)[-1].capitalize()
files=Q.main_paths(cache,build)
tok={name:Path(cfg["tokenizer"])/name for name in Q.TOKENIZER_FILES}
ple=Path(opt("--ple-gguf"))
vision=Path(opt("--vision")) if opt("--vision") else None
mtp=Path(cfg["qwen4_mtp"]) if cfg.get("qwen4_mtp") else None
cache.mkdir(parents=True,exist_ok=True)
print("[Strata] Preparing private model cache",flush=True)
with control.qwen4_move_no_network():
    result=control.qwen4_main_prepare(files,Path(opt("--model")),ple,tok,mtp,vision,build=build)
if not result["ok"]:
    raise RuntimeError(result.get("message") or "Strata cache preparation failed")
if vision and not result["vision_ok"]:
    raise RuntimeError("Strata vision preparation failed")
if mtp and not result["mtp_ok"]:
    raise RuntimeError("Strata MTP preparation failed")
cfg["tokenizer"]=str(files["pack"]/"tokenizer")
cfg["args"]=Q.main_engine_args(files,ple,ctx=int(opt("--max-ctx")),kv=opt("--kv"),vision=bool(vision),build=build,backend=cfg["backend"])
cfg["env"]=Q.MAIN_ENV
if mtp:
    cfg["qwen4_mtp"]=str(files["mtp_rt"])
if vision:
    reader=Path(cfg["exe"]).with_name("strata-vision.exe")
    device=Q.main_reader_kind(cfg["backend"])
    n=control.qwen4_main_vision_tokens(None,None,device)
    cfg["vision"]=Q.main_vision_section(reader,files,n,gpu=device=="gpu" and opt("--vision-device")!="cpu")
out=Path(sys.argv[sys.argv.index("--config")+1])
tmp=out.with_suffix(".new")
tmp.write_text(json.dumps(cfg),encoding="utf-8")
tmp.replace(out)
tempfile.tempdir="tmp"
runpy.run_path(sys.argv[0],run_name="__main__")
""";
}

public static partial class EngineReleases
{
    // All archive files are written into a new private staging folder. Reject
    // links, device names, absolute paths and ambiguous Windows path segments.
    static string Destination(string root,string name)
    {
        var parts=name.Split('/');
        if(parts.Length>36 || parts.Any(s=>s is "" or "." or ".." || s.EndsWith('.') || s.EndsWith(' ') ||
            s.Length>220 || s.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            Regex.IsMatch(s,@"(?i)^(?:com[1-9]|lpt[1-9]|aux|nul|con|prn)(?:\.|$)")))
            throw new InvalidDataException("安装包包含不安全的路径。");
        return Path.Combine(root,Path.Combine(parts));
    }

    static async Task SaveEntry(Stream input,string path,long size,long budget,CancellationToken ct)
    {
        if(size<0 || size>budget) throw new InvalidDataException("安装包展开后超过大小上限。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
        await input.CopyToAsync(output,ct).ConfigureAwait(false);
        if(output.Length!=size) throw new InvalidDataException("安装文件长度异常。");
    }

    static async Task<long> ExtractTreeAsync(Stream stream,string root,long budget,CancellationToken ct,string? prefix=null)
    {
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read,true);
        if(zip.Entries.Count>20000) throw new InvalidDataException("安装包条目数异常。");
        long bytes=0;
        foreach(var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if(entry.Name.Length==0 && entry.Length==0) continue;
            if((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint)!=0 || ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new InvalidDataException("不接受带链接的安装包。");
            string name=entry.FullName;
            if(prefix!=null)
            {
                if(!name.StartsWith(prefix+"/",StringComparison.Ordinal))
                    throw new InvalidDataException("官方安装包目录结构已变化，请检查版本。");
                name=name[(prefix.Length+1)..];
            }
            string dest=Destination(root,name);
            await using var input=entry.Open();
            await SaveEntry(input,dest,entry.Length,budget-bytes,ct).ConfigureAwait(false);
            bytes+=entry.Length;
        }
        return bytes;
    }

    static string ComponentFolder(string root,string asset) =>
        Path.Combine(root,"components","shapes","q4_lite","engine",asset["strata-q4-lite-".Length..^7]);

    static async Task<long> ExtractStrataAsync(StableRelease release,string asset,string name,Stream stream,string root,long budget,CancellationToken ct)
    {
        if(name==ControlAsset(release.ControlVersion))
            return await ExtractTreeAsync(stream,Path.Combine(root,"terminal",release.ControlVersion!),budget,ct).ConfigureAwait(false);
        string dir=ComponentFolder(root,asset);
        using var gzip=new GZipStream(stream,CompressionMode.Decompress,true);
        using var tar=new TarReader(gzip,true);
        int count=0;
        long bytes=0;
        while(await tar.GetNextEntryAsync(false,ct).ConfigureAwait(false) is { } entry)
        {
            if(++count>4096) throw new InvalidDataException("推理组件条目数异常。");
            if(entry.EntryType==TarEntryType.Directory) continue;
            if(entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException("推理组件中存在非普通文件。");
            await SaveEntry(entry.DataStream??Stream.Null,Destination(dir,entry.Name),entry.Length,budget-bytes,ct).ConfigureAwait(false);
            bytes+=entry.Length;
        }
        return bytes;
    }

    static async Task CheckStrataAsync(StableRelease release,string asset,string root,IProgress<string> progress,CancellationToken ct)
    {
        progress.Report("核对 Strata 引擎、Control 与专用 Python…");
        string folder=ComponentFolder(root,asset);
        string terminal=Path.Combine(root,"terminal",release.ControlVersion!);
        using var info=JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(folder,"engine-component.json"),ct).ConfigureAwait(false));
        using var control=JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(terminal,"BUNDLE.json"),ct).ConfigureAwait(false));
        var data=info.RootElement;
        var bundle=control.RootElement;
        if(data.GetProperty("id").GetString()!="strata-q4-lite" || data.GetProperty("version").GetString()!=release.EngineVersion ||
           data.GetProperty("platform").GetString()!="windows-x86_64" ||
           data.GetProperty("backend").GetString()!=(asset.Contains("-hip-")?"hip":"cuda") ||
           bundle.GetProperty("component").GetString()!="strata-control" ||
           bundle.GetProperty("version").GetString()!=release.ControlVersion || bundle.GetProperty("target").GetString()!="windows-x86_64")
            throw new InvalidDataException("Strata 组件版本或架构不匹配。");
        foreach(var file in data.GetProperty("files").EnumerateArray())
        {
            string path=Destination(folder,file.GetProperty("path").GetString()??"");
            await using var input=File.OpenRead(path);
            if(input.Length!=file.GetProperty("bytes").GetInt64() ||
               !Convert.ToHexString(await SHA256.HashDataAsync(input,ct).ConfigureAwait(false))
                  .Equals(file.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Strata 组件清单校验失败。");
        }
        if(!File.Exists(Path.Combine(folder,"strata.exe")) ||
           new[]{"serve/server.py","python/python.exe","setup.py","strata_control/qwen4_family.py","tools/qwen4_strata_to_gguf.py"}
               .Any(f=>!File.Exists(Path.Combine(terminal,f))))
            throw new InvalidDataException("Strata 推理程序、服务或转换工具不完整。");
    }
}
