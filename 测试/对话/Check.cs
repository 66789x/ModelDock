using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using ModelDock;

static class Check
{
    static void Assert(bool condition,string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS  "+message);
    }
    [STAThread]
    static void Main()
    {
        Run().GetAwaiter().GetResult();
        LayoutCheck.Run();
    }
    internal static BenchRecord[] TestReports()
    {
        const string header="run,case,client,prompt,cache,output,read_ms,gen_ms,read_tps,gen_tps,wall_s,batch_s,batch_tps,prompt_sha256";
        var lines=new List<string>{header};
        foreach(string group in new[]{"A","B"})
        {
            int ms=group=="A"?2000:1000;
            for(int i=0;i<6;i++)
            {
                void Row(string name,int lane,int generated,string wall) =>
                    lines.Add($"{group}{i},{name},{lane},2064,16,{generated},125,{ms},0,0,{wall},{wall},0,{new string('b',64)}");
                Row("short",1,512,"2.55");
                Row("long",1,256,"3.5");
                for(int lane=1;lane<=4;lane++)Row("four",lane,512,group=="A"?"4":"2");
                if(i==0)Row("deep",1,256,"4.1");
            }
        }
        var csv=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".csv");
        try
        {
            File.WriteAllLines(csv,lines,Encoding.UTF8);
            var hist=BenchRecord.Import(csv);
            File.WriteAllLines(csv,new[]{header,lines[1].Replace(",125,",",NaN,"),lines[^1]});
            try { BenchRecord.Import(csv);throw new Exception("bad CSV accepted"); }
            catch(InvalidDataException) { Assert(true,"invalid CSV measurements rejected"); }
            return hist;
        }
        finally {File.Delete(csv);}
    }

    static void CheckReports()
    {
        var hist=TestReports();
        Assert(hist.Length==2 && hist.Sum(x=>x.Samples.Length)==74 && hist.All(x=>x.Unlinked && x.Plan.Engine.Path==""),
            "74 synthetic responses from CSV with no model or engine linked");
        foreach (var (key,left,right) in new[]{("short",256,512),("long",128,256),("four",512,1024)})
        {
            double score(int i) => hist[i].Calculate(key)!.Rate!.Value;
            Assert(score(0)==left && score(1)==right,$"{key}: {score(0)} / {score(1)}");
        }
        var original=DefaultFolders.Root;
        var folder=Directory.CreateTempSubdirectory("bench-").FullName;
        try
        {
            var temp=Path.Combine(folder,"export.json");
            File.WriteAllText(temp,BenchRecord.Json(hist));
            var roundtrip=BenchRecord.Import(temp);
            Assert(roundtrip.Sum(x=>x.Samples.Length)==74 && roundtrip.All(x=>x.Unlinked),"CSV to JSON roundtrip");
            var legacy=File.ReadAllText(temp).Replace("Basalt-CSV","Basalt-20250131");
            File.WriteAllText(temp,legacy);
            Assert(BenchRecord.Import(temp).Length==2,"older dated JSON format accepted");
            File.WriteAllText(temp,"[{}]");
            try { BenchRecord.Import(temp);throw new Exception("bad JSON accepted"); }
            catch(InvalidDataException) { Assert(true,"invalid record rejected"); }

            DefaultFolders.Root=Path.Combine(folder,"原目录");
            const string name="Example.gguf";
            var model=Path.Combine(DefaultFolders.Models,name);
            var record=hist[0] with
            {
                Method="ModelDock-v1", Plan=new RunPlan(new("Demo",model,"llama.cpp"),new("llama.cpp","test",""))
            };
            var path=record.Save(folder);
            Assert(BenchRecord.Import(path).Single().Plan.Model.Path==DefaultFolders.ToStored(model) &&
                !Path.IsPathFullyQualified(DefaultFolders.ToStored(model)),"portable history stores a relative model path");
            File.WriteAllText(temp,BenchRecord.Json([record]));
            DefaultFolders.Root=Path.Combine(folder,"移动后");
            Assert(BenchRecord.ReadHistory(path).Single().Plan.Model.Path==Path.Combine(DefaultFolders.Models,name) &&
                BenchRecord.Import(temp).Single().Plan.Model.Path==model,"history follows the application, explicit export keeps its source");
            Assert(BenchRecord.ReadHistory(temp).Single().Plan.Model.Path==model,"absolute external model paths are preserved");
            File.Delete(path);
            File.Delete(temp);
        }
        finally {DefaultFolders.Root=original; Directory.Delete(folder);}
    }
    static async Task Run()
    {
        CheckReports();
        using var server = new TcpListener(IPAddress.Loopback,0);
        server.Start();
        int port=((IPEndPoint)server.LocalEndpoint).Port;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        CancellationToken ct=deadline.Token;
        async Task<string> Simulate(string response, string status="200 OK", bool pause=false)
        {
            using var client=await server.AcceptTcpClientAsync(ct);
            var socket=client.GetStream();
            using var reader=new StreamReader(socket,Encoding.ASCII, false,1024,true);
            var first = await reader.ReadLineAsync(ct);
            int size=0;bool chunked=false;
            while(await reader.ReadLineAsync(ct) is { Length:>0 } h)
            {
                if(h.StartsWith("Content-Length:")) size=int.Parse(h[15..]);
                if(h.Contains("chunked")) chunked=true;
            }
            var body=new StringBuilder();
            do
            {
                if(chunked) size=Convert.ToInt32(await reader.ReadLineAsync(ct),16);
                var bytes=new char[size];
                if(size>0)await reader.ReadBlockAsync(bytes.AsMemory(),ct);
                body.Append(bytes);
                if(chunked)await reader.ReadLineAsync(ct);
            }while(chunked && size>0);
            if(pause)await Task.Delay(650,ct);
            var reply=Encoding.UTF8.GetBytes(response);
            var headers=$"HTTP/1.1 {status}\r\nContent-Type: text/event-stream\r\nConnection: close\r\nX-Request-Id: exact-id\r\nContent-Length: {reply.Length}\r\n\r\n";
            try
            {
                await socket.WriteAsync(Encoding.ASCII.GetBytes(headers),ct);
                await socket.WriteAsync(reply,ct);
            }catch(IOException) when (pause) {}
            return first+"\n"+body.ToString();
        }
        const string stream="data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"思考\"}}]}\n\n"+
            "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\n"+
            "data: {\"choices\":[{\"finish_reason\":\"stop\"}],\"timings\":{\"predicted_ms\":40.5,\"prompt_ms\":21.0}}\n\n"+
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":7,\"completion_tokens\":8}}\n\ndata: [DONE]\n\n";
        var handle=Simulate("{\"data\":[{\"id\":\"model\",\"architecture\":{\"input_modalities\":[\"text\"]},\"reasoning\":{\"supported_efforts\":[\"none\"]}}]}");
        var caps=await LocalCompletions.ModelCapsAsync(port,"model",ct);
        Assert((await handle).StartsWith("GET /v1/models") && caps?.Vision==false && caps.Efforts?.Single()=="none","model capabilities scoped to alias");
        var qwen=new RunPlan(new("Qwen4","example.basalt","Basalt"),new("Basalt","0.8.0",""),Port:port,Alias:"model");
        handle=Simulate("""{"data":[{"id":"other","reasoning":{"supported_efforts":["medium"]}},{"id":"model","architecture":{"input_modalities":["text","image"]},"reasoning":{"default_effort":"high","supported_efforts":["max","high","low","none"]}}]}""");
        var advertised=await LocalCompletions.ModelCapsAsync(qwen,ct);
        await handle;
        Assert(advertised is {Vision:true,DefaultEffort:"high"}&&
            ModelCapabilities.Efforts(qwen,advertised).SequenceEqual(["none","default","low","high","xhigh"])&&
            ModelCapabilities.NormalizeEffort(qwen,"medium",advertised)=="high"&&
            ModelCapabilities.NormalizeEffort(qwen,"max",advertised)=="xhigh","actual model tiers, aliases and default");
        var gguf=qwen with{Engine=new("llama.cpp","b13368","")};
        handle=Simulate("""{"modalities":{"vision":false},"chat_template":"{% if enable_thinking %}","chat_template_caps":{"supports_reasoning_effort":false,"reasoning_effort_levels":[]}}""");
        var binary=await LocalCompletions.ModelCapsAsync(gguf,ct);
        Assert((await handle).StartsWith("GET /props")&&binary?.Vision==false&&
            ModelCapabilities.Efforts(gguf,binary).SequenceEqual(["none","default","on"]),"loaded projector and switch-only template");
        using(var raw=JsonDocument.Parse("""{"chat_template_caps":{"reasoning_effort_levels":["medium","low","high"],"reasoning_effort_rejected":["medium"]}}"""))
            Assert(ModelCapabilities.Efforts(gguf,LocalCompletions.ReadProps(raw.RootElement,true))
                .SequenceEqual(["default","low","high"]),"unsupported efforts are hidden");
        handle=Simulate(stream);
        string answer="",reason="",id="";
        var msg=new[]{new PromptTurn("user","test","data:image/png;base64,abc")};
        var got=await LocalCompletions.StreamAsync(port,"model",msg,"high",1024,.7,false,
            d=>{answer+=d.Answer;reason+=d.Reasoning;id=d.RequestId!;},ct);
        Assert(answer=="你好"&&reason=="思考"&&id=="exact-id","streaming reasoning and final text");
        Assert(got.Generated==8&&got.Prompt==7&&got.GenerateMs==40.5&&got.FirstMs>0,"timings and engine token counts");
        string req=await handle;
        Assert(req.StartsWith("POST /v1/chat/completions")&&req.Contains("image_url")&&req.Contains("high"),"image + reasoning payload");
        foreach(var value in new[]{"default","none","on","low","high","xhigh","max"})
        {
            var read=Simulate(stream);
            await LocalCompletions.StreamAsync(port,"model",msg,value,65536,null,false,null,ct);
            var body=await read;
            using var request=JsonDocument.Parse(body[(body.IndexOf('\n')+1)..]);
            var root=request.RootElement;
            bool hasLevel=root.TryGetProperty("reasoning_effort",out var level);
            bool hasTemplate=root.TryGetProperty("chat_template_kwargs",out var args);
            Assert(root.GetProperty("max_tokens").GetInt32()==65536&&
                (value is "on" or "default"?!hasLevel:hasLevel&&level.GetString()==value)&&
                (value=="default"?!hasTemplate:hasTemplate&&args.GetProperty("enable_thinking").GetBoolean()==(value!="none")),
                "request effort "+value+" and 64K limit");
        }
        async Task<CompletionStats> Counters(string usage)
        {
            string output="data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\n"+usage+"\n\ndata: [DONE]\n\n";
            var read=Simulate(output);
            var stats=await LocalCompletions.StreamAsync(port,"model",msg,"default",1024,.7,false,null,ct);
            await read;
            return stats;
        }
        const string timing="data: {\"timings\":{\"prompt_n\":31,\"cache_n\":12,\"predicted_n\":9}}";
        var counts=await Counters(timing);
        Assert(counts is {Prompt:43,Cached:12,Generated:9},"timing-only prompt includes cached input exactly once");
        counts=await Counters("data: {\"usage\":{\"prompt_tokens\":150,\"completion_tokens\":10,\"prompt_tokens_details\":{\"cached_tokens\":20}}}\n\n"+timing);
        Assert(counts is {Prompt:150,Cached:20,Generated:10},"inclusive usage takes priority over a later timing chunk");
        counts=await Counters("data: {\"usage\":{\"input_tokens\":30,\"output_tokens\":22,\"input_tokens_details\":{\"cached_tokens\":7}}}");
        Assert(counts is {Prompt:30,Cached:7,Generated:22},"input/output counter aliases");
        counts=await Counters("");
        Assert(counts is {Prompt:-1,Cached:-1,Generated:-1},"missing counts stay unknown");
        handle=Simulate("{}");
        await LocalCompletions.AnswerAsync(port,id,ct);
        req=await handle;
        Assert(req.StartsWith("POST /v1/answer_now")&&req.Contains("exact-id"),"answer now targets response id");
        handle=Simulate("{\"error\":{\"message\":\"busy\"}}","503 Service Unavailable");
        try {await LocalCompletions.StreamAsync(port,"model",msg,"none",20,0,true,null,ct); throw new Exception("error missed");}
        catch (InvalidOperationException ex) {Assert(ex.Message.Contains("busy")&&ex.Message.Contains("503"),"API error");}
        await handle;
        handle=Simulate(stream[..stream.IndexOf("data: {\"choices\":[{\"finish",StringComparison.Ordinal)]);
        try {await LocalCompletions.StreamAsync(port,"model",msg,"none",20,0,true,null,ct); throw new Exception("partial stream accepted");}
        catch (IOException) {Assert(true,"truncated stream rejected");}
        await handle;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        handle=Simulate(stream,pause:true);
        stop.CancelAfter(120);
        try {await LocalCompletions.StreamAsync(port,"model",msg,"none",20,0,true,null,stop.Token);throw new Exception("cancellation missed");}
        catch(OperationCanceledException){Assert(stop.IsCancellationRequested,"cancel before first token");}
        await handle;
        var plan=new RunPlan(new("Example","demo.basalt","Basalt"),new("Basalt","0.8.0",""),Port:port,Parallel:4);
        var responder=Enumerable.Range(0,7).Select(_=>Simulate(stream)).ToArray();
        int completions=0;
        var run=await BenchRunner.RunAsync(plan,"unit",1,true,4,new Progress<string>(),ct,(source,stats)=>
        {
            if(source!=plan || stats.Generated!=8)throw new Exception("benchmark completion metadata");
            Interlocked.Increment(ref completions);
        });
        await Task.WhenAll(responder);
        Assert(completions==7,"exactly one usage event per warmup and measured request");
        Assert(run.Samples.Length==6 && run.Calculate("four")?.Count==1,"warmup excluded and one four-lane batch");
        var missing=run with {Samples=run.Samples.Select(s=>s with {Stats=s.Stats with {GenerateMs=0}}).ToArray()};
        Assert(missing.Calculate("short")?.Rate==null && missing.Calculate("four")?.Rate>0,"no fabricated per-token timing");
        CheckBackends(run);
    }

    static void CheckBackends(BenchRecord example)
    {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        var model=new ModelPack("demo","demo.gguf","llama.cpp",Vision:"external-vision.gguf",Tokenizer:"external-tokenizer");
        BenchRecord Record(string backend)=>example with
        {
            Plan=example.Plan with { Model=model, Engine=new("llama.cpp","b1234",@"X:\external-server.exe",backend,"external-note") }
        };
        try
        {
            var records=new[]{"CPU","CUDA","Vulkan"}.Select(Record).ToArray();
            string json=BenchRecord.Json(records);
            File.WriteAllText(path,json);
            var imported=BenchRecord.Import(path);
            Assert(!json.Contains("external-") && imported.Select(r=>r.Version).Distinct().Count()==3 &&
                imported.Select(r=>r.Plan.Engine.Backend).SequenceEqual(new[]{"CPU","CUDA","Vulkan"}),
                "backend identities survive portable export without executable or accessory paths");
            var gufo=example with{Plan=example.Plan with{Model=model,Engine=new("Gufo","0.43.0","external-path","HIP"),KV="auto",Fit=false}};
            File.WriteAllText(path,BenchRecord.Json(new[]{gufo}));
            Assert(BenchRecord.Import(path).Single().Plan is {Model.Kind:"llama.cpp",Engine.Kind:"Gufo",Engine.Backend:"HIP",Engine.Path:""},"GUFO metrics preserve GGUF compatibility");
            var raw=JsonSerializer.Serialize(new[]{Record("vulkan")});
            File.WriteAllText(path,raw);
            var untrusted=BenchRecord.Import(path).Single().Plan;
            Assert(untrusted.Engine is {Backend:"Vulkan",Path:"",Note:null} &&
                   untrusted.Model is {Vision:null,Tokenizer:null,Path:"demo.gguf"},
                   "import discards external binaries, notes and accessories");
            var legacy=System.Text.Json.Nodes.JsonNode.Parse(raw)!;
            var engine=legacy[0]!["Plan"]!["Engine"]!.AsObject();
            engine.Remove("Backend");
            File.WriteAllText(path,legacy.ToJsonString());
            Assert(BenchRecord.Import(path).Single().Plan.Engine is {Backend:"",Path:""},"old JSON without backend stays unassigned");
            engine["Backend"]=@"X:\external-server.exe";
            File.WriteAllText(path,legacy.ToJsonString());
            try { BenchRecord.Import(path);throw new Exception("bad backend accepted"); }
            catch(InvalidDataException) { Assert(true,"invalid backend rejected"); }
        }
        finally { File.Delete(path); }
    }
}
