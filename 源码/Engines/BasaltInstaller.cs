using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

public static partial class EngineReleases
{
    // The upstream archive does not ship Python or cuBLAS. Use the python.org
    // embeddable distribution and the wheel hashes from the verified uv.lock.
    // No global PATH changes, package manager, setup.py or wheel build scripts.
    static readonly FileSpec Python312=new("python-3.12.10-embed-amd64.zip",11133606,
        "4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3",
        "https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip");
    static readonly FileSpec Cuda13=new("cudart-llama-bin-win-cuda-13.5-x64.zip",426314199,
        "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba",
        "https://github.com/ggml-org/llama.cpp/releases/download/b13368/cudart-llama-bin-win-cuda-13.5-x64.zip");
    // SHA-256 of the two locally verified NVIDIA-signed 13.02 libraries.
    static readonly Dictionary<string,string> KnownBlas=new(){
        ["cublas64_13.dll"]="B5846446F2A151CA24B74B8113D4CA32C52105AD89D4C2F1BC56A4CCFFA9EA61",
        ["cublasLt64_13.dll"]="680561BDC5D8A8C921E9AE974E6B60A6608C9D9FCA8C0FD125E9DA08C5C33FF1"
    };

    static IEnumerable<FileSpec> Wheels(string lockText)
    {
        if(lockText.Length>4*1024*1024) throw new InvalidDataException("Basalt 依赖清单异常。");
        var packages=new Dictionary<string,string>();
        foreach(string block in lockText.Split("[[package]]").Skip(1))
        {
            var id=Regex.Match(block,"(?m)^name = \"([a-z0-9._-]+)\"").Groups[1].Value;
            if(id.Length==0 || !packages.TryAdd(id,block)) throw new InvalidDataException("Basalt 锁定清单格式已变更。");
        }
        var todo=new Queue<string>();
        var seen=new HashSet<string>();
        todo.Enqueue("basalt");
        while(todo.TryDequeue(out string? id))
        {
            if(!seen.Add(id)) continue;
            if(!packages.TryGetValue(id,out var block)||seen.Count>64) throw new InvalidDataException("Basalt 依赖解析失败。");
            var deps=Regex.Match(block,@"(?m)^dependencies = \[([^\]]*)\]").Groups[1].Value;
            foreach(Match match in Regex.Matches(deps,"name = \"([a-z0-9._-]+)\"")) todo.Enqueue(match.Groups[1].Value);
            if(id=="basalt") continue;
            bool found=false;
            foreach(Match match in Regex.Matches(block,
                """url = "(https://files\.pythonhosted\.org/packages/[a-f0-9/]+/([a-zA-Z0-9_.+-]+\.whl))", hash = "sha256:([a-fA-F0-9]{64})", size = (\d+)"""))
            {
                var name=match.Groups[2].Value;
                if(!Regex.IsMatch(name,@"-(?:cp312-cp312-win_amd64|cp3(?:[6-9]|1[0-2])-abi3-win_amd64|(?:py2\.)?py3-none-any)\.whl$")) continue;
                if(!long.TryParse(match.Groups[4].Value,out long size)||size is <=0 or >268435456 || name.Length>172)
                    throw new InvalidDataException("Basalt 依赖大小异常。");
                yield return new(name,size,match.Groups[3].Value,match.Groups[1].Value);
                found=true;
                break;
            }
            if(!found) throw new InvalidDataException($"缺少 {id} 的 Windows x64 Python 3.12 锁定包，未执行源码安装。");
        }
        if(seen.Count<2) throw new InvalidDataException("Basalt 服务依赖清单为空。");
    }

    static async Task<bool> CopyBlasAsync(string root,string bin,CancellationToken ct)
    {
        var locations=Directory.EnumerateDirectories(root,"basalt-v*-windows-x64")
            .Select(folder=>Path.Combine(folder,"bin")).Prepend(Path.Combine(root,"runtime"));
        foreach(string source in locations)
        {
            if(!Directory.Exists(source) || (File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0) continue;
            if(!KnownBlas.Keys.All(name=>File.Exists(Path.Combine(source,name)))) continue;
            bool match=true;
            foreach(var (name,hash) in KnownBlas)
            {
                await using var handle=File.OpenRead(Path.Combine(source,name));
                if(Convert.ToHexString(await SHA256.HashDataAsync(handle,ct).ConfigureAwait(false))!=hash)
                { match=false;break; }
                handle.Position=0;
                await using var dest=new FileStream(Path.Combine(bin,name),FileMode.Create,FileAccess.Write,FileShare.None,65536,true);
                await handle.CopyToAsync(dest,ct).ConfigureAwait(false);
            }
            if(match) return true;
            foreach(string name in KnownBlas.Keys) File.Delete(Path.Combine(bin,name));
        }
        return false;
    }

    static async Task PrepareBasaltAsync(string root,string stage,string target,List<FileSpec> files,IProgress<string> progress,CancellationToken ct)
    {
        string bin=Path.Combine(target,"bin");
        string python=Path.Combine(target,".venv","Scripts");
        string site=Path.Combine(target,".venv","Lib","site-packages");
        if(!File.Exists(Path.Combine(bin,"basalt.exe"))||!File.Exists(Path.Combine(target,"serve","server.py")))
            throw new InvalidDataException("Basalt 官方包缺少程序或服务。");
        string lockText=await File.ReadAllTextAsync(Path.Combine(target,"uv.lock"),ct).ConfigureAwait(false);
        var wheels=Wheels(lockText).ToArray();
        progress.Report("正在准备独立 Python 3.12 和已锁定的服务依赖…");
        long left=2L*1024*1024*1024;
        foreach(var item in wheels.Prepend(Python312))
        {
            await using var stream=await DependencyAsync(item,root,stage,progress,ct).ConfigureAwait(false);
            left-=await ExtractTreeAsync(stream,item==Python312?python:site,left,ct).ConfigureAwait(false);
            files.Add(item);
        }
        await File.WriteAllTextAsync(Path.Combine(python,"python312._pth"),
            "python312.zip\n.\n..\\Lib\\site-packages\n..\\..\n..\\..\\serve\n..\\..\\tools\n",ct).ConfigureAwait(false);
        if(!File.Exists(Path.Combine(python,"python.exe")) || !File.Exists(Path.Combine(site,"numpy","__init__.py")))
            throw new InvalidDataException("Basalt 独立 Python 未安装完整。");
        progress.Report("查找已验证的 cuBLAS 13 运行库…");
        if(!await CopyBlasAsync(root,bin,ct).ConfigureAwait(false))
        {
            progress.Report("准备下载约 407 MiB 的 CUDA 13.5 运行库…");
            await using var runtime=await DependencyAsync(Cuda13,root,stage,progress,ct).ConfigureAwait(false);
            await Expand(runtime,bin,left,false,ct).ConfigureAwait(false);
            files.Add(Cuda13);
        }
        if(!KnownBlas.Keys.All(name=>File.Exists(Path.Combine(bin,name))))
            throw new InvalidDataException("缺少配套 cuBLAS 13 运行库。");
    }

    static async Task<FileStream> DependencyAsync(FileSpec item,string root,string stage,IProgress<string> progress,CancellationToken ct)
    {
        string path=Path.Combine(root,item.Name);
        if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
        {
            path=Path.Combine(stage,item.Name);
            await Download(item,path,progress,ct).ConfigureAwait(false);
        }
        var file=File.OpenRead(path);
        try
        {
            if(file.Length!=item.Size ||
               !Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false)).Equals(item.Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(item.Name+" 与官方摘要不符，未安装。");
            file.Position=0;
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
