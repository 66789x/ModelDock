using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;
internal sealed record VoiceOptions {
 public bool Cloud {get;init;}
 public string Executable {get;init;}="";
 public string Weights {get;init;}="";
 public string Endpoint {get;init;}="https://api.openai.com/v1/audio/transcriptions";
 public string Model {get;init;}="whisper-1";
 public string Language {get;init;}="zh";
 public bool Anonymous {get;init;}
 public static Uri Address(string value){
  if(!Uri.TryCreate(value?.Trim(),UriKind.Absolute,out var url)||url.Scheme!="https"&&!(url.IsLoopback&&url.Scheme=="http")
    ||url.UserInfo!=""||url.Query!=""||url.Fragment!=""||url.Host=="")
   throw new ArgumentException("请填写 HTTPS 地址，密钥请单独填写。本机也可用 HTTP。");
  string address=url.AbsoluteUri.TrimEnd('/');
  if(address.EndsWith("/v1",StringComparison.OrdinalIgnoreCase))address+="/audio/transcriptions";
  else if(url.AbsolutePath=="/")address+="/v1/audio/transcriptions";
  return new Uri(address);
 }
 public static string Vault(Uri server)=>"ModelDock.Voice."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri)));
 public string? Issue(){
  if(!Cloud){
   if(!File.Exists(Executable)||!Path.IsPathFullyQualified(Executable)||!Executable.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return "请先指定 whisper-cli.exe 或下载本地组件";
   if(!File.Exists(Weights)||!Path.IsPathFullyQualified(Weights)||!Weights.EndsWith(".bin",StringComparison.OrdinalIgnoreCase))return "请选择 Whisper 模型文件（.bin）";
   if(Path.GetFileName(Weights).Any(c=>c>127))return "Whisper 模型文件名请使用英文和数字，所在目录可以有中文";
  }else{
   try{
    var url=Address(Endpoint);
    if(string.IsNullOrWhiteSpace(Model))return "请填写转写模型名称";
    if(!Anonymous&&HubSettings.Exists(Vault(url))!=true)return "请先保存当前转写地址的 API Key";
   }catch(Exception e){return e.Message;}
  }
  return null;
 }
}
internal static class VoiceService {
 static readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=Timeout.InfiniteTimeSpan};
 public static async Task<string> Transcribe(VoiceOptions options,byte[] wav,CancellationToken cancel){
  if(options.Issue() is string issue)throw new InvalidOperationException(issue);
  if(wav.Length is <44 or >24000000||!wav.AsSpan(0,4).SequenceEqual("RIFF"u8)||!wav.AsSpan(8,4).SequenceEqual("WAVE"u8))
   throw new InvalidDataException("请使用 24 MB 以内的 WAV 录音");
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(TimeSpan.FromMinutes(4));
  try{
   var result=options.Cloud?await Cloud(options,wav,limit.Token).ConfigureAwait(false):await Local(options,wav,limit.Token).ConfigureAwait(false);
   if(string.IsNullOrWhiteSpace(result))throw new InvalidDataException("没有识别出语音，请靠近麦克风再试");
   return result.Trim();
  }catch(OperationCanceledException)when(!cancel.IsCancellationRequested){throw new TimeoutException("语音转写超时，请缩短录音后重试。");}
 }
 static async Task<string> Cloud(VoiceOptions options,byte[] wav,CancellationToken ct){
  var url=VoiceOptions.Address(options.Endpoint);
  using var message=new HttpRequestMessage(HttpMethod.Post,url);
  if(!options.Anonymous)message.Headers.Authorization=new AuthenticationHeaderValue("Bearer",HubSettings.ReadVoice(url));
  var multipart=new MultipartFormDataContent();message.Content=multipart;
  var audio=new ByteArrayContent(wav);audio.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
  multipart.Add(audio,"file","voice.wav");multipart.Add(new StringContent(options.Model),"model");
  if(options.Language!="auto")multipart.Add(new StringContent(options.Language),"language");
  multipart.Add(new StringContent("json"),"response_format");
  using var response=await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
  if(!response.IsSuccessStatusCode)throw new InvalidOperationException($"转写服务返回 {(int)response.StatusCode}，请检查地址、模型和密钥");
  await response.Content.LoadIntoBufferAsync(1024*1024,ct).ConfigureAwait(false);
  using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
  if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("text",out var text)&&text.ValueKind==JsonValueKind.String)
    return text.GetString()??"";
  throw new InvalidDataException("转写服务没有返回 text 字段");
 }
 static async Task<string> Local(VoiceOptions options,byte[] wav,CancellationToken ct){
  // Narrow CLI argv does not preserve Unicode paths. Audio is piped, never staged.
  var psi=new ProcessStartInfo(options.Executable){WorkingDirectory=Path.GetDirectoryName(options.Weights)!,UseShellExecute=false,CreateNoWindow=true,
    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
  foreach(var arg in new[]{"-m",Path.GetFileName(options.Weights),"-l",options.Language,"-f","-","-otxt","-of","-","-nt","-np","-t",Math.Clamp(Environment.ProcessorCount/2,1,6).ToString()})psi.ArgumentList.Add(arg);
  ct.ThrowIfCancellationRequested();
  using var proc=Process.Start(psi)??throw new InvalidOperationException("无法启动 whisper-cli");
  var stdout=proc.StandardOutput.ReadToEndAsync();
  var stderr=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
  try{
   try{await proc.StandardInput.BaseStream.WriteAsync(wav,ct).ConfigureAwait(false);}finally{proc.StandardInput.Close();}
   await proc.WaitForExitAsync(ct).ConfigureAwait(false);
   await Task.WhenAll(stdout,stderr).ConfigureAwait(false);
   if(proc.ExitCode!=0)throw new IOException();
   return await stdout.ConfigureAwait(false);
  }catch(IOException){ct.ThrowIfCancellationRequested();throw new InvalidOperationException("本地识别失败，请核对 whisper.cpp、模型和 WAV 格式");}
 }
}
