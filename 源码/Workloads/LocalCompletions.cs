using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

// These requests are sent only to the loopback port of a running, manager-owned engine.
// Never follow a redirect or use an OS proxy for prompts and images.
internal sealed record PromptTurn(string Role, string Text, string? ImageUri = null)
{
    public object ToMessage() => new
    {
        role = Role,
        content = ImageUri is null ? (object)Text : new object[]
        {
            new { type = "text", text = Text },
            new { type = "image_url", image_url = new { url = ImageUri } }
        }
    };
}

internal sealed record CompletionDelta(string Answer, string Reasoning, string? RequestId);
public sealed record CompletionStats(int Prompt, int Cached, int Generated, double PromptMs, double GenerateMs,
    double? FirstMs, double ElapsedMs, string Finish);

// Some templates put a leading <think> segment in the content stream. Delimiters can span chunks.
// Literal tags in a normal answer, including code examples, must remain untouched.
internal sealed class ReasoningStream
{
    const string Start="<think>", End="</think>";
    string pending="";
    enum Phase { Leading, Thinking, Answer }
    Phase phase;
    public (string Answer,string Thought) Split(string text,bool final=false)
    {
        if(phase==Phase.Answer)return (text,"");
        string input=pending+text;
        pending="";
        if(phase==Phase.Leading)
        {
            var head=input.TrimStart();
            if(head.StartsWith(Start,StringComparison.Ordinal))
            {
                input=head[Start.Length..];
                phase=Phase.Thinking;
            }
            else if(!final && input.Length<256 && Start.StartsWith(head,StringComparison.Ordinal))
            {
                pending=input;
                return ("","");
            }
            else {phase=Phase.Answer;return (input,"");}
        }
        int close=input.IndexOf(End,StringComparison.Ordinal);
        if(close>=0)
        {
            phase=Phase.Answer;
            return (input[(close+End.Length)..],input[..close]);
        }
        if(!final)
        {
            int last=input.LastIndexOf('<');
            if(last>=0 && input.Length-last<End.Length && End.StartsWith(input[last..],StringComparison.Ordinal))
            {
                pending=input[last..];
                input=input[..last];
            }
        }
        return ("",input);
    }
}

internal static class LocalCompletions
{
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    static string Url(int port, string route) => $"http://127.0.0.1:{port}/{route}";

    static async Task CheckAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string detail = response.ReasonPhrase ?? "";
        try
        {
            await using var s = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var read = new StreamReader(s);
            char[] head = new char[1024];
            int n = await read.ReadBlockAsync(head.AsMemory(), ct).ConfigureAwait(false);
            if (n > 0) detail = new string(head, 0, n);
            using var err = JsonDocument.Parse(detail);
            detail = Field(Field(err.RootElement,"error"),"message").ToString() is { Length: >0 } text ? text : detail;
        }
        catch (JsonException) { }
        throw new InvalidOperationException($"本机服务返回 {(int)response.StatusCode}  {detail[..Math.Min(300, detail.Length)]}");
    }

    public static async Task<WorkloadCaps?> ModelCapsAsync(int port,string alias, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var response = await Http.GetAsync(Url(port, "v1/models"), timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        using var props = await response.Content.ReadFromJsonAsync<JsonDocument>(timeout.Token).ConfigureAwait(false);
        if (props==null || Field(props.RootElement,"data") is not {ValueKind: JsonValueKind.Array} models) return null;
        var row=models.EnumerateArray().FirstOrDefault(item=>Text(item,"id")==alias);
        if(row.ValueKind!=JsonValueKind.Object)return null;
        var inputs=Field(Field(row,"architecture"),"input_modalities");
        var reasoning=Field(row,"reasoning");
        var efforts=Field(reasoning,"supported_efforts");
        string level=Text(reasoning,"default_effort");
        return new(inputs.ValueKind==JsonValueKind.Array?inputs.EnumerateArray().Any(e=>e.ToString()=="image"):null,
            EffortList(efforts),level.Length==0?null:level);
    }

    static string[]? EffortList(JsonElement values)=>values.ValueKind==JsonValueKind.Array?
        values.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!)
            .Where(v=>v is "none" or "off" or "on" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max")
            .Select(v=>v=="off"?"none":v).Distinct().ToArray():null;

    // /props reports the loaded projector, not merely the presence of a file.
    // llama.cpp separately tests which levels render different prompts. A template
    // can have an enable_thinking switch without supporting any independent levels.
    internal static WorkloadCaps ReadProps(JsonElement root,bool llama)
    {
        bool? images=Field(Field(root,"modalities"),"vision").ValueKind switch
        {
            JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null
        };
        if(!llama)return new(images,null);
        var template=Text(root,"chat_template");
        var caps=Field(root,"chat_template_caps");
        var levels=EffortList(Field(caps,"reasoning_effort_levels"));
        var rejected=EffortList(Field(caps,"reasoning_effort_rejected"));
        if(rejected!=null&&levels!=null)levels=levels.Except(rejected).ToArray();
        bool? toggle=template.Length>0?template.Contains("enable_thinking",StringComparison.Ordinal):null;
        return new(images,levels,null,toggle);
    }

    internal static async Task<WorkloadCaps?> ModelCapsAsync(RunPlan plan,CancellationToken ct)
    {
        if(plan.Engine.Kind is not ("llama.cpp" or "Gufo"))
            return await ModelCapsAsync(plan.Port,plan.Alias,ct).ConfigureAwait(false);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var response=await Http.GetAsync(Url(plan.Port,"props"),timeout.Token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)return null;
        using var props=await response.Content.ReadFromJsonAsync<JsonDocument>(timeout.Token).ConfigureAwait(false);
        return props==null?null:ReadProps(props.RootElement,plan.Engine.Kind=="llama.cpp");
    }

    public static async Task AnswerAsync(int port, string requestId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requestId)) throw new InvalidOperationException("还未取得请求 ID。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await Http.PostAsJsonAsync(Url(port, "v1/answer_now"),
            new { request_id = requestId }, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            throw new InvalidOperationException("当前请求已不在思考阶段。");
        await CheckAsync(response, timeout.Token).ConfigureAwait(false);
    }

    static JsonElement Field(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var v) ? v : default;
    static string Text(JsonElement e, string key) => Field(e,key) is { ValueKind: JsonValueKind.String } s ? s.GetString()! : "";
    static int Count(JsonElement e, string key, int fallback) =>
        Field(e,key) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int value) && value >= 0 ? value : fallback;
    static double Time(JsonElement e, string key, double fallback) =>
        Field(e,key) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double v) && v >= 0 && double.IsFinite(v) ? v : fallback;

    // Also used by the benchmark runner. Measure the first content token, not the SSE header
    // or a role-only event. Always trust engine usage and timings over chunk counts.
    public static async Task<CompletionStats> StreamAsync(int port, string model, IEnumerable<PromptTurn> turns,
        string effort, int maxTokens, double? temperature, bool benchmark, Action<CompletionDelta>? receive, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var idleLimit=TimeSpan.FromMinutes(30);
        timeout.CancelAfter(idleLimit);
        var token = timeout.Token;
        var body = new Dictionary<string,object>
        {
            ["model"] = model, ["stream"] = true, ["messages"] = turns.Select(t => t.ToMessage()).ToArray(),
            ["stream_options"] = new { include_usage = true }, ["max_tokens"] = maxTokens
        };
        if (temperature is not null) body["temperature"] = temperature.Value;
        if (benchmark) body["seed"] = 42;
        if (effort is "none" or "off")
        {
            body["reasoning_effort"] = "none";
            body["chat_template_kwargs"] = new { enable_thinking = false };
        }
        else if(effort=="on")body["chat_template_kwargs"]=new { enable_thinking=true };
        else if(effort is "minimal" or "low" or "medium" or "high" or "xhigh" or "max")
        {
            body["reasoning_effort"]=effort;
            // Explicitly undo a server-wide --reasoning off for this request.
            body["chat_template_kwargs"]=new { enable_thinking=true };
        }

        using var post = new HttpRequestMessage(HttpMethod.Post, Url(port, "v1/chat/completions")) { Content = JsonContent.Create(body) };
        long start = Stopwatch.GetTimestamp();
        using var response = await Http.SendAsync(post, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        timeout.CancelAfter(idleLimit);
        await CheckAsync(response, token).ConfigureAwait(false);
        string? id = response.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
        if (!string.IsNullOrWhiteSpace(id)) receive?.Invoke(new("","",id));
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var read = new StreamReader(stream, Encoding.UTF8);
        int prompt = -1, generated = -1, cache = -1;
        int evaluated = -1, timedCache = -1, predicted = -1;
        double promptMs = 0, generateMs = 0;
        double? first = null;
        bool done = false;
        var split=new ReasoningStream();
        int returned=0;
        void Emit(string answer,string thought)
        {
            if(answer.Length==0 && thought.Length==0)return;
            returned+=answer.Length+thought.Length;
            if(returned>4_000_000)throw new IOException("单次输出过长，已保留收到的内容。");
            receive?.Invoke(new(answer,thought,id));
        }
        string finish = "";
        while (await read.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:",StringComparison.Ordinal)) continue;
            string payload = line[5..].Trim();
            if (payload == "[DONE]") { done = true; break; }
            if (payload.Length == 0) continue;
            // A long generation can take hours. Ignore blank lines and keepalive comments.
            timeout.CancelAfter(idleLimit);
            using var chunk = JsonDocument.Parse(payload);
            var root = chunk.RootElement;
            var error = Field(root,"error");
            if (error.ValueKind is JsonValueKind.String or JsonValueKind.Object)
                throw new InvalidOperationException("本机推理中断  " + (Text(error,"message") is { Length: >0 } detail ? detail : error.ToString()));
            if(id==null && Text(root,"id") is { Length: >0 } chunkId)
            {
                id=chunkId;
                receive?.Invoke(new("","",id));
            }
            var usage = Field(root,"usage");
            var timings = Field(root,"timings");
            // Usage already includes cached input. Keep the engine's evaluation-only counters separate
            // so later timing-only chunks cannot replace an inclusive total from an earlier usage event.
            prompt = Count(usage,"prompt_tokens",Count(usage,"input_tokens",prompt));
            cache = Count(Field(usage,"prompt_tokens_details"),"cached_tokens",
                Count(Field(usage,"input_tokens_details"),"cached_tokens",Count(usage,"cached_tokens",cache)));
            generated = Count(usage,"completion_tokens",Count(usage,"output_tokens",generated));
            evaluated = Count(timings,"prompt_n",evaluated);
            timedCache = Count(timings,"cache_n",timedCache);
            predicted = Count(timings,"predicted_n",predicted);
            promptMs = Time(timings,"prompt_ms",promptMs);
            generateMs = Time(timings,"predicted_ms",generateMs);
            if (Field(root,"choices") is not { ValueKind: JsonValueKind.Array } choices || choices.GetArrayLength()==0) continue;
            var choice = choices[0];
            var delta = Field(choice,"delta");
            if (Text(choice,"finish_reason") is { Length: >0 } reason) finish = reason;
            string answer = Text(delta,"content"), thinking = Text(delta,"reasoning_content");
            if (thinking.Length == 0) thinking = Text(delta,"reasoning");
            if (thinking.Length == 0) thinking = Text(delta,"thinking");
            if (answer.Length == 0 && thinking.Length == 0) continue;
            first ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var parts=split.Split(answer);
            Emit(parts.Answer,thinking+parts.Thought);
        }
        token.ThrowIfCancellationRequested();
        if (!done && finish.Length == 0) throw new IOException("流式连接提前结束，回复不完整。");
        var tail=split.Split("",true);
        Emit(tail.Answer,tail.Thought);
        if (first is null || returned==0) throw new IOException("模型没有返回文字，请检查模型模板和输出上限。");
        if(cache<0)cache=timedCache;
        if(prompt<0 && evaluated>=0 && (long)evaluated+Math.Max(cache,0)<=int.MaxValue)
            prompt=evaluated+Math.Max(cache,0);
        if(prompt>=0 && cache>prompt)cache=-1;
        if(generated<0)generated=predicted;
        return new(prompt,cache,generated,promptMs,generateMs,first, Stopwatch.GetElapsedTime(start).TotalMilliseconds,finish);
    }
}
