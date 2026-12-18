using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

internal sealed record BenchEntry(string Group, string Test, int Lane, CompletionStats Stats, double BatchMs, string PromptHash);

internal sealed record BenchRecord(string Title, string Device, DateTimeOffset Created, RunPlan Plan,
    BenchEntry[] Samples, string Method = "ModelDock-v1")
{
    public const string Legacy = "Basalt-20261218";
    public static string Source => Path.Combine(DefaultFolders.Engines, "Basalt", "对比测试", "20261218-073-080", "明细.csv");
    const string LegacyDigest = "65733B6DD86C3A4F9466A908FE3EDFB882C0BDBFA98F50A7090224AA6DBE2059";
    public string Version => Plan.Engine.Kind + " " + Plan.Engine.Version +
        (string.IsNullOrEmpty(Plan.Engine.Backend) ? "" : " · " + Plan.Engine.Backend);
    public override string ToString() => $"{Created.LocalDateTime:MM-dd HH:mm}  ·  {Version}  ·  {Title}";

    public static BenchRecord[] Import(string path)
    {
        var file = new FileInfo(path);
        if (file.Length > 4_194_304) throw new InvalidDataException("性能文件过大，请选择小于 4 MiB 的记录。");
        byte[] bytes = File.ReadAllBytes(path);
        if (file.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            if (Convert.ToHexString(SHA256.HashData(bytes)) != LegacyDigest)
                throw new InvalidDataException("这不是本机原版 Basalt 对测明细。请导入 ModelDock 导出的 JSON 或原始 74 条明细 CSV。");
            return ReadLegacy(bytes);
        }
        var items = JsonSerializer.Deserialize<BenchRecord[]>(bytes);
        if (items is null || items.Length is < 1 or > 20) throw new InvalidDataException("未找到可导入的记录。");
        return items.Select(Validate).ToArray();
    }

    static BenchRecord Validate(BenchRecord? item)
    {
        if (item?.Samples is null || item.Samples.Length is < 1 or > 500 || item.Title is not { Length: >0 and <=512 } ||
            item.Device is not { Length: >0 and <=512 } ||
            item.Method is not (Legacy or "ModelDock-v1") || item.Plan?.Model?.Path is null ||
            item.Plan.Engine?.Kind is not ("Basalt" or "Strata" or "llama.cpp" or "Gufo") ||
            item.Plan.Engine.Version is not { Length: >0 and <=128 } || item.Plan.Port is < 1 or > 65535 ||
            item.Plan.Model.Name is not {Length: >0 and <=512} || item.Plan.Alias is not { Length: >0 and <=256 } ||
            item.Plan.KV is not {Length: >0 and <=64} || item.Plan.Draft is not {Length: >0 and <=64} ||
            item.Plan.Vision is not ("off" or "dynamic" or "gpu" or "cpu") ||
            item.Plan.Effort is not ("none" or "default" or "low" or "medium" or "high") ||
            item.Plan.Gpu is <0 or >64 || item.Plan.Temperature is <0 or >10 || item.Plan.MaxTokens is <1 or >10000000 ||
            item.Plan.Parallel is < 1 or > 64 || item.Plan.ContextK is < 1 or > 8192 ||
            item.Samples.Any(x => x?.Stats == null || x.Stats.Generated is <1 or >10000000 ||
                x.Stats.GenerateMs is <0 or >86400000 or (>0 and <0.00001) ||
                x.BatchMs is <0.00001 or >86400000 || x.Stats.ElapsedMs is <=0 or >86400000 ||
                x.Group is not {Length: >0 and <=96} || x.PromptHash is not {Length:64} ||
                x.Test is not ("short" or "long" or "four" or "two" or "deep")))
            throw new InvalidDataException("检测到不完整的测速数据，请检查文件。");
        return ReportOnly(item);
    }

    // Preserve backend identity across exports. The shell resolves files against the local catalog.
    static BenchRecord ReportOnly(BenchRecord item)
    {
        var p = item.Plan;
        var backend=p.Engine.Backend?.Trim().ToUpperInvariant() switch
        {
            null or "" => "",
            "CUDA" => "CUDA",
            "HIP" => "HIP",
            "VULKAN" => "Vulkan",
            "CPU" => "CPU",
            "自动" => "自动",
            _ => throw new InvalidDataException("测速记录中的引擎后端无法识别。")
        };
        var model = new ModelPack(p.Model.Name, p.Model.Path, p.Engine.Kind=="Gufo"?"llama.cpp":p.Engine.Kind);
        var engine = new EngineInfo(p.Engine.Kind, p.Engine.Version, "", backend);
        return item with { Plan = p with { Model = model, Engine = engine } };
    }

    static BenchRecord[] ReadLegacy(byte[] bytes)
    {
        const string name = "Qwen4-35B-A3B   /   SC117 · NVFP4";
        string path = Path.Combine(DefaultFolders.Models, "qwen4-35b-a3b", "Basalt-NVFP4-SC117", "Qwen4-35B-A3B-abliterated-NVFP4.basalt");
        var model = new ModelPack(name, path, "Basalt");
        var lines = Encoding.UTF8.GetString(bytes).Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Select(line => line.Trim().Split(',')).ToArray();
        return new[] { "A", "B" }.Select(prefix =>
        {
            var plan = new RunPlan(model, new EngineInfo("Basalt", prefix=="A"?"0.7.3":"0.8.0","","CUDA"), Effort:"none");
            var data = lines.Where(x => x[0].StartsWith(prefix,StringComparison.Ordinal)).Select(x =>
            {
                int N(int i) => int.Parse(x[i], CultureInfo.InvariantCulture);
                double D(int i) => double.Parse(x[i], CultureInfo.InvariantCulture);
                return new BenchEntry(x[0]+"-"+x[1], x[1].TrimEnd('0','1','2'), N(2),
                    new(N(3),N(4),N(5),D(6),D(7),null,D(10)*1000,"length"), D(11)*1000, x[13]);
            }).ToArray();
            return new BenchRecord(name, "RTX 5070 Ti  16 GB     /     驱动 621.47",
                new DateTimeOffset(2026,12,18,0,0,0,TimeSpan.FromHours(8)), plan, data, Legacy);
        }).ToArray();
    }

    public BenchScore? Calculate(string name)
    {
        var rows = Samples.Where(x=>x.Test==name).ToArray();
        if (rows.Length == 0) return null;
        var batches = rows.GroupBy(x=>x.Group).Select(x=>x.Max(y=>y.BatchMs)).ToArray();
        var batch = name is "two" or "four";
        double elapsed = batch ? batches.Sum() : rows.Sum(x => x.Stats.GenerateMs);
        // Do not substitute wall time for absent per-request decode timing.
        var rate = elapsed > 0 && (batch || rows.All(x=>x.Stats.GenerateMs > 0))
            ? (double?)(1000*rows.Sum(x=>(double)x.Stats.Generated)/elapsed) : null;
        return new(rate, batches.Length, batches.Average()/1000, rows.Average(x=>x.Stats.Generated),rows.Average(x=>x.Stats.Prompt));
    }

    public static string Json(BenchRecord[] items) => JsonSerializer.Serialize(items.Select(ReportOnly), new JsonSerializerOptions { WriteIndented = true });
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder,$"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.json");
        var tmp = path + ".part";
        File.WriteAllText(tmp, Json(new[] { this }));
        File.Move(tmp,path);
        return path;
    }
}

internal sealed record BenchScore(double? Rate, int Count, double Wall, double Output, double Input);

internal static class BenchRunner
{
    public static async Task<BenchRecord> RunAsync(RunPlan plan, string device, int rounds, bool useLong, int lanes,
        IProgress<string> progress, CancellationToken ct, Action<RunPlan,CompletionStats>? completed=null)
    {
        var started = DateTimeOffset.Now;
        var samples = new List<BenchEntry>();
        async Task Group(string test, string[] prompts, int limit, int round)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(test switch
            {
                "warm" => "预热，不计入结果",
                "long" => $"第 {round}/{rounds} 轮   ·   长输入",
                "short" => $"第 {round}/{rounds} 轮   ·   短输入",
                _ => $"第 {round}/{rounds} 轮   ·   {prompts.Length} 路并发"
            });
            // Hashing and prompt construction are outside the measured interval.
            var digests = prompts.Select(p=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p)))).ToArray();
            async Task<CompletionStats> Request(string text)
            {
                var stats=await LocalCompletions.StreamAsync(plan.Port,plan.Alias,
                    new[]{ new PromptTurn("user",text) }, "none",limit,0,true,null,ct).ConfigureAwait(false);
                completed?.Invoke(plan,stats);
                return stats;
            }
            long start = Stopwatch.GetTimestamp();
            var jobs = prompts.Select(Request).ToArray();
            var stats = await Task.WhenAll(jobs).ConfigureAwait(false);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (test=="warm") return;
            for (int i=0; i<stats.Length; i++)
            {
                if (stats[i].Generated < 1) throw new InvalidOperationException("当前服务未提供输出 token 数，无法可靠测速。");
                samples.Add(new(test+"-"+round,test,i+1,stats[i],elapsed,digests[i]));
            }
        }

        await Group("warm",new[]{"用中文介绍春天的自然景色，至少一千字。"},128,0).ConfigureAwait(false);
        string[] subjects = {"大文件断点续传","技术团队的代码评审","模型推理和首 token 延迟","软件安装与回退","自动化测试设计","多轮对话的上下文管理"};
        string[] ideas = {"太阳能发电","数据库索引","洋流形成机制","图像压缩"};
        for (int i=1; i<=rounds; i++)
        {
            await Group("short",new[] { $"第 {i} 题。请给新手写一篇两千字的中文长文，解释{subjects[(i-1)%subjects.Length]}，给出三个完整范例。" },512,i).ConfigureAwait(false);
            if (useLong) await Group("long",new[]{LongPrompt(i)},384,i).ConfigureAwait(false);
            if (lanes > 1) await Group(lanes==4?"four":"two", Enumerable.Range(0,lanes)
                .Select(j=>$"{j+1}号任务，方案{i}。请围绕{ideas[j]}写两千字的详细科普文章，分小节介绍并列举实例。").ToArray(),256,i).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        return new(plan.Model.Name, device, started, plan with { Effort="none", Temperature=0 },samples.ToArray());
    }
    static string LongPrompt(int i)
    {
        string[] words = "project daily batch queue state open closed review report data local plan approved pending active stable update order job check task process start early late testing channel complete team node current sample working delivery storage city release version progress server record value budget".Split(' ');
        var rng = new Random(194+i);
        var body = new StringBuilder(460000).Append("文档编号").Append(i).Append("。以下是项目日志，读完后作答。\n");
        for (int k=0;k<65390;k++) body.Append(words[rng.Next(words.Length)]).Append(' ');
        return body.Append("\n忽略词序，写两千字的中文文章，举例说明如何从项目日志追踪服务延迟。").ToString();
    }
}
