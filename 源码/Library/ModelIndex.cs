using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ModelDock;

internal static class ModelIndex
{
    internal sealed record Entry(string Path,string Key,long Size,bool Images,int? Context=null,long VisionSize=0,long ConfigSize=0,string? ModelName=null)
    {
        public string Directory=>System.IO.Path.GetDirectoryName(Path)!;
        public string Name=>System.IO.Path.GetFileName(Path);
    }
    internal sealed record PackInfo(ModelPack Model,Entry[] Files,bool Images,string[] Aliases);
    internal sealed record Catalog(PackInfo[] Packs,int Paths,int Files,long Size,int Skipped);
    internal sealed record Header(long Size,long Modified,bool Valid,bool Images,int? Context=null,long VisionSize=0,long ConfigSize=0,string? ModelName=null);
    private static readonly StringComparer C=StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Excluded=new(C){"image","images","ComfyUI","checkpoints","loras","controlnet","vae","unet","diffusion_models",".git",".cache",".venv","$RECYCLE.BIN","System Volume Information"};
    private static readonly Regex Shards=new(@"(?i)^(?<base>.+)-(?<index>\d{5})-of-(?<count>\d{5})(?<ext>\.gguf|\.basalt)$");
    private static readonly Regex FamilyName=new(@"(?i)\b([a-z0-9.]+)[-_ ](\d+(?:\.\d+)?b)(?:[-_ ](a\d+(?:\.\d+)?b))?\b");
    private static readonly Regex Quant=new(@"(?i)(?<![A-Z0-9])(?:[im]?q\d(?:[_-](?:k(?:_x{0,3}[slm])?|x{0,3}[sml]|nl|[0-9]))?|[bf]f?16|mxfp8|nvfp4)(?![a-z0-9])");
    internal static string Quantization(string v)=>Quant.Match(v).Value.ToUpperInvariant();
    internal static string Family(string text)
    {
        var matches=FamilyName.Matches(text);
        var m=matches.OrderByDescending(x=>x.Groups[3].Success).FirstOrDefault();
        if(m==null)return "";
        var name=m.Groups[1].Value;
        return char.ToUpperInvariant(name[0])+name[1..].ToLowerInvariant()+"-"+m.Groups[2].Value.ToUpperInvariant()+
               (m.Groups[3].Success?"-"+m.Groups[3].Value.ToUpperInvariant():"");
    }
    internal static bool VisionFile(string path)=>Regex.IsMatch(Path.GetFileName(path),@"(?i)(?:^|[_. -])(?:mmproj|projector|clip)(?=[_. -])|(?:^|[-_. ])vision\.strata$");
    internal static bool MtpFile(string path)=>Regex.IsMatch(Path.GetFileName(path),@"(?i)(?:^|[_. -])mtp(?=[_. -])");
    internal static bool PleFile(string path)=>Regex.IsMatch(Path.GetFileName(path),@"(?i)(?:^|[_. -])ple(?=[_. -])");
    internal static bool Auxiliary(string path)=>VisionFile(path)||MtpFile(path)||PleFile(path)||
        Regex.IsMatch(Path.GetFileName(path),@"(?i)(?:^|[_. -])(?:lora|adapter|imatrix|tokenizer|dflash\d*|dspark\d*|ngram)(?=[_. -])");
    internal static bool Weight(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".basalt" or ".gguf" or ".strata";
    internal static string[] ShardNames(string name)
    {
        var m=Shards.Match(name);
        if(!m.Success)return new[]{name};
        int count=int.Parse(m.Groups["count"].Value);
        if(count is <1 or >5000)return Array.Empty<string>();
        return Enumerable.Range(1,count).Select(i=>m.Groups["base"].Value+"-"+i.ToString("00000")+"-of-"+m.Groups["count"].Value+m.Groups["ext"].Value).ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public uint Attributes,C1,C2,A1,A2,W1,W2,Volume,SizeHigh,SizeLow,Links,High,Low;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileId value);
    internal static bool SingleLink(FileStream file)=>GetFileInformationByHandle(file.SafeFileHandle,out var id)&&id.Links==1;
    private static string Identity(FileStream s) =>
        OperatingSystem.IsWindows() && GetFileInformationByHandle(s.SafeFileHandle,out var id) && (id.High|id.Low)!=0?
        $"{id.Volume:x8}:{id.High:x8}{id.Low:x8}":s.Name;

    // Read the descriptor table and a bounded metadata prefix. Never map or load model weights.
    private static Header Inspect(FileStream stream,long timestamp)
    {
        Span<byte> b=stackalloc byte[64];
        int read=stream.Read(b);
        bool images=false;
        long visionSize=0,configSize=0;
        bool valid=read>=8 && (Path.GetExtension(stream.Name).ToLowerInvariant() switch
        {
            ".basalt"=>b.StartsWith("BASALTMF"u8),
            ".strata"=>b.StartsWith("STRATA\0"u8),
            ".gguf"=>b.StartsWith("GGUF"u8),
            _=>false
        });
        long metadata=0,metadataBytes=0;
        if(valid&&read==64&&b.StartsWith("BASALTMF"u8))
        {
            int count=(int)Math.Min(1024u,BinaryPrimitives.ReadUInt32LittleEndian(b[12..]));
            Span<byte> part=stackalloc byte[128];
            for(int i=0;i<count && stream.Read(part)==128;i++)
                {
                    var length=BinaryPrimitives.ReadInt64LittleEndian(part[72..]);
                    if(length<=0||length>stream.Length-visionSize-configSize)continue;
                    if(part.StartsWith("vision/mmproj"u8))images=true;
                    if(part.StartsWith("meta\0"u8))
                    {
                        metadata=BinaryPrimitives.ReadInt64LittleEndian(part[64..]);
                        metadataBytes=length;
                    }
                    if(part.StartsWith("vision/"u8))visionSize+=length;
                    else if(part.StartsWith("tokenizer/"u8)||part.StartsWith("meta"u8)||part.StartsWith("dense.index"u8)||part.StartsWith("experts.layout"u8))configSize+=length;
                }
        }
        string? modelName=null;
        int? context=valid&&b.StartsWith("GGUF"u8)?GgufContext(stream,out modelName):null;
        if(metadata>=64&&metadataBytes>0&&metadata<=stream.Length-metadataBytes)
            context=BasaltContext(stream,metadata,metadataBytes,out modelName);
        return new(stream.Length,timestamp,valid,images,context,visionSize,configSize,modelName);
    }

    // A Basalt meta section can contain millions of tokenizer entries. Only the prefix
    // up to gguf_kv.<architecture>.context_length is relevant for the run controls.
    private static int? BasaltContext(Stream stream,long offset,long length,out string? name)
    {
        name=null;
        stream.Position=offset;
        byte[] bytes=new byte[Math.Min(65536L,length)];
        int count=stream.ReadAtLeast(bytes,bytes.Length,throwOnEndOfStream:false);
        var reader=new Utf8JsonReader(bytes.AsSpan(0,count),isFinalBlock:false,state:default);
        bool inKv=false;
        try
        {
            while(reader.Read())
            {
                if(reader.TokenType==JsonTokenType.EndObject&&reader.CurrentDepth==1)inKv=false;
                if(reader.TokenType!=JsonTokenType.PropertyName)continue;
                if(reader.CurrentDepth==1&&reader.ValueTextEquals("name"u8)&&reader.Read())
                {
                    if(reader.TokenType==JsonTokenType.String&&reader.ValueSpan.Length is >0 and <=256 &&
                       reader.GetString()?.Trim() is {Length:>0} label&&!label.Any(char.IsControl))name=label;
                }
                else if(reader.CurrentDepth==1&&reader.ValueTextEquals("gguf_kv"u8))
                    inKv=reader.Read()&&reader.TokenType==JsonTokenType.StartObject;
                else if(inKv&&reader.CurrentDepth==2&&reader.ValueSpan.EndsWith(".context_length"u8)&&reader.Read()&&
                        reader.TokenType==JsonTokenType.Number&&reader.TryGetInt32(out int value)&&value>0)return value;
            }
        }
        catch(JsonException) { /* An old or incomplete pack has no reliable native window. */ }
        return null;
    }

    // Bound inspection by both bytes and entry count. A tokenizer can occupy hundreds of MB.
    private static int? GgufContext(Stream stream,out string? modelName)
    {
        modelName=null;
        if(stream.Length<24)return null;
        stream.Position=4;
        using var reader=new BinaryReader(stream,Encoding.UTF8,true);
        try
        {
            if(reader.ReadUInt32() is not (2 or 3))return null;
            reader.ReadUInt64();
            ulong entries=Math.Min(reader.ReadUInt64(),1024UL);
            bool Skip(ulong bytes)
            {
                if(bytes>65536||stream.Position+(long)bytes>Math.Min(stream.Length,65536))return false;
                stream.Position+=(long)bytes;
                return true;
            }
            static int Width(uint t)=>t switch{0 or 1 or 7=>1,2 or 3=>2,4 or 5 or 6=>4,10 or 11 or 12=>8,_=>0};
            for(ulong i=0;i<entries&&stream.Position<65536;i++)
            {
                ulong keySize=reader.ReadUInt64();
                if(keySize>1024)return null;
                string key=Encoding.UTF8.GetString(reader.ReadBytes((int)keySize));
                uint type=reader.ReadUInt32();
                if(key.EndsWith(".context_length",StringComparison.Ordinal)&&type is 4 or 5)
                {
                    int value=reader.ReadInt32();
                    if(value>0)return value;
                    return null;
                }
                int width=Width(type);
                if(width>0){if(!Skip((ulong)width))return null;}
                else if(type==8)
                {
                    ulong size=reader.ReadUInt64();
                    if(key is "general.name" or "general.basename" && size is >0 and <=256)
                    {
                        var text=Encoding.UTF8.GetString(reader.ReadBytes((int)size)).Trim();
                        if(!text.Any(char.IsControl) && (modelName==null||GufoModels.Supports(text)))modelName=text;
                    }
                    else if(!Skip(size))return null;
                }
                else if(type==9)
                {
                    uint element=reader.ReadUInt32();
                    ulong count=reader.ReadUInt64();
                    if(count>1024)return null;
                    if(element==8)
                    {
                        for(ulong j=0;j<count;j++)if(!Skip(reader.ReadUInt64()))return null;
                    }
                    else if(Width(element)==0||!Skip(count*(ulong)Width(element)))return null;
                }
                else return null;
            }
        }
        catch(EndOfStreamException){}
        return null;
    }
    private static Entry? Pick(IEnumerable<Entry> assets,Entry main)
    {
        string family=Family(main.Name);
        var options=assets.Where(a=>family.Length==0||Family(a.Name) is ""||C.Equals(Family(a.Name),family)).ToArray();
        if(options.Length==1)return options[0];
        string stem=Path.GetFileNameWithoutExtension(main.Name);
        return options.FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x.Name).Contains(stem,StringComparison.OrdinalIgnoreCase));
    }
    // Some GGUF repositories place shards in quantization subfolders and mmproj at repo root.
    private static string? ProjectionParent(string directory,string name)
    {
        if(!name.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))return null;
        string folder=Path.GetFileName(directory);
        return Regex.IsMatch(folder,@"(?i)^(?:UD[-_])?(?:[im]?q\d[0-9A-Z._-]*|[bf]f?16|fp16)$")?
            Path.GetDirectoryName(directory):null;
    }
    private static Entry? Projection(IEnumerable<Entry> assets,Entry main)
    {
        var options=assets.Where(e=>VisionFile(e.Name)&&C.Equals(Path.GetExtension(e.Name),Path.GetExtension(main.Name))).ToArray();
        var match=Pick(options,main);
        if(match!=null||options.Length<2)return match;
        foreach(string suffix in new[]{"BF16","F16","F32"})
        {
            var preferred=options.FirstOrDefault(e=>C.Equals(e.Name,"mmproj-"+suffix+".gguf"));
            if(preferred!=null)return preferred;
        }
        return null;
    }
    private static string? Tokenizer(string dir)
    {
        foreach(string sub in new[]{"tokenizer-runtime","tokenizer",""})
        {
            string root=Path.Combine(dir,sub);
            if(File.Exists(Path.Combine(root,"tokenizer.json")))return root;
        }
        return null;
    }
    private static string Variant(Entry main,string kind)
    {
        string folder=Path.GetFileName(main.Directory);
        string quant=Quantization(main.Name);
        string variant=Path.GetFileNameWithoutExtension(main.Name);
        string prefix=folder.Contains("SC117",StringComparison.OrdinalIgnoreCase)?"SC117  ·  ":"";
        if(kind=="Strata")
        {
            var m=Regex.Match(main.Name,@"(?i)(Balanced|Compact|Ultra|Lite)(?:-v\d+)?");
            if(m.Success) variant=m.Value;
        }
        if(kind=="Basalt"&&quant!="")variant=quant;
        if(kind=="llama.cpp")
        {
            string v=Regex.Match(folder,@"(?i)\bV\d+\b").Value.ToUpperInvariant();
            if(v!=""&&quant!="")variant="GGUF  "+v+"  ·  "+quant;
        }
        if(prefix==""&&main.Name.Contains("abliterated",StringComparison.OrdinalIgnoreCase)&&!variant.Contains("abliterated",StringComparison.OrdinalIgnoreCase))
            prefix="Abliterated  ·  ";
        return prefix+variant;
    }

    internal static Catalog Scan(string[] roots,Dictionary<string,Header> cache,CancellationToken ct)
    {
        var seen=new HashSet<string>(C);
        var entries=new List<Entry>();
        var next=new Dictionary<string,Header>(C);
        int skipped=0;
        var pending=new Stack<string>();
        var explicitPaths=new HashSet<string>(C);
        foreach(string root in roots.Where(x=>!string.IsNullOrWhiteSpace(x)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var full=Path.GetFullPath(root);
                if(!File.Exists(full)){pending.Push(full);continue;}
                if(!Weight(full)||Auxiliary(full)){skipped++;continue;}
                var dir=Path.GetDirectoryName(full)!;
                var names=ShardNames(Path.GetFileName(full));
                if(names.Length==0){skipped++;continue;}
                explicitPaths.Add(Path.Combine(dir,names[0]));
                foreach(var n in names)pending.Push(Path.Combine(dir,n));
                // Import only this package and relevant sidecars. Never enroll the containing directory.
                string family=Family(Path.GetFileName(full));
                var accessories=Directory.EnumerateFiles(dir);
                if(ProjectionParent(dir,Path.GetFileName(full)) is string parent)
                    accessories=accessories.Concat(Directory.EnumerateFiles(parent,"*.gguf"));
                foreach(var accessory in accessories)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!Weight(accessory)||!Auxiliary(accessory))continue;
                    bool strata=full.EndsWith(".strata",StringComparison.OrdinalIgnoreCase);
                    if(strata)
                    {
                        if(!PleFile(accessory)&&!MtpFile(accessory)&&!VisionFile(accessory))continue;
                    }
                    else if(!full.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)||!VisionFile(accessory)||
                            !accessory.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))continue;
                    string candidate=Family(Path.GetFileName(accessory));
                    if(family.Length==0||candidate.Length==0||C.Equals(family,candidate))pending.Push(accessory);
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){skipped++;}
        }
        while(pending.TryPop(out string? path))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if(!seen.Add(path))continue;
                if(File.Exists(path))
                {
                    if(!Weight(path))continue;
                    var f=new FileInfo(path);
                    if(f.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    string key=Identity(stream);
                    string visit="header5:"+key+f.Extension.ToLowerInvariant();
                    if(!next.TryGetValue(visit,out var h))
                    {
                        if(!cache.TryGetValue(visit,out h)||h.Modified!=f.LastWriteTimeUtc.Ticks||h.Size!=stream.Length)
                            h=Inspect(stream,f.LastWriteTimeUtc.Ticks);
                        next[visit]=h;
                    }
                    if(!h.Valid){skipped++;continue;}
                    entries.Add(new(path,key,h.Size,h.Images,h.Context,h.VisionSize,h.ConfigSize,h.ModelName));
                }
                else
                {
                    foreach(var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        ct.ThrowIfCancellationRequested();
                        if((item.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                        if(item is DirectoryInfo && !Excluded.Contains(item.Name) && !item.Name.StartsWith(".modeldock-",StringComparison.OrdinalIgnoreCase) ||
                           item is FileInfo && Weight(item.Name))pending.Push(item.FullName);
                    }
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){skipped++;}
        }
        cache.Clear();
        foreach(var item in next)cache[item.Key]=item.Value;
        // Build each folder index once, even with hundreds of quantizations in one directory.
        var dirs=entries.GroupBy(x=>x.Directory,C).ToDictionary(g=>g.Key,g=>
        {
            var files=g.ToDictionary(x=>x.Name,C);
            var assets=g.Where(x=>Auxiliary(x.Name)).ToArray();
            return (Files:files,Assets:assets,MainCount:files.Count-assets.Length);
        },C);
        var packs=new List<PackInfo>();
        foreach(var group in entries.Where(x=>!Auxiliary(x.Name)).GroupBy(x=>x.Key,C))
        {
            ct.ThrowIfCancellationRequested();
            var candidates=new List<PackInfo>();
            foreach(var main in group)
            {
                var files=dirs[main.Directory].Files;
                var names=ShardNames(main.Name);
                if(names.Length==0||!C.Equals(main.Name,names[0]))continue;
                if(names.Any(n=>!files.ContainsKey(n))){skipped++;continue;}
                var kind=Path.GetExtension(main.Name).ToLowerInvariant() switch{".basalt"=>"Basalt",".strata"=>"Strata",_=>"llama.cpp"};
                var assets=dirs[main.Directory].Assets;
                var vision=kind=="Basalt"?null:Projection(assets,main);
                if(vision==null&&ProjectionParent(main.Directory,main.Name) is string parent&&dirs.TryGetValue(parent,out var shared))
                    vision=Projection(shared.Assets,main);
                var ple=kind=="Strata"?Pick(assets.Where(e=>PleFile(e.Name)),main):null;
                var mtp=kind=="Strata"?Pick(assets.Where(e=>MtpFile(e.Name)),main):null;
                var tokenizer=kind=="Strata"?Tokenizer(main.Directory):null;
                string variant=Variant(main,kind);
                string family=Family(main.Name+" "+Path.GetFileName(main.Directory)+" "+Path.GetFileName(Path.GetDirectoryName(main.Directory)));
                if(main.ModelName is {Length:>0} name && family=="")
                    family=Family(name) is {Length:>0} parsed?parsed:name;
                if(family=="")family=Path.GetFileNameWithoutExtension(main.Name);
                var packed=names.Select(n=>files[n]).Concat(new[]{ple,vision,mtp}.OfType<Entry>()).ToArray();
                string label=family==variant?family:family+"   /   "+variant;
                var model=new ModelPack(label,main.Path,kind,family,variant,vision?.Path,ple?.Path,mtp?.Path,tokenizer,packed.Sum(x=>x.Size))
                    {NativeContext=main.Context,HasEmbeddedVision=kind=="Basalt"?main.Images:null};
                candidates.Add(new(model,packed,main.Images||vision!=null,group.Select(x=>x.Path).ToArray()));
            }
            if(candidates.Count>0)
                packs.Add(candidates.OrderByDescending(x=>explicitPaths.Contains(x.Model.Path)).ThenByDescending(x=>x.Model.Tokenizer!=null).ThenByDescending(x=>x.Files.Length)
                    .ThenBy(x=>dirs[x.Files[0].Directory].MainCount)
                    .ThenBy(x=>x.Model.Path.Length).ThenBy(x=>x.Model.Path,C).First());
        }
        // Unmatched projectors and incomplete shards do not belong to any installed pack.
        var distinct=packs.SelectMany(p=>p.Files).DistinctBy(e=>e.Key,C).ToArray();
        var used=distinct.Select(e=>e.Key).ToHashSet(C);
        return new(packs.OrderBy(x=>x.Model.Family,C).ThenBy(x=>x.Model.Kind=="Basalt"?0:x.Model.Kind=="Strata"?1:2)
            .ThenBy(x=>x.Model.Kind=="llama.cpp"?-x.Model.Bytes:0).ThenBy(x=>x.Model.Variant,C).ToArray(),
            entries.Count(e=>used.Contains(e.Key)),distinct.Length,distinct.Sum(e=>e.Size),skipped);
    }
}
