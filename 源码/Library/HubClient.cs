using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

internal record Repository(string Id,string[] Tags,long Downloads,long Likes,double Trend,bool Gated,DateTime? Created,DateTime? Modified)
{
    public string License=>Tags.FirstOrDefault(t=>t.StartsWith("license:"))?[8..]??"许可见模型卡";
    public string Search=>Id+" "+string.Join(' ',Tags);
    public string Engine=>Search.Contains("basalt",StringComparison.OrdinalIgnoreCase)?"Basalt":
        Search.Contains("strata",StringComparison.OrdinalIgnoreCase)?"Strata":Search.Contains("gguf",StringComparison.OrdinalIgnoreCase)?"llama.cpp":"待检查";
}
internal sealed record HubPage(Repository[] Rows,string? Cursor,DateTimeOffset FetchedAt);
internal record HubFile(string Name,long Size,string? Sha256,string? BlobId,string? RemoteName=null)
{
    public bool HasDigest=>Sha256!=null||BlobId!=null;
}
internal record HubManifest(Repository Repo,string Revision,HubFile[] Files)
{
    // This model card explicitly maps one shared n-gram table to the missing second shard.
    // https://huggingface.co/ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF#available-files
    internal const string SharedTableRepo="ISTA-DASLab/Qwen4-35B-A3B-GSQ-RCO-GGUF";
    private static bool IsTable(string source)=>source is
        "ngram/Qwen4-35B-A3B-ngram-BF16.gguf" or "ngram/Qwen4-35B-A3B-ngram-Q8_0.gguf";
    internal HubFile[] SharedTables=>Repo.Id==SharedTableRepo?
        Files.Where(x=>IsTable(x.Name)).OrderByDescending(x=>x.Size).ToArray():Array.Empty<HubFile>();
    internal static bool SharedShard(string id,string primary,HubFile part)=>
        id==SharedTableRepo&&part.RemoteName!=null&&IsTable(part.RemoteName)&&
        Regex.IsMatch(primary,@"\AQwen4-35B-A3B-GSQ-RCO-[A-Z0-9_]+-00001-of-00002\.gguf\z")&&
        part.Name==primary.Replace("-00001-of-","-00002-of-");
    public HubFile[] Choices=>Files.Where(x=>ModelIndex.Weight(x.Name)&&!ModelIndex.Auxiliary(x.Name)&&
       !Regex.IsMatch(x.Name,@"(?i)-(?!(00001)-)\d{5}-of-\d{5}\.(gguf|basalt)$"))
       .OrderBy(x=>x.Size).ToArray();

    // Pick matching accessories for a package, without grabbing unrelated quantizations.
    public HubFile[] Bundle(HubFile primary,HubFile? table=null)
    {
        List<HubFile> parts=new();
        string[] names=ModelIndex.ShardNames(primary.Name);
        if(names.Length==0)throw new InvalidDataException("无法识别分卷数。");
        if(names.Length==1)parts.Add(primary);
        else
        {
            var byName=Files.ToDictionary(f=>f.Name,StringComparer.Ordinal);
            foreach(var n in names)
            {
                if(byName.TryGetValue(n,out var part)){parts.Add(part);continue;}
                if(names.Length==2&&n==names[1]&&Repo.Id==SharedTableRepo)
                {
                    var shared=SharedTables;
                    var source=table==null?shared.FirstOrDefault():shared.FirstOrDefault(x=>x==table);
                    if(source!=null)
                    {
                        var mapped=source with{Name=n,RemoteName=source.Name};
                        if(SharedShard(Repo.Id,primary.Name,mapped)){parts.Add(mapped);continue;}
                    }
                }
                throw new InvalidDataException("仓库缺少分卷 "+n);
            }
        }
        var same=Files.Where(x=>Path.GetDirectoryName(x.Name)==Path.GetDirectoryName(primary.Name)).ToList();
        if(primary.Name.EndsWith(".strata",StringComparison.OrdinalIgnoreCase))
        {
            foreach(var flag in new Func<string,bool>[]{ModelIndex.PleFile,ModelIndex.VisionFile,ModelIndex.MtpFile})
            {
                var part=same.Where(x=>flag(x.Name)&&(x.Name.EndsWith(".strata",StringComparison.OrdinalIgnoreCase)||
                        ModelIndex.PleFile(x.Name)&&x.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(x=>x.Name.Contains("PLE-Q4",StringComparison.OrdinalIgnoreCase)||x.Name.Contains("MTP-ptq",StringComparison.OrdinalIgnoreCase))
                    .ThenBy(x=>x.Size).FirstOrDefault();
                if(part!=null)parts.Add(part);
            }
            parts.AddRange(Files.Where(x=>Regex.IsMatch(x.Name,@"^tokenizer/[\w.-]+\.(json|jinja|model|txt)$",RegexOptions.IgnoreCase)));
        }
        else if(primary.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
        {
            var projections=Files.Where(x=>x.Name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)&&ModelIndex.VisionFile(x.Name)).ToArray();
            var match=projections.FirstOrDefault(x=>x.Name.Contains(Path.GetFileNameWithoutExtension(primary.Name),StringComparison.OrdinalIgnoreCase));
            if(match!=null||projections.Length==1)parts.Add(match??projections[0]);
        }
        return parts.DistinctBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

internal sealed class HubClient:IDisposable
{
    private readonly HttpClient client;
    internal HubClient(HttpMessageHandler? handler=null)
    {
        client=new HttpClient(handler??new SocketsHttpHandler
        {
            AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(15),
            PooledConnectionLifetime=TimeSpan.FromMinutes(8)
        }){ Timeout=TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ModelDock/1.2");
    }
    public void Dispose()=>client.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags,Type;
        public IntPtr TargetName,Comment;
        public long Written;
        public uint Size;
        public IntPtr Blob;
        public uint Persist,Count;
        public IntPtr Attributes,Alias,UserName;
    }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern bool CredReadW(string target,uint type,uint flags,out IntPtr ptr);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr p);

    private static AuthenticationHeaderValue ReadCredential()
    {
        if(!CredReadW("HuggingFace.ReadOnly.Download",1,0,out var ptr))
            throw new UnauthorizedAccessException("此文件需要访问权限，未能读取 Windows 凭据 HuggingFace.ReadOnly.Download。");
        try
        {
            var cred=Marshal.PtrToStructure<Credential>(ptr);
            if(cred.Size<1||cred.Size>4096||cred.Blob==IntPtr.Zero)throw new InvalidDataException("凭据内容无效。");
            byte[] data=new byte[cred.Size];
            try
            {
                Marshal.Copy(cred.Blob,data,0,data.Length);
                string token=Encoding.UTF8.GetString(data).TrimEnd('\0').Trim();
                if(!Regex.IsMatch(token,@"\A[A-Za-z0-9._-]+\z"))throw new InvalidDataException("下载凭据格式无效。");
                return new AuthenticationHeaderValue("Bearer",token);
            }
            finally{CryptographicOperations.ZeroMemory(data);}
        }
        finally{CredFree(ptr);}
    }

    private static bool IsHf(Uri url)=>url.Host=="huggingface.co"&&url.IsDefaultPort;
    private static bool Allowed(Uri url)=>url.Scheme=="https"&&url.IsDefaultPort&&url.UserInfo.Length==0&&
        (IsHf(url)||url.Host.EndsWith(".huggingface.co",StringComparison.OrdinalIgnoreCase)||
         url.Host.EndsWith(".hf.co",StringComparison.OrdinalIgnoreCase));
    internal async Task<HttpResponseMessage> GetAsync(Uri url,long offset,bool restricted,CancellationToken ct)
    {
        bool auth=false;
        for(int i=0;i<8;i++)
        {
            if(!Allowed(url))throw new IOException("下载来源不受信任，已停止跳转。");
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            if(auth&&IsHf(url))request.Headers.Authorization=ReadCredential();
            if(offset>0)request.Headers.Range=new RangeHeaderValue(offset,null);
            var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.IsSuccessStatusCode)return response;
            using(response)
            {
                if((int)response.StatusCode is >=300 and <=399&&response.Headers.Location is { } link)
                {
                    url=new Uri(url,link);
                    auth=false; // Never forward Authorization, including to a signed Xet/CDN URL.
                    continue;
                }
                if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    if(restricted&&!auth&&IsHf(url)){auth=true;continue;}
                    throw new UnauthorizedAccessException(auth?"下载凭据被拒，请检查只读权限和模型申请状态。":"访问受限，请检查仓库地址和申请状态。");
                }
                if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable)
                    throw new IOException("服务端拒绝该续传位置，请重新建立下载任务。");
                throw new HttpRequestException("Hugging Face 返回 HTTP "+(int)response.StatusCode);
            }
        }
        throw new IOException("下载跳转次数过多。");
    }

    internal static string? NextCursor(HttpResponseMessage response)
    {
        // Never follow Link destinations. Extract only the cursor and rebuild our own official URL.
        if(!response.Headers.TryGetValues("Link",out var links))return null;
        foreach(string link in links)
        foreach(Match match in Regex.Matches(link,@"<([^>]+)>\s*;\s*rel=""?next\b",RegexOptions.IgnoreCase))
        {
            if(!Uri.TryCreate(match.Groups[1].Value,UriKind.Absolute,out var uri)||!IsHf(uri)||!Allowed(uri)||
                !uri.AbsolutePath.Equals("/api/models",StringComparison.Ordinal))continue;
            foreach(string item in uri.Query.TrimStart('?').Split('&'))
            {
                if(!item.StartsWith("cursor=",StringComparison.Ordinal))continue;
                string value=Uri.UnescapeDataString(item[7..].Replace("+"," "));
                if(value.Length is >0 and <=4096&&!value.Any(char.IsControl))return value;
            }
        }
        return null;
    }
    private async Task<JsonDocument> JsonAsync(string api,bool restricted,CancellationToken ct,Action<string?>? cursor=null)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        using var response=await GetAsync(new Uri("https://huggingface.co/api/models"+api),0,restricted,timeout.Token).ConfigureAwait(false);
        cursor?.Invoke(NextCursor(response));
        await response.Content.LoadIntoBufferAsync(24*1024*1024,timeout.Token).ConfigureAwait(false);
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
    }
    private static string? Value(JsonElement item,string key)=>item.TryGetProperty(key,out var p)?p.GetString():null;
    private static long Number(JsonElement item,string key)=>item.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.Number&&p.TryGetInt64(out long n)?n:0;
    private static DateTime? Date(JsonElement item,string key)=>DateTime.TryParse(Value(item,key),out var time)?time:null;
    private static Repository Describe(JsonElement value)
    {
        string id=Value(value,"id")??throw new InvalidDataException("未返回仓库名。");
        CheckRepo(id);
        string[] tags=value.TryGetProperty("tags",out var list)&&list.ValueKind==JsonValueKind.Array?
            list.EnumerateArray().Select(x=>x.GetString()??"").ToArray():Array.Empty<string>();
        return new(id,tags,Number(value,"downloads"),Number(value,"likes"),
            value.TryGetProperty("trendingScore",out var score)&&score.ValueKind==JsonValueKind.Number?score.GetDouble():0,
            value.TryGetProperty("gated",out var gate)&&gate.ValueKind is JsonValueKind.True or JsonValueKind.String,
            Date(value,"createdAt"),Date(value,"lastModified"));
    }
    internal static void CheckRepo(string id)
    {
        if(!Regex.IsMatch(id,@"\A[\w-][\w.-]{0,95}(/[\w-][\w.-]{0,95})?\z")||id.Contains(".."))
            throw new InvalidDataException("请输入正确的 Hugging Face 仓库名。");
    }
    internal static string Normalize(string q)
    {
        q=q.Trim();
        if(Uri.TryCreate(q,UriKind.Absolute,out var uri))
        {
            if(!IsHf(uri)||uri.Scheme!="https")throw new ArgumentException("仅支持 Hugging Face 官方仓库链接。");
            q=string.Join('/',uri.AbsolutePath.Trim('/').Split('/').Take(2));
        }
        return q;
    }
    internal async Task<Repository[]> SearchAsync(string query,string sort,CancellationToken ct)
        =>(await SearchPageAsync(query,sort,null,ct).ConfigureAwait(false)).Rows;
    internal async Task<HubPage> SearchPageAsync(string query,string sort,string? cursor,CancellationToken ct)
    {
        query=Normalize(query);
        if(query.Contains('/'))
            return new([(await FetchAsync(query,ct).ConfigureAwait(false)).Repo],null,DateTimeOffset.UtcNow);
        string[] expand={"downloads","likes","tags","trendingScore","gated","createdAt","lastModified"};
        string api="?limit=150&sort="+Uri.EscapeDataString(sort)+"&search="+Uri.EscapeDataString(query)+
            string.Concat(expand.Select(x=>"&expand%5B%5D="+x));
        if(!string.IsNullOrEmpty(cursor))api+="&cursor="+Uri.EscapeDataString(cursor);
        string? next=null;
        using var doc=await JsonAsync(api,false,ct,value=>next=value).ConfigureAwait(false);
        var rows=doc.RootElement.EnumerateArray().Take(150).Select(Describe).ToArray();
        return new(rows,rows.Length==0||next==cursor?null:next,DateTimeOffset.UtcNow);
    }

    // Immutable revisions remain pinned in queued downloads even after these short-lived entries expire.
    private readonly Dictionary<string,(DateTimeOffset time, HubManifest value)> manifests=new(StringComparer.OrdinalIgnoreCase);
    internal void InvalidateManifests(){lock(manifests)manifests.Clear();}
    internal async Task<HubManifest> FetchAsync(string id,CancellationToken ct)
    {
        CheckRepo(id);
        ct.ThrowIfCancellationRequested();
        lock(manifests)
        {
            if(manifests.TryGetValue(id,out var cached)&&DateTimeOffset.UtcNow-cached.time<TimeSpan.FromMinutes(5))
                return cached.value;
        }
        using var doc=await JsonAsync("/"+id+"?blobs=true",true,ct).ConfigureAwait(false);
        var root=doc.RootElement;
        string sha=Value(root,"sha")??"";
        if(!Regex.IsMatch(sha,"^[0-9a-f]{40}$"))throw new InvalidDataException("缺少仓库修订号。");
        List<HubFile> files=new();
        if(root.TryGetProperty("siblings",out var entries))
        {
            foreach(var element in entries.EnumerateArray())
            {
                string? name=Value(element,"rfilename");
                long size=Number(element,"size");
                if(name==null||size<=0)continue;
                bool lfs=element.TryGetProperty("lfs",out var info)&&info.ValueKind==JsonValueKind.Object;
                files.Add(new(name,size,lfs?Value(info,"sha256"):null,lfs?null:Value(element,"blobId")));
            }
        }
        var manifest=new HubManifest(Describe(root),sha,files.ToArray());
        ct.ThrowIfCancellationRequested();
        if(files.Count<=2048)
        {
            lock(manifests)
            {
                if(manifests.Count>=10)manifests.Remove(manifests.MinBy(kv=>kv.Value.time).Key);
                manifests[id]=(DateTimeOffset.UtcNow,manifest);
            }
        }
        return manifest;
    }

    internal static Uri FileUrl(string id,string rev,string path)
    {
        CheckRepo(id);
        if(!Regex.IsMatch(rev,@"\A[0-9a-f]{40}\z"))throw new InvalidDataException("不支持的仓库版本。");
        return new Uri("https://huggingface.co/"+id+"/resolve/"+rev+"/"+string.Join('/',path.Split('/').Select(Uri.EscapeDataString)));
    }
}
