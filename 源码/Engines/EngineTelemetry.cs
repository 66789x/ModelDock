using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

internal sealed class EngineTelemetry(RunPlan plan,EngineJob job,Action<string> log,EngineMeasurements? measurements=null) : IDisposable
{
    private readonly HttpClient http=new(new HttpClientHandler {UseProxy=false,AllowAutoRedirect=false,UseCookies=false})
    {
        BaseAddress=new Uri(plan.Url+"/"), Timeout=TimeSpan.FromSeconds(2), MaxResponseContentBufferSize=8*1024*1024
    };
    private readonly CancellationTokenSource dispose=new();
    private readonly EngineMeasurements meter=measurements??new(plan.Engine.Kind);
    private volatile Snapshot? progress;
    private CancellationTokenSource? loadSource;
    private Task<bool>? loadWatch;
    private int watchAttempts;
    private bool ready, answerNow;
    private int? contextReported;
    private bool? imagesReported;
    private Task? streaming;
    private sealed record Frame(long Time,Snapshot Snapshot);
    private volatile Frame? latest;

    static JsonElement Get(JsonElement node,string key) => node.ValueKind==JsonValueKind.Object && node.TryGetProperty(key,out var value)?value:default;
    static JsonElement First(JsonElement a) => a.ValueKind==JsonValueKind.Array && a.GetArrayLength()>0?a[0]:default;
    static double? Num(JsonElement node,string key) => Get(node,key) is {ValueKind:JsonValueKind.Number} v && v.TryGetDouble(out var x) && double.IsFinite(x)?x:null;
    static int? Int(JsonElement node,string key) => (int?)Num(node,key);
    static string? Text(JsonElement node,string key) => Get(node,key) is {ValueKind:JsonValueKind.String} s ? s.GetString():null;
    static bool Yes(JsonElement node,string key) => Get(node,key).ValueKind==JsonValueKind.True;
    Task<byte[]> Data(string path,CancellationToken ct) => http.GetByteArrayAsync(path,ct);

    public async Task<Snapshot> PollAsync(CancellationToken ct,bool forceFresh=false)
    {
        uint owner = ListenerOwner.Find(plan.Port);
        if(owner==0) return ready?new("连接已断开"):Loading(default);
        if(!job.Owns(owner)) throw new InvalidOperationException("端口已被其他服务占用，当前管理器不会接管该服务。");
        if(!ready)
        {
            // Retry only transient startup failures and only after rechecking the
            // listener owner. Older builds without /models/sse are probed once.
            if(plan.Engine.Kind=="llama.cpp" && watchAttempts<3 &&
                (loadWatch==null || loadWatch is {IsCompletedSuccessfully:true, Result:true}))
            {
                loadSource??=CancellationTokenSource.CreateLinkedTokenSource(dispose.Token);
                watchAttempts++;
                loadWatch=WatchLoadAsync(loadSource.Token);
            }
            using var health=await http.GetAsync(plan.Engine.Kind=="Gufo"?"ready":"health",ct).ConfigureAwait(false);
            if (health.StatusCode==HttpStatusCode.ServiceUnavailable)
            {
                try
                {
                    using var pending=JsonDocument.Parse(await health.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                    return Loading(pending.RootElement);
                }
                catch(JsonException){return Loading(default);}
            }
            health.EnsureSuccessStatusCode();
            using var doc=JsonDocument.Parse(await health.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            var h=doc.RootElement;
            if(plan.Engine.Kind=="Gufo")
            {
                if(Text(h,"status")!="ready") return Loading(h);
                if(Text(h,"model")!=plan.Alias) throw new InvalidOperationException("Gufo 服务的模型 ID 与启动设置不同。");
                using var props=JsonDocument.Parse(await Data("props",ct).ConfigureAwait(false));
                imagesReported=Yes(Get(props.RootElement,"modalities"),"vision");
                if(imagesReported!=(plan.Vision!="off"))
                    throw new InvalidOperationException("Gufo 实际加载的视觉能力与启动设置不同，请检查 mmproj 文件。");
            }
            else if (plan.Engine.Kind=="llama.cpp")
            {
                if(Text(h,"status")!="ok") return Loading(h);
                using var m=JsonDocument.Parse(await Data("v1/models",ct).ConfigureAwait(false));
                if(Text(First(Get(m.RootElement,"data")),"id")!=plan.Alias)
                    throw new InvalidOperationException("当前 llama.cpp 实例的模型 ID 与启动配置不同。");
                try
                {
                    using var props=JsonDocument.Parse(await Data("props",ct).ConfigureAwait(false));
                    var vision=Get(Get(props.RootElement,"modalities"),"vision");
                    if(vision.ValueKind is JsonValueKind.True or JsonValueKind.False)imagesReported=vision.GetBoolean();
                }
                catch(Exception e) when(!ct.IsCancellationRequested && e is HttpRequestException or JsonException or OperationCanceledException) { }
            }
            else
            {
                if (Text(h,"service")!=plan.Engine.Kind.ToLowerInvariant()) throw new InvalidOperationException("服务类型与启动配置不符。");
                if (!Yes(h,"loaded")) return Loading(h);
                string expected=plan.Engine.Kind=="Strata"?EngineCommand.StrataModel(plan):plan.Alias;
                if (Text(h,"model")!=expected) throw new InvalidOperationException("当前服务的模型 ID 与启动配置不同。");
                if(Get(h,"images").ValueKind is JsonValueKind.True or JsonValueKind.False)imagesReported=Yes(h,"images");
                if(plan.Vision!="off" && imagesReported==false) log("当前服务未启用图片理解，已加载文本能力。");
                contextReported=Int(h,"max_context");
                if (Int(h,"max_context") is int context && context!=plan.ContextK*1024) log($"实际上下文为 {context} tokens。");
            }
            if(plan.Engine.Kind=="Basalt")
            {
                try
                {
                    using var props=JsonDocument.Parse(await Data("props",ct).ConfigureAwait(false));
                    var caps=Get(Get(props.RootElement,"basalt"),"capabilities");
                    answerNow=caps.ValueKind==JsonValueKind.Array && caps.EnumerateArray().Any(c=>c.ValueEquals("answer_now"));
                }
                catch(Exception e) when(!ct.IsCancellationRequested && e is HttpRequestException or JsonException or OperationCanceledException) { }
                streaming=StreamAsync(dispose.Token);
            }
            loadSource?.Cancel();
            meter.Loaded();ready=true;
        }
        if(plan.Engine.Kind is "llama.cpp" or "Gufo") return await LlamaAsync(ct).ConfigureAwait(false);
        if(!forceFresh && latest is { } frame && Stopwatch.GetElapsedTime(frame.Time).TotalMilliseconds<1750) return frame.Snapshot;
        // Read cumulative counters and queued work last, so even a short request that
        // finished while fetching /slots can invalidate the idle deadline.
        using var slots=plan.Engine.Kind=="Basalt" ? JsonDocument.Parse(await Data("slots",ct).ConfigureAwait(false)) : null;
        using var metrics=JsonDocument.Parse(await Data("metrics",ct).ConfigureAwait(false));
        return Decode(metrics.RootElement,slots?.RootElement??default);
    }

    private Snapshot Loading(JsonElement health)=>ReadLoading(health,progress??meter.Loading);

    private static double? Percent(JsonElement obj)=>Num(obj,"percent") is >=0 and <=100 and double pct?pct:null;

    // GUFO /ready and Basalt /health can return 503 with an actual load
    // milestone. Localize known messages only, never display arbitrary server text.
    internal static Snapshot ReadLoading(JsonElement health,Snapshot fallback)
    {
        var reported=Percent(health)??Percent(Get(health,"load"));
        if(reported==null&&Num(health,"progress") is >=0 and <=1 and double ratio)reported=ratio*100;
        var phase=Text(health,"message") switch
        {
            "Opening model"=>"打开模型文件",
            "Loading weights" or "loading the model's weights"=>"载入模型权重",
            "Preparing sessions and cache"=>"准备会话与缓存",
            "loading the n-gram table"=>"载入 n-gram 表",
            "waking the model"=>"唤醒模型",
            _=>null
        };
        if(phase!=null)return new(phase,Load:reported);
        return reported==null?fallback:new(fallback.State,Load:reported);
    }

    // Standalone llama-server b13171 serves /models/sse before /health becomes ready.
    // Each progress.value belongs to one stage, not a synthetic overall percentage.
    internal static (string Phase,double Percent)? ReadStage(JsonElement root,string alias)
    {
        if(Text(root,"event")!="status_change"||Text(root,"model")!=alias)return null;
        var data=Get(root,"data");
        if(Text(data,"status")!="loading")return null;
        var stage=Get(data,"progress");
        if(Num(stage,"value") is not double done||done<0||done>1)return null;
        string? current=Text(stage,"current");
        string name=current switch
        {
            "text_model"=>"加载主模型","mmproj" or "mmproj_model"=>"加载视觉组件",
            "spec_model" or "draft_model"=>"加载推测模型",_=>"加载中"
        };
        // llama.cpp resets the fraction for every component in the ordered list.
        var stages=Get(stage,"stages");
        if(current!=null&&stages.ValueKind==JsonValueKind.Array&&stages.GetArrayLength() is >1 and <=16)
        {
            for(int i=0;i<stages.GetArrayLength();i++)
                if(stages[i].ValueKind==JsonValueKind.String&&stages[i].ValueEquals(current))
                { name+=$" · {i+1}/{stages.GetArrayLength()}";break; }
        }
        return (name,done*100);
    }
    private async Task<bool> WatchLoadAsync(CancellationToken token)
    {
        try
        {
            using var response=await http.GetAsync("models/sse",HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)return response.StatusCode==HttpStatusCode.ServiceUnavailable;
            using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
            while(await reader.ReadLineAsync(token).ConfigureAwait(false) is string line)
            {
                if(!line.StartsWith("data:",StringComparison.Ordinal))continue;
                try
                {
                    using var doc=JsonDocument.Parse(line.AsMemory(5));
                    var root=doc.RootElement;
                    if(Text(root,"event")!="status_change"||Text(root,"model")!=plan.Alias)continue;
                    progress=ReadStage(root,plan.Alias) is { } next?new(next.Phase,Load:next.Percent):null;
                }
                catch(JsonException){ /* Ignore one malformed event without losing the next stage. */ }
            }
        }
        catch(Exception e) when(e is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        { /* A transient interruption may recover on the next owned poll. */ }
        finally{progress=null;}
        return !token.IsCancellationRequested;
    }

    // Keep only the latest SSE frame. Demand polling over /metrics remains available
    // if an engine version has no state stream or the publisher goes stale.
    async Task StreamAsync(CancellationToken ct)
    {
        try
        {
            using var response=await http.GetAsync("api/state/stream",HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
            while(await reader.ReadLineAsync(ct).ConfigureAwait(false) is string line)
            {
                if(!line.StartsWith("data:",StringComparison.Ordinal)) continue;
                using var data=JsonDocument.Parse(line.AsMemory(5));
                var root=data.RootElement;
                if (Get(root,"slots").ValueKind!=JsonValueKind.Array) continue;
                latest=new(Stopwatch.GetTimestamp(),Decode(root,Get(root,"slots")));
            }
        }
        catch(Exception ex)
        {
            if(!ct.IsCancellationRequested) log("实时推送不可用，已改用本机监控接口。"+ex.Message);
        }
        finally { latest=null; }
    }

    private Snapshot Decode(JsonElement root,JsonElement rows)
    {
        var live=Get(root,"live");
        var prior=First(Get(root,"requests"));
        var state=Text(live,"state");
        var queue=Int(live,"queued");
        bool strata=plan.Engine.Kind=="Strata";
        if(strata)
        {
            rows=Get(live,"slots");
            // A parallel admission can precede the worker's slot assignment.
            int waiting=Math.Max(Int(live,"waiting")??0,Int(live,"admitting")??0);
            if(waiting>0)queue=Math.Max(queue??0,waiting);
        }
        else
        {
            // Basalt's router may also have requests waiting outside the slot queue.
            if(Int(Get(live,"slots"),"queue_depth") is int depth && depth>=0)queue=Math.Max(queue??0,depth);
            if(Get(live,"queue") is {ValueKind:JsonValueKind.Array} pending && pending.GetArrayLength()>0)
                queue=Math.Max(queue??0,pending.GetArrayLength());
        }
        int? capacity=strata?Int(live,"parallel")??1:Int(Get(live,"slots"),"total");
        if(rows.ValueKind==JsonValueKind.Array && rows.GetArrayLength()>0) capacity=rows.GetArrayLength();
        int limit=Int(Get(root,"engine"),"max_context")??plan.ContextK*1024;
        var slots=new List<Slot>();
        var active=strata?Int(live,"running"):Int(Get(live,"slots"),"active");
        bool single=capacity==1 || active==1;
        string Stage(string? s) => s switch {
            "prefill" or "reading"=>"读取中",
            "thinking" or "reasoning" or "think"=>"思考中",
            "answer" or "answering" or "response" or "content"=>"回答中",
            "tool" or "tools"=>"工具调用", _=>"生成中"
        };
        if(rows.ValueKind==JsonValueKind.Array)
        {
            foreach(var row in rows.EnumerateArray())
            {
                string? step=Text(row,"state");
                if(!Yes(row,"is_processing") && (step=="idle" || (!strata && step==null))) continue;
                string? phase=Text(row,"phase")??(single?Text(live,"phase"):null);
                slots.Add(new(Int(row,"id")??Int(row,"slot")??slots.Count,Stage(step is "prefill" or "reading"?step:phase),
                    Int(row,"prompt_tokens")??0,Int(row,"generated")??0,Int(row,"n_ctx")??limit,Num(row,"tok_s"),Num(row,"ttft_s"),Text(row,"request_id")));
            }
        }
        if(strata && slots.Count==0 && state is "reading" or "generating")
        {
            slots.Add(new(0,Stage(state=="reading"?state:Text(live,"phase")),Int(live,"prompt_tokens")??0,
                Int(live,"generated")??0,limit,Num(live,"tok_s_mean")));
        }
        // /slots and /metrics are sampled separately. Never turn a positive signal
        // into zero because another field still describes an idle moment.
        int? running=Math.Max(active??0,slots.Count);
        bool validRows=rows.ValueKind==JsonValueKind.Array && rows.GetArrayLength()>0;
        if(running==0 && (state!="idle" || (!strata && (active!=0 || !validRows))))running=null;
        if(capacity>0 && running>capacity) running=capacity;
        double? speed=OutputSpeed(state,Num(live,"tok_s"),slots);
        double? inputSpeed=Num(live,"prefill_tok_s_mean");
        if(inputSpeed==null && Num(prior,"prompt_ms") is double ms && ms>0 && Num(prior,"prompt_tokens") is double prompt)
            inputSpeed=(prompt-(Num(prior,"reused")??0))*1000/ms;
        var first=slots.Select(s=>s.First).LastOrDefault(v=>v!=null)??Num(prior,"ttft_s");
        string label=state switch {"idle" when running>0=>"正在处理","idle" when running==null=>"监控暂不可用",
            "idle"=>"已就绪","generating"=>"正在生成","reading"=>"读取输入","loading"=>"加载中","unloaded"=>"已卸载","asleep"=>"休眠中",_=>"运行中"};
        return new(label,state is not ("loading" or "unloaded" or "starting"),speed,Num(prior,"decode_tok_s"),running,capacity,
            queue,first,inputSpeed,slots.ToArray(),state=="loading"?Percent(Get(live,"load")):null,answerNow,meter.FromJson(root))
            {ReportedContext=Int(Get(root,"engine"),"max_context")??contextReported,ImagesEnabled=imagesReported};
    }

    // A live rate belongs on the output chart only when a slot has actually
    // produced tokens. Basalt's metrics and slots can straddle a phase change.
    internal static double? OutputSpeed(string? state,double? decodeRate,IReadOnlyList<Slot> slots)
    {
        if(state is "idle" or "reading" or "prefill")return 0;
        if(state!="generating")return null;
        if(!slots.Any(slot=>slot.Generated>0 && slot.Stage!="读取中"))return 0;
        return decodeRate is >=0 and double rate && double.IsFinite(rate)?rate:null;
    }

    readonly Dictionary<int,Queue<(long Time,int TaskId,int Count)>> windows=new();
    double? lastRate, lastPrompt;
    async Task<Snapshot> LlamaAsync(CancellationToken ct)
    {
        using var data=JsonDocument.Parse(await Data("slots",ct).ConfigureAwait(false));
        string? metrics=null;
        try { metrics=await http.GetStringAsync("metrics",ct).ConfigureAwait(false); }
        catch(HttpRequestException) {}
        return DecodeLlamaSlots(data.RootElement,metrics);
    }

    Snapshot DecodeLlamaSlots(JsonElement rows,string? metrics)
    {
        if(rows.ValueKind!=JsonValueKind.Array)throw new JsonException("无法读取引擎槽位");
        bool gufo=plan.Engine.Kind=="Gufo";
        bool known=rows.GetArrayLength()>0;
        var now=Stopwatch.GetTimestamp();
        var slots=new List<Slot>();
        double? speed=0;
        foreach(var row in rows.EnumerateArray())
        {
            int id=Int(row,"id")??slots.Count;
            if(!Yes(row,"is_processing"))
            {
                if(Get(row,"is_processing").ValueKind!=JsonValueKind.False)known=false;
                windows.Remove(id);continue;
            }
            var next=Get(row,"next_token");
            if(next.ValueKind==JsonValueKind.Array) next=First(next);
            int? generated=Int(next,"n_decoded")??Int(row,"n_decoded");
            double? rate=null;
            if(Int(row,"id_task") is int task && generated.HasValue)
            {
                if(!windows.TryGetValue(id,out var q)) windows[id]=q=new();
                if(q.Count>0 && (q.Peek().TaskId!=task || generated.Value<q.Last().Count)) q.Clear();
                while(q.Count>0 && Stopwatch.GetElapsedTime(q.Peek().Time,now).TotalSeconds>3.3) q.Dequeue();
                if(q.Count>0 && Stopwatch.GetElapsedTime(q.Peek().Time,now).TotalSeconds>0.10)
                    rate=(generated.Value-q.Peek().Count)/Stopwatch.GetElapsedTime(q.Peek().Time,now).TotalSeconds;
                q.Enqueue((now,task,generated.Value));
            }
            if(gufo && rate==null && generated>0 && Num(row,"predicted_ms") is double ms && ms>0)
                rate=generated*1000.0/ms;
            if(generated==0) rate=0;
            speed+=rate;
            int context=Int(row,"n_prompt_tokens")??Int(row,"n_tokens")??0;
            int prompt=Int(row,"n_prompt_tokens_processed") is int done && (done>0 || gufo)?
                done+(Int(row,"n_prompt_tokens_cache")??0):Math.Max(0,context-(generated??0));
            slots.Add(new(id,generated==0?"读取中":"生成中",prompt,
                generated??0,Int(row,"n_ctx")??plan.ContextK*1024,rate));
        }
        int? queue=null,processing=null;
        if(metrics!=null)
        {
            foreach(var line in metrics.AsSpan().EnumerateLines())
            {
                if(!line.StartsWith("llamacpp:",StringComparison.Ordinal))continue;
                int i=line.IndexOfAny(' ','\t');
                if(i<0)continue;
                var key=line[..i];
                var value=line[(i+1)..].TrimStart();
                int end=value.IndexOfAny(' ','\t');
                if(end>=0)value=value[..end];
                if(!double.TryParse(value,System.Globalization.CultureInfo.InvariantCulture,out var n)
                    || !double.IsFinite(n) || n<0)continue;
                if(n<=int.MaxValue && n==Math.Truncate(n))
                {
                    if(key.SequenceEqual("llamacpp:requests_deferred"))queue=(int)n;
                    if(key.SequenceEqual("llamacpp:requests_processing"))processing=(int)n;
                }
                if(n>0 && key.SequenceEqual("llamacpp:predicted_tokens_seconds"))lastRate=n;
                if(n>0 && key.SequenceEqual("llamacpp:prompt_tokens_seconds"))lastPrompt=n;
            }
        }
        int? running=Math.Max(processing??0,slots.Count);
        if(!known && running==0)running=null;
        var label=running==null?"监控暂不可用":running==0?"已就绪":slots.TrueForAll(s=>s.Generated==0)?"读取输入":"生成中 · 估算";
        return new(label,true,speed,lastRate,running,rows.GetArrayLength(),queue,Prefill:lastPrompt,Slots:slots.ToArray(),Usage:EngineMeasurements.Prometheus(plan.Engine.Kind,metrics))
            {ReportedContext=Int(First(rows),"n_ctx"),ImagesEnabled=imagesReported};
    }

    public void Dispose()
    {
        dispose.Cancel();
        loadSource?.Dispose();
        http.Dispose();
        dispose.Dispose();
    }
}
