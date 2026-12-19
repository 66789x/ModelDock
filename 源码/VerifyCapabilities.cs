#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ModelDock;

internal static class VerifyCapabilities
{
    // Exercise actual configuration serialization against local fixtures. No process starts.
    internal static void Check(string root,string exe,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(root,"测试参数")).FullName;
        string Put(string name,bool executable=false)
        {
            string path=Path.Combine(dir,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(executable)File.Copy(exe,path);
            else File.WriteAllText(path,"fixture");
            return path;
        }
        int Port()
        {
            using var socket=new TcpListener(IPAddress.Loopback,0);
            socket.Start();
            return ((IPEndPoint)socket.LocalEndpoint).Port;
        }
        var basalt=new EngineInfo("Basalt","0.8.0",Put(@"ba\bin\basalt.exe",true),"CUDA");
        Put(@"ba\.venv\Scripts\python.exe",true);
        Put(@"ba\serve\server.py");
        var model=Put(@"ba\weights\Qwen4-35B-A3B.basalt");
        using(var file=new BinaryWriter(File.Create(model)))
        {
            var data="""{"name":"Qwen4-35B-A3B","gguf_kv":{"qwen4exp.context_length":1048576}}"""u8;
            file.Write("BASALTMF"u8);file.Write(1);file.Write(2);
            file.BaseStream.Position=64;file.Write("vision/mmproj"u8);
            file.BaseStream.Position=128;file.Write(320L);file.Write(8L);
            file.BaseStream.Position=192;file.Write("meta"u8);
            file.BaseStream.Position=256;file.Write(328L);file.Write((long)data.Length);
            file.BaseStream.Position=320;file.Write(0L);file.Write(data);
        }
        var source=ModelIndex.Scan([model],new(),default).Packs.Single().Model;
        var plan=new RunPlan(source,basalt,Port());
        check(source is {HasEmbeddedVision:true,NativeContext:1048576}&&
            ModelCapabilities.Visions(plan).SequenceEqual(["off","dynamic"])&&
            ModelCapabilities.Visions(plan with{Model=source with{HasEmbeddedVision=false}}).SequenceEqual(["off"]),
            "Basalt projector and native context from bounded package metadata");
        check(ModelCapabilities.DefaultEffortName(plan)=="高"&&
            ModelCapabilities.Efforts(plan).SequenceEqual(["none","default","low","high","xhigh"])&&
            ModelCapabilities.NormalizeEffort(plan,"medium")=="high","Qwen4 has no separate medium level");
        JsonElement SettingsOf(RunPlan value)
        {
            var run=EngineCommand.Build(value,dir);
            var path=run.Args[Array.IndexOf(run.Args,"--config")+1];
            using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
            return doc.RootElement.Clone();
        }
        var settings=SettingsOf(plan).GetProperty("models")[0];
        var ds=plan with{Model=source with{Family="DeepSeek-V4.1-Flash"},KV="fp8"};
        check(ModelCapabilities.CacheFormats(ds).SequenceEqual(["fp8","fp16"])&&
            SettingsOf(ds).GetProperty("models")[0].GetProperty("kv").GetString()=="fp8"&&
            ModelCapabilities.CacheFormats(plan with{Model=source with{Family="Gemma4"}}).SequenceEqual(["fp16","fp8"]),
            "Basalt cache formats follow the model, not the weight quantization");
        check(!settings.TryGetProperty("reasoning-effort",out _)&&settings.GetProperty("vision").GetString()=="dynamic"&&
            SettingsOf(plan with{Effort="none"}).GetProperty("models")[0].GetProperty("reasoning-effort").GetString()=="none"&&
            SettingsOf(plan with{Effort="xhigh"}).GetProperty("models")[0].GetProperty("reasoning-effort").GetString()=="xhigh",
            "Basalt defaults are inherited or overridden per model");

        var strata=new EngineInfo("Strata","0.2.30",Put(@"st\strata-q4-lite.exe",true),"CUDA","Terminal 0.1.78");
        Put(@"st\serve\server.py");
        Put(@"st\python\python.exe",true);
        var weight=Put(@"st\Qwen4-35B-A3B-Balanced.strata");
        foreach(var file in new[]{"vocab.json","merges.txt","token_type.json"})Put(@"st\tokenizer-runtime\"+file);
        var st=plan with{Engine=strata,Vision="cpu",Effort="low",
            Model=new("Qwen4",weight,"Strata",Vision:Put(@"st\vision.strata"),Ple:Put(@"st\ple.strata"))};
        var stConfig=SettingsOf(st);
        check(stConfig.GetProperty("reasoning_effort").GetString()=="low"&&
            stConfig.GetProperty("args").EnumerateArray().Any(x=>x.ValueEquals("--vision-device"))&&
            !ModelCapabilities.ServerEffort(st with{Engine=strata with{Note=null}}),
            "Strata reports supported Control version before applying a server effort");
        var gguf=new ModelPack("Qwen4",Put(@"gg\weights.gguf"),"llama.cpp",Vision:Put(@"gg\mmproj.gguf"));
        var llama=plan with{Model=gguf,Engine=new("llama.cpp","b13368",Put(@"gg\llama-server.exe",true),"CUDA"),
            Vision="cpu",Effort="xhigh"};
        var current=EngineCommand.Build(llama,dir).Args;
        var old=EngineCommand.Build(llama with{Engine=llama.Engine with{Version="未知版本"}},dir).Args;
        check(current.Contains("--no-mmproj-offload")&&current.Contains("--reasoning-effort")&&current.Contains("xhigh")&&
            !old.Contains("--reasoning-effort")&&EngineCommand.Build(llama with{Vision="off",Effort="none"},dir).Args.Contains("--no-mmproj"),
            "llama.cpp CPU projector, explicit off and version-aware reasoning flags");
        var gufo=llama with{Engine=new("Gufo","0.43.0","gufo.exe","HIP"),Vision="gpu",KV="auto",Fit=false,Draft="off"};
        var opts=GufoEngine.Arguments(gufo);
        check(opts.Contains("--mmproj")&&opts.Contains("xhigh")&&GufoEngine.Arguments(gufo with{Effort="on"}).Contains("--think")&&
            ModelCapabilities.Visions(gufo).SequenceEqual(["off","gpu"]),"GUFO exposes only distinct vision modes and accepts native efforts");
    }
}
#endif
