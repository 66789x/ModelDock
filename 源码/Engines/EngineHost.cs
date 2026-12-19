using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

public sealed class EngineHost : IEngineHost
{
    public event Action<string>? Log;
    internal string? GufoDraft {get;private set;}
    private readonly SemaphoreSlim lifecycle = new(1,1);
    private readonly object sync = new();
    private EngineJob? job;
    private EngineTelemetry? monitor;
    private bool disposed;
    private bool announcedExit;
    private void Write(string line)
    {
        try { Log?.Invoke(line); }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e.Message); }
    }

    public bool Alive { get { lock (sync) return job is {Running:true}; } }
    public IReadOnlyList<EngineInfo> Discover(string root) => EngineCommand.Scan(root);
    public static bool Compatible(ModelPack model,EngineInfo engine) =>
        engine.Issue==null && (engine.Kind=="Gufo" ? GufoModels.Supports(model) : model.Kind==engine.Kind);
    public static string? GufoHardwareIssue() => GufoEngine.HardwareIssue();
    public static void Validate(RunPlan plan) => EngineCommand.CheckFiles(plan);
    public int? ReadContextK(string alias,int port)
    {
        var (k,note)=CcSwitchContext.Read(alias,port);
        Write(note);
        return k;
    }

    public async Task StartAsync(RunPlan plan,string workdir,CancellationToken ct)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(disposed) throw new ObjectDisposedException(nameof(EngineHost));
            if(Alive) throw new InvalidOperationException("当前引擎仍在运行，请先等待停止。");
            Cleanup();
            var spec=EngineCommand.Build(plan,workdir);
            ct.ThrowIfCancellationRequested();
            var measurements=EngineMeasurements.Prepare(plan.Engine.Kind,spec);
            var created=new EngineJob(line=>{measurements.Observe(line);Write(line);});
            try
            {
                created.Start(spec);
                int option=plan.Engine.Kind=="Gufo"?Array.IndexOf(spec.Args,"--speculative"):-1;
                if(option>=0 && option+1<spec.Args.Length){
                    GufoDraft=spec.Args[option+1];
                    Write($"GUFO 推测解码启动参数：{GufoDraft}。");
                }
                var polling = new EngineTelemetry(plan,created,Write,measurements);
                lock(sync)
                {
                    job=created;
                    monitor=polling;
                    announcedExit=false;
                }
            }
            catch { created.Dispose(); throw; }
            Write($"已启动 {plan.Engine}，进程 {created.Pid}，仅本机端口 {plan.Port}。");
        }
        finally { lifecycle.Release(); }
    }

    public Task<Snapshot> PollAsync(CancellationToken ct)=>PollCoreAsync(ct,false);
    // Stop decisions must re-check the owned listener, bypassing the display's SSE cache.
    public Task<Snapshot> PollFreshAsync(CancellationToken ct)=>PollCoreAsync(ct,true);

    async Task<Snapshot> PollCoreAsync(CancellationToken ct,bool forceFresh)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(monitor==null || job==null) return new("已停止");
            if(!job.Running)
            {
                if(!announcedExit) Write($"引擎已退出，退出码 {job.ExitCode}。请查看上方引擎日志。");
                announcedExit=true;
                Cleanup();
                return new("引擎已退出");
            }
            return await monitor.PollAsync(ct,forceFresh).ConfigureAwait(false);
        }
        catch(Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        {
            return new("监控暂不可用");
        }
        finally { lifecycle.Release(); }
    }

#if INTEGRATION_TESTS
    internal async Task ResetProbe(RunPlan plan)
    {
        await lifecycle.WaitAsync();
        try { monitor?.Dispose(); monitor=new EngineTelemetry(plan,job!,Write); }
        finally { lifecycle.Release(); }
    }
#endif
    public async Task StopAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            monitor?.Dispose(); monitor=null;
            if(job!=null) await job.StopAsync().ConfigureAwait(false);
        }
        finally { Cleanup(); lifecycle.Release(); }
    }

    private void Cleanup()
    {
        GufoDraft=null;
        monitor?.Dispose(); monitor=null;
        lock(sync)
        {
            job?.Dispose(); job=null;
        }
    }

    public void Dispose()
    {
        lifecycle.Wait();
        try { disposed=true; Cleanup(); }
        finally { lifecycle.Release(); }
    }
}

// Check actual ownership before sending HTTP requests. Never monitor stale services on reused ports.
internal static class ListenerOwner
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int category,uint reserved);

    public static uint Find(int port)
    {
        const int IPv4=2, ListenerWithPid=3;
        int size=0;
        if(GetExtendedTcpTable(0,ref size,false,IPv4,ListenerWithPid,0)!=122 || size<=0) return 0;
        var memory=Marshal.AllocHGlobal(size);
        try
        {
            if(GetExtendedTcpTable(memory,ref size,false,IPv4,ListenerWithPid,0)!=0) return 0;
            int count=Math.Min(Marshal.ReadInt32(memory),(size-4)/24);
            for(int i=0;i<count;i++)
            {
                int off=4+i*24;
                if(Marshal.ReadByte(memory,off+8)*256+Marshal.ReadByte(memory,off+9)!=port) continue;
                int addr=Marshal.ReadInt32(memory,off+4);
                if(addr==0x0100007f) return (uint)Marshal.ReadInt32(memory,off+20);
                if(addr==0) return uint.MaxValue;
            }
        }
        finally { Marshal.FreeHGlobal(memory); }
        return 0;
    }
}
