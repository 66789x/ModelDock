using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModelDock;

/// <summary>One counter set per launched engine. Polling and SSE publish the same cumulative values.</summary>
internal sealed class EngineMeasurements(string kind)
{
    private readonly object sync=new();
    private readonly record struct Counts(long? Input,long? Output,long? Cache,long? Requests)
    {
        public bool Empty=>Input==null&&Output==null&&Cache==null&&Requests==null;
        public bool Complete=>Input!=null&&Output!=null&&Cache!=null&&Requests!=null;
        public bool Declined(Counts prior)=>Input<prior.Input||Output<prior.Output||Cache<prior.Cache||Requests<prior.Requests;
        public Counts Delta(Counts baseline,Counts carry)=>new(
            Diff(Input,baseline.Input,carry.Input),Diff(Output,baseline.Output,carry.Output),
            Diff(Cache,baseline.Cache,carry.Cache),Diff(Requests,baseline.Requests,carry.Requests));
        private static long? Diff(long? current,long? before,long? previous)
        {
            if(current==null||current<before)return null;
            long delta=current.Value-(before??0);
            return delta<=long.MaxValue-(previous??0)?delta+(previous??0):null;
        }
    }
    private Counts baseline,carry,last;
    private long? epoch;
    private bool uncertainBaseline;
    // A log line may update the label and its measured fraction together.
    private volatile Snapshot loading=new("加载中");
    private volatile bool ready;
    public void Loaded()=>ready=true;
    public Snapshot Loading=>loading;
    public string LoadingStage=>loading.State;
    public void Observe(string line)
    {
        if(ready)return;
        if(kind=="Basalt"&&line.StartsWith("[server]",StringComparison.Ordinal))
        {
            var text=line.AsSpan(8).TrimStart();
            if(text.StartsWith("planning weight allocation"))loading=new("规划权重分配");
            else if(text.StartsWith("loading model weights"))
            {
                // Older Basalt builds also print a rounded GiB ratio. Never treat
                // memory placement, free space or speculative acceptance as progress.
                var m=Regex.Match(text.ToString(),@"^loading model weights\s+\[[^]]*\]\s+(\d+(?:\.\d+)?)/(\d+(?:\.\d+)?)\s*GiB\b");
                if(m.Success&&double.TryParse(m.Groups[1].Value,CultureInfo.InvariantCulture,out double done)&&
                    double.TryParse(m.Groups[2].Value,CultureInfo.InvariantCulture,out double total)&&
                    double.IsFinite(total)&&total>0&&done<=total)
                    loading=new("载入模型权重",Load:done/total*100);
            }
            else if(text.StartsWith("starting")||text.StartsWith("placed"))loading=new("载入模型权重");
            else if(text.StartsWith("loaded")||text.StartsWith("weights  loaded"))loading=new("正在启动服务");
            else if(text.StartsWith("ready"))loading=new("正在初始化模型");
            return;
        }
        if(kind=="Strata"){
            if(line.Contains("Preparing private model cache"))loading=new("检查模型缓存");
            else if(line.Contains("Converting the model for the main engine"))loading=new("首次准备模型缓存");
            else if(line.Contains("layer ")&&line.Contains(" done")){
                var layer=Regex.Match(line,@"\blayer (\d{1,5}) done\b");
                if(layer.Success)loading=new("准备模型缓存  ·  已转换层 "+layer.Groups[1].Value);
            }
            else if(line.Contains("Making the engine pack"))loading=new("构建本地推理包");
            else if(line.Contains("Converting the draft layer"))loading=new("准备推测解码组件");
            else if(line.Contains("Converting the picture reader"))loading=new("准备图片理解组件");
            else if(line.Contains("loading the vision encoder")||line.Contains("starting the vision encoder"))loading=new("载入视觉编码器");
            else if(line.Contains("loading the model"))loading=new("正在初始化模型");
            else if(line.Contains("experts loaded:"))loading=new("已载入专家权重");
            else if(line.Contains("filling the GPU's expert cache"))loading=new("填充显存中的专家缓存");
            else if(line.Contains("[strata] almost ready")||line.StartsWith("ready:"))loading=new("正在启动服务");
        }
        if(line.Contains("reading the model's weights",StringComparison.OrdinalIgnoreCase)||
            line.Contains("load_model: loading model",StringComparison.OrdinalIgnoreCase))
            loading=new("读取模型权重");
        else if(line.Contains("llama threadpool init",StringComparison.OrdinalIgnoreCase))
            loading=new("初始化推理线程");
        else if(line.Contains("load_model: initializing, n_slots",StringComparison.OrdinalIgnoreCase))
            loading=new("准备并发槽位");
        else if(line.Contains("loaded multimodal model",StringComparison.OrdinalIgnoreCase))
            loading=new("已载入视觉组件");
        else if(line.Contains("server_run_i: model loaded",StringComparison.OrdinalIgnoreCase))
            loading=new("正在启动服务");
        else if(line.StartsWith("loading the model",StringComparison.OrdinalIgnoreCase))
            loading=new("正在初始化模型");
    }
    public static EngineMeasurements Prepare(string kind,EngineCommand command)
    {
        var meter=new EngineMeasurements(kind);
        if(kind!="Basalt")return meter;
        // The standalone Basalt launcher persists counters beside its config. Capture them before
        // starting the process, so old requests are not attributed to the current day on restart.
        int i=Array.IndexOf(command.Args,"--config");
        if(i<0||i+1>=command.Args.Length){meter.uncertainBaseline=true;return meter;}
        string path=Path.ChangeExtension(command.Args[i+1],".totals.json");
        try
        {
            using var file=File.OpenRead(path);
            if(file.Length>32768){meter.uncertainBaseline=true;return meter;}
            using var saved=JsonDocument.Parse(file);
            meter.baseline=JsonCounts(saved.RootElement,true);
        }
        catch(FileNotFoundException){}
        catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException)
        {
            meter.uncertainBaseline=true;
        }
        return meter;
    }

    static long? Count(JsonElement obj,string property)
    {
        if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty(property,out var value)||value.ValueKind!=JsonValueKind.Number)return null;
        if(value.TryGetInt64(out var n)&&n>=0)return n;
        return DecimalCount(value.GetRawText());
    }
    static long? DecimalCount(ReadOnlySpan<char> text)=>
        decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&
        n>=0&&n<=long.MaxValue&&decimal.Truncate(n)==n?(long)n:null;
    static Counts JsonCounts(JsonElement t,bool basalt)=>new(Count(t,basalt?"prompt":"prompt_tokens"),
        Count(t,basalt?"written":"output_tokens"),Count(t,"reused"),Count(t,"requests"));

    public UsageTotals? FromJson(JsonElement root)
    {
        if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("totals",out var totals))return null;
        var raw=JsonCounts(totals,kind=="Basalt");
        if(raw.Empty)return null;
        var since=Count(totals,"since");
        lock(sync)
        {
            if(uncertainBaseline&&epoch==null&&last.Empty)baseline=raw;
            if(since<epoch)return Summary(last);
            if(!last.Empty&&since>epoch)
            {
                // A server-side totals reset starts a new accounting window.
                carry=last;
                baseline=default;
            }
            if(last.Empty&&raw.Declined(baseline))baseline=default;
            var value=raw.Delta(baseline,carry);
            // An older SSE frame may arrive just after a newer HTTP snapshot.
            if(!value.Declined(last))
            {
                last=value;
                epoch=since??epoch;
            }
            return Summary(last);
        }
    }
    UsageTotals Summary(Counts c)
    {
        long? cache=c.Cache>c.Input?null:c.Cache;
        return new(c.Input,c.Output,cache,c.Requests,c.Complete&&cache!=null&&!uncertainBaseline,
            kind+" /metrics",uncertainBaseline?"自首次采样起，含外部调用":"已结束请求，含外部调用",c.Input-cache);
    }

    // llama.cpp and Gufo both export a prompt total EXCLUDING reused tokens.
    // Gufo v0.43 also exports a histogram per successful request. Never substitute
    // request gauges, decode calls, slot IDs, or sampled throughput for counters.
    public static UsageTotals? Prometheus(string kind,string? metrics)
    {
        if(string.IsNullOrEmpty(metrics))return null;
        long? input=null,cached=null,generated=null,requests=null;
        foreach(var line in metrics.AsSpan().EnumerateLines())
        {
            if(line.IsEmpty||line[0]=='#')continue;
            int split=line.IndexOfAny(' ','\t');
            if(split<=0)continue;
            var name=line[..split];
            var rest=line[(split+1)..].TrimStart();
            int end=rest.IndexOfAny(' ','\t');
            var number=end<0?rest:rest[..end];
            if(name.SequenceEqual("llamacpp:prompt_tokens_total"))input=DecimalCount(number);
            else if(name.SequenceEqual("llamacpp:prompt_tokens_cached_total"))cached=DecimalCount(number);
            else if(name.SequenceEqual("llamacpp:tokens_predicted_total"))generated=DecimalCount(number);
            else if(kind=="Gufo"&&name.SequenceEqual("gufo_request_prompt_tokens_count"))requests=DecimalCount(number);
        }
        if(input==null&&generated==null&&cached==null&&requests==null)return null;
        long? total=input<=long.MaxValue-cached?input+cached:null;
        return new(total,generated,cached,requests,total!=null&&generated!=null&&requests!=null,
            kind+" /metrics",requests.HasValue?"引擎累计，含外部调用，按成功请求计数":"引擎累计，含外部调用，未报告请求数",input);
    }
}
