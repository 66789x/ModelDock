#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;
public partial class Shell {
 static async Task CheckSpeech(string log){
  string root=Path.GetFullPath(@"构建\语音测试");
  string dir=Path.Combine(Store.Temp,"语音组件","b5907");
  Directory.CreateDirectory(dir);
  File.Copy(Path.Combine(root,"whisper.zip"),Path.Combine(dir,"whisper-bin-x64.zip"));
  string models=Path.Combine(Store.Root,"本地语音");
  Directory.CreateDirectory(Path.Combine(models,"语音识别"));
  File.Copy(Path.Combine(root,"ggml-tiny.bin"),Path.Combine(models,"语音识别","ggml-tiny.bin"));
  using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(30));
  var ct=timer.Token;
  var config=await VoicePackages.Prepare(new VoiceOptions{Language="en"},Path.Combine(Store.Root,"独立引擎"),models,VoicePackages.Models[0],new Progress<string>(),ct);
  var source=File.ReadAllBytes(Path.Combine(root,"sample.wav"));
  var raw=Microphone.Wave(source[44..]);
  var result=await VoiceService.Transcribe(config,raw,ct);
  if(!result.Contains("country",StringComparison.OrdinalIgnoreCase))throw new Exception("Whisper text not recognized");
  File.AppendAllText(log,"PASS Whisper b5907 CPU Tiny English sample / Unicode path / pipe\n");
  using var tcp=new TcpListener(IPAddress.Loopback,0);tcp.Start();
  int port=((IPEndPoint)tcp.LocalEndpoint).Port;
  var endpoint=VoiceOptions.Address($"http://127.0.0.1:{port}/v1");
  try{VoiceOptions.Address("http://example.com/v1");throw new Exception("nonlocal HTTP allowed");}catch(ArgumentException){}
  if(VoiceOptions.Vault(endpoint)==VoiceOptions.Vault(new Uri($"http://127.0.0.1:{port}/v2")))throw new Exception("key not isolated");
  async Task Serve(){
   using var client=await tcp.AcceptTcpClientAsync(ct);
   var stream=client.GetStream();
   var buffer=new byte[raw.Length+16384];int used=0,start=0,length=0;
   while(used<buffer.Length){
    var n=await stream.ReadAsync(buffer.AsMemory(used),ct);if(n==0)break;used+=n;
    if(start==0){
     var headers=Encoding.ASCII.GetString(buffer,0,used);
     int split=headers.IndexOf("\r\n\r\n",StringComparison.Ordinal);
     if(split<0)continue;
     start=split+4;
     if(!headers.StartsWith("POST /v1/audio/transcriptions ")||headers.Contains("Authorization:"))throw new Exception("HTTP request");
     foreach(string line in headers[..split].Split("\r\n"))if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1].Trim());
    }
    if(used>=start+length)break;
   }
   if(length==0||buffer.AsSpan(0,used).IndexOf(raw.AsSpan())<0||!Encoding.ASCII.GetString(buffer,0,used).Contains("whisper-1"))throw new Exception("audio body");
   var data=Encoding.UTF8.GetBytes("{\"text\":\"转录测试\"}");
   await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {data.Length}\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n"),ct);
   await stream.WriteAsync(data,ct);
  }
  var mock=Serve();var answer=await VoiceService.Transcribe(config with{Cloud=true,Endpoint=endpoint.AbsoluteUri,Anonymous=true},raw,ct);
  await mock;if(answer!="转录测试")throw new Exception("voice response");
  File.AppendAllText(log,"PASS loopback multipart / response / HTTPS guard / credential isolation\n");
 }
}
#endif
