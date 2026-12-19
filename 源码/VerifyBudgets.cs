#if INTEGRATION_TESTS
using System;
using System.Threading.Tasks;
using System.Windows;

namespace ModelDock;
public partial class Shell
{
    async Task VerifyBudgets(RunPlan original,Action<bool,string> check,Func<FrameworkElement,string,Task> shot)
    {
        check(original is {ContextK:128,MaxTokens:32768,Parallel:1,OutputOverride:0}&&
            BudgetHint.Text.Contains("96K"),"128K default shares 96K input / 32K generation");
        Profiles.SelectedIndex=1;
        check(draft is {ContextK:256,MaxTokens:65536}&&BudgetHint.Text.Contains("192K"),
            "256K preset shares 192K input / 64K generation");
        var legacy=draft! with{OutputOverride=null,MaxTokens=8192,FollowCC=true};
        var resolved=TokenBudget.Resolve(legacy,128);
        check(resolved is {LocalContextK:256,ContextK:128,MaxTokens:32768}&&
            TokenBudget.Resolve(resolved) is {ContextK:256,MaxTokens:65536}&&
            TokenBudget.Resolve(legacy with{OutputOverride=8192},128).MaxTokens==8192&&
            TokenBudget.Resolve(legacy with{MaxTokens=10001},128).MaxTokens==10001,
            "legacy migration, explicit manual limits, and CC fallback independent of last resolved value");
        var manual=TokenBudget.Fixed(legacy with{OutputOverride=65536},32);
        check(manual.MaxTokens==16384&&TokenBudget.Fixed(manual,128).MaxTokens==65536&&
            TokenBudget.NativeDefault(original.Model with{NativeContext=65536},128)==64,
            "manual limit survives shorter windows and native limits constrain automatic selection");
        var key=(original.Alias,original.Port);
        ccValues[key]=128;
        SetPlan(legacy,null);
        check(draft is {ContextK:128,LocalContextK:256,MaxTokens:32768}&&BudgetHint.Text.Contains("备用 256K"),
            "follow preview and backup length visible");
        ccValues[key]=null;SetPlan(draft!,null);
        check(draft is {ContextK:256,MaxTokens:65536}&&BudgetHint.Text.Contains("回退"),"CC lookup failure restores 256K and budget");
        ccValues.Remove(key);
        var example=TokenBudget.Fixed(original,256) with{Engine=new("Basalt","0.8.0","basalt.exe","CUDA"),
            Model=original.Model with{Family="Qwen4-35B-A3B",Kind="Basalt",Variant="NVFP4",HasEmbeddedVision=true},Vision="dynamic",Fit=true};
        var hw=new Hardware.Info("NVIDIA GeForce RTX 5070 Ti","621.47","test",16,1,64,16,53,0,false,null,null,null,null,88);
        check(StartupAdvisor.Evaluate(hw,example,null,null).Candidate is {Vision:"dynamic",KV:"nvfp4",ContextK:256,MaxTokens:65536,Parallel:1}&&
              StartupAdvisor.Evaluate(hw,TokenBudget.Fixed(example,8),null,null).Candidate is {ContextK:128,MaxTokens:32768}&&
              StartupAdvisor.Evaluate(hw,example with{FollowCC=true},null,null).Candidate is {FollowCC:true,ContextK:256}&&
              StartupAdvisor.Evaluate(hw with{Used=58},original,null,null).Candidate is {ContextK:128,MaxTokens:32768},
              "long task recommendations keep context, vision and CC even on limited hardware");
        check(!Same(example,example with{Effort="none"})&&Same(example,example with{MaxTokens=15000})&&
              !Same(example with{Engine=new("Gufo","0.43.0","gufo.exe")},example with{Engine=new("Gufo","0.43.0","gufo.exe"),MaxTokens=15000}),
              "service defaults require reload while request-only caps remain hot editable");
        SetPlan(example,null);
        check(ThinkingStatus.Text.Contains("高")&&VisionStatus.Text.Contains("开启"),"Qwen4 default and dynamic vision visible");
        active=example;snap=new("已就绪",true){ReportedContext=131072,ImagesEnabled=false};Render();
        check(BudgetHint.Text.Contains("128K")&&VisionStatus.Text.Contains("关闭"),"reported capacity and vision override expected state");
        active=null;snap=new("未启动");
        settings.Recent.RemoveAll(x=>x.Engine==example.Engine);
        SetPlan(original,null);
        await shot(Frame,"默认预算");
    }
}
#endif
