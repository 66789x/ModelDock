using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

public sealed record StableRelease(string Kind,string Version,string Url, string[] Assets)
{
    // Strata suite, Terminal and inference binaries use separate version series.
    // llama.cpp's Windows binaries are identified by their b* build.
    public string? ControlVersion {get;init;}
    public string? EngineVersion {get;init;}
    public string? BuildVersion {get;init;}
    internal IReadOnlyDictionary<string,long>? DownloadSizes {get;init;}
}

public static partial class EngineReleases
{
    const string LlamaRepo="ggml-org/llama.cpp";
    const string GufoRepo="gufo-org/gufo";
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        { Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=8*1024*1024 };
    static readonly Regex Build=new(@"\Ab[0-9]{3,10}\z",RegexOptions.CultureInvariant);
    static readonly Regex Supported=new(@"\Allama-(b[0-9]{3,10})-bin-win-(cpu|vulkan|cuda-\d{1,2}\.\d{1,2})-x64\.zip\z",RegexOptions.CultureInvariant);
    static readonly Regex GufoZip=new(@"\Agufo-(v[0-9]+\.[0-9]+\.[0-9]+)-windows-x86_64\.zip\z",RegexOptions.CultureInvariant);
    static readonly Regex BasaltZip=new(@"\Abasalt-(v[0-9]+\.[0-9]+\.[0-9]+)-windows-x64\.zip\z",RegexOptions.CultureInvariant);
    static readonly Regex StrataTar=new(@"\Astrata-q4-lite-(\d+(?:\.\d+){2,3})-windows-x86_64-(cuda-cuda1[23]|hip-(?:rdna2|rdna3|rx9070|strixpoint))\.tar\.gz\z",RegexOptions.CultureInvariant);
    static string ControlAsset(string? version) => $"strata-control-{version}-windows-x86_64.zip";
    static readonly Regex ZipName=new(@"\A[A-Za-z0-9_.+-]+\.zip\z",RegexOptions.CultureInvariant);
    static readonly Regex Hash=new(@"\Asha256:([a-fA-F0-9]{64})\z",RegexOptions.CultureInvariant);
    sealed record FileSpec(string Name,long Size,string Hash,string Url);
    sealed record Publication(StableRelease Release,Dictionary<string,FileSpec> Files);

    public static async Task<StableRelease> LatestAsync(string kind,CancellationToken ct)
        => (await Metadata(kind,ct).ConfigureAwait(false)).Release;

    public static string Describe(StableRelease remote,EngineInfo local)
    {
        if(remote.Kind!=local.Kind) return "引擎不匹配";
        if(local.Issue!=null) return "组件不完整";
        const string unknown="请核对版本";
        static int? Compare(string? cloud,string? installed)
        {
            if(!Version.TryParse(cloud?.TrimStart('v','V'),out var latest) ||
               !Version.TryParse(installed?.TrimStart('v','V'),out var current)) return null;
            return latest.CompareTo(current);
        }
        static string Label(int? direction) => direction switch {
            >0=>"有可用更新", <0=>"本地版本较新", 0=>"已是最新版", _=>unknown
        };
        if(remote.Kind=="Strata")
        {
            var terminal=Regex.Match(local.Note??"", @"\bTerminal\s+v?(\d+(?:\.\d+){2,3})(?![\w.-])").Groups[1].Value;
            int? engine=Compare(remote.EngineVersion,local.Version);
            int? control=Compare(remote.ControlVersion,terminal);
            if(engine>0 || control>0) return "组件有更新";
            if(engine==null || control==null) return "请核对组件";
            return Label(Math.Min(engine.Value,control.Value));
        }
        if(remote.Kind=="llama.cpp")
        {
            if(remote.BuildVersion is not { } build || !Build.IsMatch(build) || !Build.IsMatch(local.Version)) return unknown;
            return Label(long.Parse(build[1..]).CompareTo(long.Parse(local.Version[1..])));
        }
        return Label(Compare(remote.Version,local.Version));
    }

    static string? Component(JsonElement root,string pattern)
    {
        Version? highest=null;
        foreach(var asset in root.GetProperty("assets").EnumerateArray())
        {
            var m=Regex.Match(asset.GetProperty("name").GetString()??"",pattern,RegexOptions.CultureInvariant);
            if(m.Success && Version.TryParse(m.Groups[1].Value,out var v) && (highest==null || v>highest))
                highest=v;
        }
        return highest?.ToString();
    }

    static HttpRequestMessage Request(Uri uri)
    {
        var req=new HttpRequestMessage(HttpMethod.Get,uri);
        req.Headers.UserAgent.ParseAdd("ModelDock/1.0");
        return req;
    }

    static async Task<JsonDocument> Fetch(string repo,string suffix,CancellationToken ct)
    {
        using var req=Request(new Uri("https://api.github.com/repos/"+repo+"/releases/"+suffix));
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        req.Headers.CacheControl=new(){NoCache=true};
        using var result=await Http.SendAsync(req,ct).ConfigureAwait(false);
        if(result.StatusCode==HttpStatusCode.TooManyRequests || (result.StatusCode==HttpStatusCode.Forbidden &&
           result.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining) && remaining.Contains("0")))
            throw new HttpRequestException("GitHub 检查次数已达上限，请稍后重试。");
        result.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }

    static async Task<Publication> Metadata(string kind,CancellationToken ct)
    {
        string repo=kind switch {"Basalt"=>"jesdga95/basalt","Strata"=>"Niko1221/Strata","llama.cpp"=>LlamaRepo,"Gufo"=>GufoRepo,
            _=>throw new NotSupportedException("该引擎暂未配置官方更新来源。")};
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var top=await Fetch(repo,"latest",timer.Token).ConfigureAwait(false);
            var root=top.RootElement;
            if(root.GetProperty("prerelease").GetBoolean() || root.GetProperty("draft").GetBoolean())
                throw new InvalidDataException("未找到正式发布的稳定版。");
            string tag=root.GetProperty("tag_name").GetString()??"";
            if(!Regex.IsMatch(tag,@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,79}\z"))
                throw new InvalidDataException("官方版本号不符合预期。");
            string releaseUrl=$"https://github.com/{repo}/releases/tag/{tag}";
            string version=tag;
            string? controlVersion=null, engineVersion=null, buildVersion=null;
            var files=new Dictionary<string,FileSpec>(StringComparer.Ordinal);
            if (kind is "Gufo" or "Basalt") AddAssets(root,tag);
            else if (kind=="Strata")
            {
                controlVersion=Component(root,@"\Astrata-control-(\d+(?:\.\d+){2,3})-windows-x86_64\.zip\z");
                engineVersion=Component(root,@"\Astrata-q4-lite-(\d+(?:\.\d+){2,3})-windows-x86_64-[a-zA-Z0-9_.-]+\.tar\.gz\z");
                AddAssets(root,tag);
            }
            else if (repo==LlamaRepo)
            {
                // Stable v* releases link a specific b* build. Do not use an arbitrary
                // nightly: it may be newer, but isn't the stability checkpoint.
                if(!Build.IsMatch(tag))
                {
                    var body=root.GetProperty("body").GetString()??"";
                    var linked=Regex.Match(body,@"(?im)^\s*\*{0,2}Nightly build:\*{0,2}\s*\[(b[0-9]{3,10})\]\(https://github\.com/ggml-org/llama\.cpp/releases/tag/\1\)");
                    if(linked.Success)
                    {
                        string build=linked.Groups[1].Value;
                        using var related=await Fetch(repo,"tags/"+build,timer.Token).ConfigureAwait(false);
                        if(related.RootElement.GetProperty("tag_name").GetString()!=build ||
                           related.RootElement.GetProperty("draft").GetBoolean())
                            throw new InvalidDataException("稳定版关联的构建不一致。");
                        AddAssets(related.RootElement,build);
                        version+=" · "+build;
                        buildVersion=build;
                    }
                }
                else { AddAssets(root,tag); buildVersion=tag; }
            }
            var names=files.Keys.Where(x=>GufoZip.IsMatch(x) || BasaltZip.IsMatch(x) ||
                StrataTar.IsMatch(x) && files.ContainsKey(ControlAsset(controlVersion)) ||
                Supported.IsMatch(x) && (!x.Contains("-cuda-") ||
                files.ContainsKey(RuntimeAsset(x)))).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            return new(new(kind,version,releaseUrl,names){
                ControlVersion=controlVersion, EngineVersion=engineVersion, BuildVersion=buildVersion,
                DownloadSizes=names.ToDictionary(x=>x,x=>kind switch {
                    "Basalt"=>0L, // locked Python wheel sizes and local CUDA availability are only known at install time
                    "Strata"=>files[x].Size+files[ControlAsset(controlVersion)].Size,
                    "llama.cpp" when x.Contains("-cuda-")=>files[x].Size+files[RuntimeAsset(x)].Size,
                    _=>files[x].Size
                })
            },files);

            void AddAssets(JsonElement tagged,string build)
            {
                foreach(var item in tagged.GetProperty("assets").EnumerateArray())
                {
                    string name=item.GetProperty("name").GetString()??"";
                    if(kind=="Strata")
                    {
                        if(name!=ControlAsset(controlVersion) &&
                            (!StrataTar.IsMatch(name) || StrataTar.Match(name).Groups[1].Value!=engineVersion)) continue;
                    }
                    else if(!ZipName.IsMatch(name)) continue;
                    else if(kind=="Basalt")
                    {
                        if(name!="basalt-"+build+"-windows-x64.zip" || !BasaltZip.IsMatch(name)) continue;
                    }
                    else if(repo==GufoRepo)
                    {
                        if(name!="gufo-"+build+"-windows-x86_64.zip" || !GufoZip.IsMatch(name)) continue;
                    }
                    else if(!name.StartsWith("llama-"+build+"-bin-win-",StringComparison.Ordinal) &&
                        !name.StartsWith("cudart-llama-bin-win-cuda-",StringComparison.Ordinal)) continue;
                    if(!item.TryGetProperty("digest",out var digest)) continue;
                    var hash=Hash.Match(digest.GetString()??"");
                    long size=item.GetProperty("size").GetInt64();
                    string url=$"https://github.com/{repo}/releases/download/{build}/{name}";
                    if(!hash.Success || size is <=0 or >2147483648 || item.GetProperty("browser_download_url").GetString()!=url) continue;
                    files.Add(name,new(name,size,hash.Groups[1].Value,url));
                }
            }
        }
        catch(OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("GitHub 更新检查超时。"); }
    }

    static string RuntimeAsset(string name) => "cudart-llama-bin-win-"+Supported.Match(name).Groups[2].Value+"-x64.zip";

    public static long DownloadBytes(StableRelease release,string asset)
        => release.DownloadSizes?.GetValueOrDefault(asset)??0;

    public static string InstallFolder(StableRelease release,string asset,string engineRoot,bool directFolder=false)
    {
        if(!Path.IsPathFullyQualified(engineRoot)) throw new ArgumentException("请选择独立的引擎目录。");
        var name=release.Kind switch
        {
            "llama.cpp" when Supported.Match(asset) is {Success:true} m=>m.Groups[1].Value+"-"+m.Groups[2].Value,
            "Gufo" when GufoZip.Match(asset) is {Success:true} g=>g.Groups[1].Value,
            "Basalt" when BasaltZip.IsMatch(asset)=>Path.GetFileNameWithoutExtension(asset),
            "Strata" when StrataTar.Match(asset) is {Success:true} st && Regex.IsMatch(release.Version,@"\Av?\d+(?:\.\d+){2,3}\z")
                =>"strata-"+release.Version+"-"+st.Groups[2].Value,
            _=>throw new ArgumentException("请选择官方 Windows x64 版本。")
        };
        return Path.GetFullPath(Path.Combine(engineRoot,directFolder?"":release.Kind,name));
    }

    public static Task<string> InstallAsync(StableRelease release,string asset,string engineRoot,IProgress<string> progress,CancellationToken ct,bool directFolder=false)
        => InstallAsync(release.Kind,release,asset,engineRoot,progress,ct,directFolder);

    public static Task<string> InstallLlamaAsync(StableRelease release,string asset,string engineRoot,IProgress<string> progress,CancellationToken ct)
        => InstallAsync("llama.cpp",release,asset,engineRoot,progress,ct);

    public static Task<string> InstallGufoAsync(StableRelease release,string asset,string engineRoot,IProgress<string> progress,CancellationToken ct)
        => InstallAsync("Gufo",release,asset,engineRoot,progress,ct);

    static async Task<string> InstallAsync(string kind,StableRelease release,string asset,string engineRoot,IProgress<string> progress,CancellationToken ct,bool directFolder=false)
    {
        bool gufo=kind=="Gufo";
        if(release.Kind!=kind) throw new ArgumentException($"请选择受支持的 {kind} Windows x64 官方包。");
        string target=InstallFolder(release,asset,engineRoot,directFolder);
        string targetRoot=Path.GetDirectoryName(target)!;
        progress.Report("复核版本、官方地址和 SHA-256…");
        var current=await Metadata(kind,ct).ConfigureAwait(false);
        if(current.Release.Version!=release.Version || current.Release.Url!=release.Url || !current.Release.Assets.Contains(asset))
            throw new InvalidDataException("可用构建已变化，请重新检查更新。");
        var requested=new List<FileSpec>{current.Files[asset]};
        if(kind=="llama.cpp" && asset.Contains("-cuda-")) requested.Add(current.Files[RuntimeAsset(asset)]);
        if(kind=="Strata") requested.Add(current.Files[ControlAsset(current.Release.ControlVersion)]);
        if(Directory.Exists(target) || File.Exists(target)) throw new IOException("目标版本已存在，保留原目录。");
        Directory.CreateDirectory(targetRoot);
        if((File.GetAttributes(targetRoot)&FileAttributes.ReparsePoint)!=0)
            throw new IOException($"{kind} 目录是链接，未写入。请选择独立的引擎目录。");
        string stage=Path.Combine(targetRoot,".install-"+Guid.NewGuid().ToString("N"));
        string unpacked=Path.Combine(stage,"payload");
        Directory.CreateDirectory(unpacked);
        try
        {
            long budget=5L*1024*1024*1024;
            foreach(var file in requested)
            {
                string path=Path.Combine(stage,file.Name);
                // Also accept a separately downloaded official archive after a fresh
                // metadata check. Hold the same read-only handle through extraction.
                var local=Path.Combine(targetRoot,file.Name);
                if(File.Exists(local) && (File.GetAttributes(local)&FileAttributes.ReparsePoint)==0)
                    path=local;
                else await Download(file,path,progress,ct).ConfigureAwait(false);
                await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);
                if(path==local)
                {
                    progress.Report("校验本地官方包 "+file.Name);
                    if(stream.Length!=file.Size || !Convert.ToHexString(await SHA256.HashDataAsync(stream,ct).ConfigureAwait(false))
                        .Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("本地压缩包与官方 SHA-256 不符，请移走后重试。");
                    stream.Position=0;
                }
                progress.Report("已通过 SHA-256，解压 "+file.Name);
                budget-=kind switch
                {
                    "Strata"=>await ExtractStrataAsync(current.Release,asset,file.Name,stream,unpacked,budget,ct).ConfigureAwait(false),
                    "Basalt"=>await ExtractTreeAsync(stream,unpacked,budget,ct,Path.GetFileNameWithoutExtension(file.Name)).ConfigureAwait(false),
                    _=>await Expand(stream,unpacked,budget,gufo,ct).ConfigureAwait(false)
                };
            }
            if(kind=="Basalt") await PrepareBasaltAsync(targetRoot,stage,unpacked,requested,progress,ct).ConfigureAwait(false);
            else if(kind=="Strata") await CheckStrataAsync(current.Release,asset,unpacked,progress,ct).ConfigureAwait(false);
            else if(gufo) GufoEngine.CheckPackage(unpacked);
            else if(!File.Exists(Path.Combine(unpacked,"llama-server.exe"))) throw new InvalidDataException("官方包未包含 llama-server.exe。");
            if(kind=="llama.cpp" && requested.Count==2 && (!Directory.EnumerateFiles(unpacked,"cudart*.dll").Any() ||
                !Directory.EnumerateFiles(unpacked,"cublas*.dll").Any()))
                throw new InvalidDataException("CUDA 补充包缺少 cuBLAS 或 CUDA Runtime。");
            await File.WriteAllTextAsync(Path.Combine(unpacked,"ModelDock.release.json"),JsonSerializer.Serialize(new{
                source=release.Url,version=release.Version,assets=requested
            },new JsonSerializerOptions{WriteIndented=true}),ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Directory.Move(unpacked,target);
            return target;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            throw new TimeoutException("引擎包下载超时，原有引擎保持不变。");
        }
        finally
        {
            try { Directory.Delete(stage,true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { progress.Report("有临时文件未清理，请检查 "+stage); }
        }
    }

    static async Task Download(FileSpec file,string path,IProgress<string> progress,CancellationToken ct)
    {
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(TimeSpan.FromMinutes(50));
        var uri=new Uri(file.Url);
        for(int i=0;i<4;i++)
        {
            using var request=Request(uri);
            using var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timer.Token).ConfigureAwait(false);
            if((int)response.StatusCode is >=300 and <=399)
            {
                if(response.Headers.Location is not { } next || !Uri.TryCreate(uri,next,out var resolved) ||
                   resolved.Scheme!="https" || resolved.Port!=443 || resolved.UserInfo.Length!=0 ||
                   resolved.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("拒绝非 GitHub 官方下载地址。");
                uri=resolved;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if(response.StatusCode!=HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is long expected && expected!=file.Size)
                throw new InvalidDataException("包长度与官方清单不一致。");
            await using var input=await response.Content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false);
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[128*1024];
            long received=0,previous=-1;
            while(true)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(timer.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                int n=await input.ReadAsync(buffer.AsMemory(),timeout.Token).ConfigureAwait(false);
                if(n==0) break;
                received+=n;
                if(received>file.Size) throw new InvalidDataException("超出官方包长度。");
                hash.AppendData(buffer,0,n);
                await output.WriteAsync(buffer.AsMemory(0,n),timer.Token).ConfigureAwait(false);
                long percent=received*100/file.Size;
                if(percent!=previous) progress.Report($"{file.Name}　{percent}%");
                previous=percent;
            }
            if(received!=file.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()),file.Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("文件长度或 SHA-256 校验失败，原引擎保持不变。");
            return;
        }
        throw new IOException("下载重定向次数过多。");
    }

    // llama.cpp needs a flat server directory. Gufo needs its original kernel
    // tree. Validate every path segment before making any directories on disk.
    static async Task<long> Expand(Stream archive,string folder,long limit,bool gufo,CancellationToken ct)
    {
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        if(zip.Entries.Count>4096) throw new InvalidDataException("压缩包文件数异常。");
        long bytes=0;
        int files=0;
        byte[] buffer=new byte[131072];
        foreach(var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string name=entry.Name;
            bool runtime=name.Equals("llama-server.exe",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
            bool license=name.StartsWith("LICENSE",StringComparison.OrdinalIgnoreCase) || name.StartsWith("NOTICE",StringComparison.OrdinalIgnoreCase);
            if(!gufo && !runtime && !license) continue;
            if(name.Length==0 && entry.Length==0) continue;
            var parts=gufo?entry.FullName.Split('/'):[name];
            if(parts.Length>12 || parts.Any(part=>!Regex.IsMatch(part,@"\A[a-zA-Z0-9_+-][a-zA-Z0-9._+-]{0,175}\z") || part.EndsWith('.') ||
                Regex.IsMatch(part,@"(?i)^(?:com[1-9]|lpt[1-9]|aux|nul|con|prn)(?:\.|$)")) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint)!=0 || ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
                throw new InvalidDataException("拒绝异常压缩条目。");
            if(entry.Length>limit-bytes) throw new InvalidDataException("解压内容过大。");
            string dest=Path.Combine(folder,Path.Combine(parts));
            if(gufo) Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            else if(license && File.Exists(dest)) dest=Path.Combine(folder,$"notice-{files}-{name}.txt");
            await using var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            await using var input=entry.Open();
            long written=0;
            while(true)
            {
                int n=await input.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
                if(n==0) break;
                written+=n;
                if(written>entry.Length) throw new InvalidDataException("压缩条目长度异常。");
                await output.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);
            }
            if(written!=entry.Length) throw new InvalidDataException("解压条目不完整。");
            bytes+=written; files++;
        }
        return bytes;
    }
}
