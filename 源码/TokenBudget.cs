using System;

namespace ModelDock;

internal static class TokenBudget
{
    // A shared generation budget for reasoning and the visible reply. This is
    // a client policy, not a promise of free space or a tokenizer estimate.
    internal static int Automatic(int contextTokens)=>Math.Max(1,contextTokens/4);
    internal static string Size(int tokens)=>tokens%1024==0?$"{tokens/1024}K":tokens.ToString("N0");
    internal static int Local(RunPlan p)=>p.FollowCC&&p.LocalContextK is >=2 and <=1024
        ? p.LocalContextK.Value : p.ContextK;
    internal static int NativeDefault(ModelPack model,int preferred)=>model.NativeContext is >=2048 and int tokens
        ? Math.Min(preferred,tokens/1024) : preferred;
    internal static RunPlan Resolve(RunPlan p,int? ccK=null)
    {
        int local=Local(p);
        int k=p.FollowCC&&ccK is >=2 and <=1024?ccK.Value:local;
        var output=p.OutputOverride??(p.MaxTokens is 4096 or 8192 or <=0?0:p.MaxTokens);
        int cap=Limit(checked(k*1024),output);
        return p with{ContextK=k,LocalContextK=p.FollowCC?local:null,OutputOverride=output,MaxTokens=cap};
    }
    internal static int Limit(int contextTokens,int output)=>output<=0?Automatic(contextTokens):
        output>=contextTokens?Math.Max(1,contextTokens/2):output;
    internal static RunPlan Fixed(RunPlan p,int k)=>Resolve(p with{FollowCC=false,LocalContextK=null,ContextK=k});
    internal static string Summary(RunPlan p)=>p.OutputOverride==0?"自动 · "+Size(p.MaxTokens):
        p.OutputOverride>p.MaxTokens?"已缩至 "+Size(p.MaxTokens):"手动 · "+Size(p.MaxTokens);
    internal static string Explain(RunPlan p)
    {
        int total=p.ContextK*1024;
        string manual=p.OutputOverride>p.MaxTokens?$"手动值 {Size(p.OutputOverride.Value)} 已达到窗口大小，暂用一半，放大窗口后恢复。\n":"";
        return manual+$"每路 {Size(total)} 共用。若输出用满 {Size(p.MaxTokens)}，输入、历史、图片和工具结果合计最多约 {Size(total-p.MaxTokens)}。\n"+
            "思考和正文共用输出上限。模型可能提前结束，已有输入也会占用窗口。\n"+
            (p.Engine.Kind=="Gufo"?"GUFO 同时用作服务默认值，改动需重载。":"这是内置对话的上限。外部 Agent 在自己的请求中设置输出。");
    }
}
