#if INTEGRATION_TESTS
using System;
using System.Text.Json;

namespace ModelDock;

internal static class VerifyProgress
{
    public static void Check()
    {
        static void Require(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Loading telemetry: "+label);
        }
        static Snapshot Read(string json,Snapshot? logs=null)
        {
            using var data=JsonDocument.Parse(json);
            return EngineTelemetry.ReadLoading(data.RootElement,logs??new("加载中"));
        }
        // GUFO reports discrete milestones while the listener still returns HTTP 503.
        Require(Read("""{"progress":0,"message":"Opening model"}""") is
            {State:"打开模型文件",Load:0,Ready:false},"GUFO start");
        Require(Read("""{"progress":0.05,"message":"Loading weights"}""") is
            {State:"载入模型权重",Load:5,Ready:false},"GUFO weights");
        Require(Read("""{"progress":0.9,"message":"Preparing sessions and cache"}""") is
            {State:"准备会话与缓存",Load:90,Ready:false},"GUFO sessions");
        Require(Read("""{"progress":1}""") is {Load:100,Ready:false},"progress cannot assert readiness");
        Require(Read("""{"progress":1.1,"percent":-10,"load":{"percent":101},"message":"private text"}""") is
            {State:"加载中",Load:null},"unknown or invalid progress");
        var basalt=new EngineMeasurements("Basalt");
        basalt.Observe("[server] planning weight allocation");
        Require(basalt.Loading is {State:"规划权重分配",Load:null},"Basalt planning");
        basalt.Observe("[server] loading model weights [=========>   ]  15.0/20.0 GiB  1942 MB/s");
        Require(basalt.Loading is {Load:75},"Basalt byte ratio");
        Require(Read("""{"percent":83,"progress":0.8}""",basalt.Loading).Load==83,"Basalt health wins");
        Require(Read("""{"load":{"percent":42.5}}""").Load==42.5,"nested percent");
        basalt.Observe("[server] loaded   20.0GiB");
        Require(basalt.Loading is {State:"正在启动服务",Load:null},"completed phase has no stale fraction");
        basalt.Loaded();
        basalt.Observe("[server] loading model weights [>  ]  0.1/20.0 GiB");
        Require(basalt.Loading.Load==null,"ignore after ready");
        var strata=new EngineMeasurements("Strata");
        strata.Observe("[Strata] Preparing private model cache");
        Require(strata.Loading is {State:"检查模型缓存",Load:null},"Strata private cache");
        strata.Observe("layer 40 done");
        Require(strata.Loading.Load==null&&strata.Loading.State.EndsWith("40"),"no invented layer denominator");
        strata.Observe("[strata] filling the GPU's expert cache (100 experts) ...");
        Require(strata.Loading is {State:"填充显存中的专家缓存",Load:null},"Strata expert cache");
        using var sse=JsonDocument.Parse("""
            {"event":"status_change","model":"fixture","data":{"status":"loading",
             "progress":{"stages":["text_model","spec_model","mmproj_model"],"current":"spec_model","value":0.125}}}
            """);
        Require(EngineTelemetry.ReadStage(sse.RootElement,"fixture")==("加载推测模型 · 2/3",12.5)&&
            EngineTelemetry.ReadStage(sse.RootElement,"other")==null,"llama.cpp per-component fraction and alias");
    }
}
#endif
