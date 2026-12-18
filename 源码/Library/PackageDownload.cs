using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

internal record DownloadSpec(string Id,string Revision,HubFile[] Files,string Root)
{
    [JsonIgnore] public long Bytes=>Files.Sum(x=>x.Size);
    [JsonIgnore]
    public string Family
    {
        get
        {
            string family=ModelIndex.Family(Id.Split('/')[^1]);
            return (family==""?Id.Split('/')[^1]:family).ToLowerInvariant();
        }
    }
    private string Key=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Id+":"+Revision+":"+
        string.Join(";",Files.Select(f=>f.RemoteName==null?f.Name:f.Name+"=>"+f.RemoteName))))).Substring(0,12).ToLowerInvariant();
    [JsonIgnore] public string Destination
    {
        get
        {
            string name=Path.GetFileNameWithoutExtension(Files[0].Name);
            if(name.Length>48)name=name[..48];
            return Path.Combine(Root,Family,Id.Split('/')[0]+"-"+name+"-"+Key);
        }
    }
    [JsonIgnore] public string Staging=>Path.Combine(Root,Family,".modeldock-"+Key);
    internal static bool LocalRoot(string? path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&
        path.Length>=3&&char.IsAsciiLetter(path[0])&&path[1]==':'&&path[2] is '\\' or '/'&&!path[2..].Contains(':');
    public void Validate()
    {
        HubClient.CheckRepo(Id);
        if(Files.Length==0||!LocalRoot(Root)||!Regex.IsMatch(Revision,"^[a-f0-9]{40}$"))
            throw new InvalidDataException("下载路径、任务或仓库修订号无效。");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in Files)
        {
            if(file.RemoteName!=null&&!HubManifest.SharedShard(Id,Files[0].Name,file)||
                file.Size<=0||!file.HasDigest||!seen.Add(file.Name)||file.Name.Split('/').Any(p=>!SafeSegment(p))||
                file.Sha256!=null&&!Regex.IsMatch(file.Sha256,@"\A[a-f0-9A-F]{64}\z")||
                file.BlobId!=null&&!Regex.IsMatch(file.BlobId,@"\A[a-f0-9A-F]{40}\z")||
                !(ModelIndex.Weight(file.Name)||Regex.IsMatch(file.Name,@"^tokenizer/[\w.-]+\.(json|txt|jinja|model)$",RegexOptions.IgnoreCase)))
                throw new InvalidDataException("文件不符合模型包的路径或格式要求。");
        }
        if(!SafeSegment(Family)||!SafeSegment(Path.GetFileName(Destination))||Bytes<=0)throw new InvalidDataException("模型目标路径无效。");
    }
    private static bool SafeSegment(string s)=>s.Length is >0 and <=180 && s.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
        s==s.Trim()&&!s.EndsWith('.')&&!s.Contains('\\')&&
        !Regex.IsMatch(s,@"^(CON|NUL|PRN|AUX|LPT[0-9]|COM[0-9])(\.|$)",RegexOptions.IgnoreCase);
}
internal readonly record struct Transfer(long Bytes,double Speed,string Status);
internal static class PackageDownload
{
    // A staging folder is derived from an immutable revision and the exact list of files.
    // The scanner ignores this directory. Only a fully verified package is made visible.
    internal static async Task RunAsync(DownloadSpec spec,HubClient client,Action<Transfer> progress,CancellationToken ct)
    {
        spec.Validate();
        ct.ThrowIfCancellationRequested();
        if(Path.Exists(spec.Destination))throw new IOException("已有此版本的模型目录，未覆盖。");
        string staging=spec.Staging;
        CheckPath(staging);
        Directory.CreateDirectory(staging);
        var paths=spec.Files.Select(f=>Path.Combine(staging,f.Name.Replace('/','\\'))).ToArray();
        foreach(var path in paths)CheckPath(path);
        var expected=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>(); pending.Push(staging);
        while(pending.TryPop(out var folder))
        {
            foreach(var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("暂存区存在目录联接或链接。");
                if(item is DirectoryInfo)pending.Push(item.FullName);
                else if(!expected.Contains(item.FullName))throw new IOException("暂存区存在不属于本任务的文件。");
            }
        }
        long total=0;
        foreach(var p in paths)if(File.Exists(p))total+=new FileInfo(p).Length;
        if(new DriveInfo(Path.GetPathRoot(staging)!).AvailableFreeSpace<spec.Bytes-total)
            throw new IOException("可用磁盘空间不足，请更改下载目录。");
        for(int index=0;index<spec.Files.Length;index++)
        {
            var file=spec.Files[index];
            var path=paths[index];
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ct.ThrowIfCancellationRequested();
            using(var stream=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                if(!ModelIndex.SingleLink(stream))throw new IOException("暂存文件存在其他引用，已停止写入。");
                if(stream.Length>file.Size)throw new IOException("暂存文件超过仓库声明的大小。");
                if(stream.Length<file.Size)
                {
                    long offset=stream.Length;
                    progress(new(total,0,"连接中"));
                    using var response=await client.GetAsync(HubClient.FileUrl(spec.Id,spec.Revision,file.RemoteName??file.Name),offset,true,ct).ConfigureAwait(false);
                    if(response.StatusCode==HttpStatusCode.PartialContent)
                    {
                        var range=response.Content.Headers.ContentRange;
                        if(range?.From!=offset||range?.Length!=file.Size||range.To!=file.Size-1)
                            throw new IOException("服务器返回的续传范围与修订版本不一致。");
                    }
                    else if(offset>0)
                    {
                        throw new IOException("此来源未响应续传请求，已保留进度。请切换网络后重试。");
                    }
                    if(response.Content.Headers.ContentLength is long length&&length!=file.Size-offset)
                        throw new IOException("服务器返回的文件长度与版本信息不符。");
                    await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    stream.Position=offset;
                    byte[] buffer=ArrayPool<byte>.Shared.Rent(262144);
                    using var timer=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    try
                    {
                        long start=Environment.TickCount64,prev=total;
                        while(stream.Position<file.Size)
                        {
                            timer.CancelAfter(TimeSpan.FromSeconds(60));
                            int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,file.Size-stream.Position)),timer.Token).ConfigureAwait(false);
                            timer.CancelAfter(Timeout.Infinite);
                            if(count==0)throw new IOException("连接中断，重试将从断点继续。");
                            await stream.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
                            total+=count;
                            long now=Environment.TickCount64;
                            if(now-start>=500)
                            {
                                progress(new(total,(total-prev)*1000d/(now-start),"下载中"));
                                start=now;prev=total;
                            }
                        }
                        await stream.FlushAsync(ct).ConfigureAwait(false);
                    }
                    catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException("传输超时，可从断点继续。");}
                    finally {ArrayPool<byte>.Shared.Return(buffer);}
                }
                progress(new(total,0,"校验中"));
                stream.Position=0;
                if(!await VerifyAsync(stream,file,ct).ConfigureAwait(false))
                {
                    // This file belongs only to this staging folder and was never published.
                    stream.SetLength(0);
                    throw new InvalidDataException("校验失败，请重试。已校验的其他附件会保留。");
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        Directory.Move(staging,spec.Destination);
        progress(new(spec.Bytes,0,"已完成"));
    }
    private static void CheckPath(string path)
    {
        for(string? p=Path.GetFullPath(path);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
            if(Path.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("目标目录包含符号链接或联接，请选择真实目录。");
    }
    private static async Task<bool> VerifyAsync(Stream stream,HubFile file,CancellationToken ct)
    {
        // Git stores small metadata as regular blobs. LFS files use the content SHA-256.
        using var hash=IncrementalHash.CreateHash(file.Sha256!=null?HashAlgorithmName.SHA256:HashAlgorithmName.SHA1);
        if(file.Sha256==null)hash.AppendData(Encoding.ASCII.GetBytes("blob "+file.Size+"\0"));
        byte[] buffer=ArrayPool<byte>.Shared.Rent(1024*1024);
        try
        {
            for(;;)
            {
                int n=await stream.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
                if(n==0)break;
                hash.AppendData(buffer,0,n);
            }
            return string.Equals(Convert.ToHexString(hash.GetHashAndReset()),file.Sha256??file.BlobId,StringComparison.OrdinalIgnoreCase);
        }
        finally{ArrayPool<byte>.Shared.Return(buffer);}
    }
}
