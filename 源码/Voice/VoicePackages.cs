using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;
internal static class VoicePackages {
 internal sealed record Part(string Name,string Label,long Size,string Hash);
 static readonly Part Cli=new("whisper-bin-x64.zip","Whisper CPU",9168428,"ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b");
 internal static readonly Part[] Models=[
  new("ggml-tiny.bin","Tiny   ·   74 MiB   ·   快速试用",77691713,"be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21"),
  new("ggml-base.bin","Base   ·   141 MiB   ·   轻量",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
  new("ggml-small.bin","Small   ·   465 MiB   ·   中文推荐",487601967,"1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"),
  new("ggml-large-v3-turbo-q5_0.bin","Turbo Q5   ·   547 MiB",574041195,"394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")
 ];
 const string HF="https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
 const string GH="https://github.com/ggml-org/whisper.cpp/releases/download/b5907/";
 static readonly HttpClient http=new(new HttpClientHandler{UseCookies=false,MaxAutomaticRedirections=6}){Timeout=Timeout.InfiniteTimeSpan};
 static async Task<string> Fetch(Part file,string destination,IProgress<string> progress,CancellationToken ct){
  Directory.CreateDirectory(destination);
  string target=Path.Combine(destination,file.Name),tmp=target+"."+Guid.NewGuid().ToString("N")+".part";
  if(File.Exists(target)){
   progress.Report("核验已下载的 "+file.Name);
   using var stream=File.OpenRead(target);
   if(stream.Length!=file.Size||!Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
    throw new IOException("同名文件校验不符，已保留原件。请选择其他位置。");
   return target;
  }
  try{
   using var response=await http.GetAsync((file==Cli?GH:HF)+file.Name,HttpCompletionOption.ResponseHeadersRead,ct);
   response.EnsureSuccessStatusCode();
   using var source=await response.Content.ReadAsStreamAsync(ct);
   using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
   byte[] buffer=new byte[262144];long size=0,last=-1;
   using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,262144,true)){
    while(true){
     var count=await source.ReadAsync(buffer,ct);if(count==0)break;
     size+=count;if(size>file.Size)throw new InvalidDataException("下载大小异常");
     hash.AppendData(buffer,0,count);await output.WriteAsync(buffer.AsMemory(0,count),ct);
     long pct=size*100/file.Size;
     if(last!=pct){last=pct;progress.Report($"{file.Name}    {pct}%");}
    }
   }
   if(size!=file.Size||!Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException("文件未通过完整性校验，已停止安装。");
   File.Move(tmp,target);return target;
  }finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public static async Task<VoiceOptions> Prepare(VoiceOptions options,string engineRoot,string modelRoot,Part? model,IProgress<string> progress,CancellationToken ct){
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(20));ct=timeout.Token;
  string folder=Path.Combine(engineRoot,"Whisper","b5907");
  string executable=Path.Combine(folder,"whisper-cli.exe");
  if(!File.Exists(executable)){
   string zip=await Fetch(Cli,Path.Combine(Store.Temp,"语音组件","b5907"),progress,ct);
   if(Directory.Exists(folder))throw new IOException("语音组件目录不完整，已保留原目录");
   string stage=folder+"-"+Guid.NewGuid().ToString("N");
   Directory.CreateDirectory(stage);
   using var package=ZipFile.OpenRead(zip);
   foreach(var entry in package.Entries.Where(x=>x.Name=="whisper-cli.exe"||x.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))){
    if(entry.FullName!="Release/"+entry.Name||entry.Name!=Path.GetFileName(entry.Name))throw new InvalidDataException("组件文件名无效");
    entry.ExtractToFile(Path.Combine(stage,entry.Name));
   }
   if(!File.Exists(Path.Combine(stage,"whisper-cli.exe")))throw new InvalidDataException("组件中没有 whisper-cli");
   Directory.Move(stage,folder);
  }
  string weights=model==null?options.Weights:await Fetch(model,Path.Combine(modelRoot,"语音识别"),progress,ct);
  return options with {Cloud=false,Executable=executable,Weights=weights};
 }
}
