using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace ModelDock;

// Public measurements and exact supported weight names are documented in
// https://github.com/gufo-org/gufo/tree/v0.43.0/docs/models . Never pick a
// drafter by wildcard in a folder that may contain models from other families.
internal sealed record GufoTuning(string Family,int MinimumMinor,string? D2,string? Mtp,bool Incomplete)
{
    internal const string Qwen4="Qwen4-35B-A3B",Flash="Qwen3.8-Flash-Next",
        Dense="Qwen3.8-27B",Inkling="Inkling-2-Mini";
    private static readonly Regex Weight=new(
        @"^(?<family>Qwen4-35B-A3B|Qwen3\.8-Flash-Next|Qwen3\.8-27B|Inkling-2-Mini)-UD-Q(?<bits>[48])_K_XL(?:-00001-of-\d{5})?\.gguf$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal string D2Name=>Family+"-DFlash2-Q4_K_M.gguf";
    internal string FileUrl=>"https://huggingface.co/"+(Family is Qwen4 or Inkling?"gufo-org":"incoai")+
        "/"+Family+"-DFlash2-GGUF/blob/main/"+D2Name;
    internal string Evidence=>"https://github.com/gufo-org/gufo/blob/v0.43.0/docs/"+
        (Family==Qwen4?"internal/models/qwen4-35b-a3b/BENCHMARKS.md#updated-mtp-head-and-dflash2-gguf":
            "models/"+Family.ToLowerInvariant()+".md");
    internal string Notes=>Family switch{
        Qwen4=>"短答、代码优先试 DFlash 2。输入长文做摘要时，内置 MTP 可能更快。",
        Flash=>"短对话和多用户生成优先试 DFlash 2。长文多轮改写可试配套 MTP。",
        Dense=>"Q4 和 Q8 主模型共用同一款 Q4_K_M 草稿，可选 DFlash 2 或普通生成。",
        _=>"Inkling 2 Mini 使用自己的 DFlash 2 草稿，短对话可优先试用。"
    };
    internal bool Supported(EngineInfo engine)=>engine.Kind=="Gufo"&&
        Version.TryParse(engine.Version.TrimStart('v','V'),out var version)&&version>=new Version(0,MinimumMinor,0);
    internal string Recommended=>D2!=null?"dflash2":Family==Qwen4||Mtp!=null?"mtp":"off";
    internal static string? FamilyOf(string text){
        var compact=Regex.Replace(text,"[^a-zA-Z0-9]","").ToLowerInvariant();
        return compact.Contains("qwen435b")?Qwen4:compact.Contains("qwen38flashnext")?Flash:
            compact.Contains("qwen3827b")?Dense:compact.Contains("inkling2mini")?Inkling:null;
    }
    internal static string? FamilyOf(ModelPack model)=>FamilyOf(model.Family)??FamilyOf(model.Name)??FamilyOf(model.Path);
    internal string Message=>D2!=null?"已检测到配套 DFlash 2 草稿":
        (Incomplete?"DFlash 2 文件不完整或规格不符":"缺少配套 DFlash 2 草稿")+
        (Recommended=="mtp"?Family==Qwen4?"，可用内置 MTP":"，可用 MTP":"，可用普通生成");

    // Check the official Q4_K_M artifacts by exact name, published byte count
    // and GGUF header, without reading tensors or contacting a remote service.
    internal static GufoTuning? Inspect(ModelPack model)
    {
        if(model.Kind!="llama.cpp"||!Path.IsPathFullyQualified(model.Path))return null;
        var match=Weight.Match(Path.GetFileName(model.Path));
        if(!match.Success)return null;
        var (family,bytes,minor)=match.Groups["family"].Value.ToLowerInvariant() switch{
            "qwen4-35b-a3b"=>(Qwen4,240356608L,41),
            "qwen3.8-flash-next"=>(Flash,362124704L,40),
            "qwen3.8-27b"=>(Dense,1143006816L,43),
            _=>(Inkling,300207584L,43)
        };
        if(family is (Flash or Inkling) && match.Groups["bits"].Value!="4")return null;
        bool incomplete=false;
        string? Find(string file,long size,string subfolder)
        {
            foreach(var folder in Folders(model.Path))
            foreach(var path in new[]{Path.Combine(folder,file),Path.Combine(folder,subfolder,file)})
            {
                try{
                    var info=new FileInfo(path);
                    if(!info.Exists)continue;
                    if(info.Length==size&&(info.Attributes&FileAttributes.ReparsePoint)==0&&
                        (info.Directory!.Attributes&FileAttributes.ReparsePoint)==0)
                    {
                        using var reader=new BinaryReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete));
                        if(reader.ReadUInt32()==0x46554747 && reader.ReadUInt32() is 2 or 3 &&
                            reader.ReadUInt64() is >0 and <1000000 && reader.ReadUInt64() is >0 and <1000000)return path;
                    }
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
                if(subfolder=="DFlash2")incomplete=true;
            }
            return null;
        }
        var d2=Find(family+"-DFlash2-Q4_K_M.gguf",bytes,"DFlash2");
        var mtp=family==Flash?Find("mtp-Qwen3.8-Flash-Next-shared-Q8_0.gguf",2786568256L,"MTP"):null;
        return new(family,minor,d2,mtp,incomplete);
    }
    internal static IEnumerable<string> Folders(string file)
    {
        string folder=Path.GetDirectoryName(file)!;
        yield return folder;
        if(Regex.IsMatch(Path.GetFileName(folder),@"(?i)^(?:UD[-_])?[IQT]+\d[0-9a-z._-]*$")&&Path.GetDirectoryName(folder) is string parent)
            yield return parent;
    }
    internal static Dictionary<string,GufoTuning> Scan(IEnumerable<ModelPack> models,System.Threading.CancellationToken ct)
    {
        var found=new Dictionary<string,GufoTuning>(StringComparer.OrdinalIgnoreCase);
        foreach(var model in models){
            ct.ThrowIfCancellationRequested();
            if(Inspect(model) is {} value)found[model.Path]=value;
        }
        return found;
    }
}
