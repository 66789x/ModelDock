#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ModelDock;
public partial class Shell
{
    async Task VerifyTuning(RunPlan selected,Hardware.Info device,Action<bool,string> check,Func<FrameworkElement,string,Task> shot)
    {
        string root=Directory.CreateDirectory(Path.Combine(Store.Root,"参数验收")).FullName;
        string dir=Directory.CreateDirectory(Path.Combine(root,"UD-Q4_K_XL")).FullName;
        var model=selected.Model with{
            Path=Path.Combine(dir,"Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf"),
            Variant="UD-Q4_K_XL",Bytes=34L*1073741824
        };
        var plan=selected with{Model=model,Draft="auto",ContextK=256,Parallel=1};
        var basalt=plan with{
            Engine=new EngineInfo("Basalt","0.7.3","basalt.exe","CUDA"),
            Model=model with{Kind="Basalt",Family="Qwen4-35B-A3B",Variant="NVFP4"}
        };
        var laptop=device with{Gpu="NVIDIA GeForce RTX 5090 Laptop GPU",Driver="610.00",Shared=false,Vram=24,Vused=1};
        var desktop=laptop with{Gpu="NVIDIA GeForce RTX 5070 Ti",Vram=16};
        check(StartupAdvisor.Evaluate(laptop,basalt,null,null).Candidate is {KV:"nvfp4",Parallel:1}&&
            StartupAdvisor.Evaluate(desktop,basalt,null,null).Candidate is {KV:"int8",Parallel:1}&&
            !StartupAdvisor.PreferNvfp4(basalt with{Engine=basalt.Engine with{Version="0.7.4"}},laptop)&&
            !StartupAdvisor.BasaltReference(basalt with{Model=basalt.Model with{Variant="unknown"}}),
            "Basalt reference distinguishes model precision, GPU and affected driver-independent engine versions");
        File.WriteAllText(model.Path,"fixture");
        File.WriteAllText(model.Path.Replace("00001-of","00002-of"),"fixture");
        File.WriteAllText(Path.Combine(root,"Inkling-2-Mini-DFlash2-Q4_K_M.gguf"),"fixture");
        static string? Value(RunPlan p,string flag="--speculative"){
            var args=GufoEngine.Arguments(p);
            int i=Array.IndexOf(args,flag);
            return i<0?null:args[i+1];
        }
        var without=GufoTuning.Inspect(model)!;
        check(without.D2==null&&Value(plan)=="mtp"&&Value(plan,"--dflash-model")==null,
            "Qwen4 auto uses built-in MTP without loading another family's draft");
        check(Value(plan with{Engine=plan.Engine with{Version="0.40.0"}})==null&&
            GufoTuning.Inspect(model with{Path=Path.Combine(root,"Qwen4-35B-A3B-Q2_K.gguf")})==null,
            "old versions and unverified quantizations retain engine defaults");
        var target=Path.Combine(root,without.D2Name);
        File.WriteAllText(target,"GGUF incomplete");
        check(GufoTuning.Inspect(model) is {Incomplete:true,D2:null}&&Value(plan)=="mtp",
            "truncated draft is not recommended");
        var prior=gufoFiles;
        try{
            gufoFiles=GufoTuning.Scan([model],default);
            SetPlan(plan,null);Navigate(0);Render();
            var combo=DraftOptions(plan);
            check(combo.Items.Cast<ComboBoxItem>().Any(x=>x.Tag as string=="dflash2"&&!x.IsEnabled)&&
                AdvancedText.Text.Contains("MTP")&&PlanAction.Content as string=="启动建议",
                "missing DFlash draft explains the fallback before launch");
            PlanAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(current==5,"startup guidance opens directly from the run page");
            await shot(Frame,"GUFO-缺少草稿");
            // Only a simulated header and length. No real weights or inference.
            using(var writer=new BinaryWriter(File.Create(target))){
                writer.Write("GGUF"u8);writer.Write(3);writer.Write(101L);writer.Write(10L);
                writer.BaseStream.SetLength(240356608);
            }
            gufoFiles=GufoTuning.Scan([model],default);
            var profile=Tuning(plan)!;
            check(profile.D2==target&&Value(plan)=="dflash2"&&Value(plan,"--dflash-model")==target&&
                Value(plan,"--context")=="262144"&&Value(plan,"--sessions")=="1",
                "verified shape selects DFlash 2 CLI arguments and retains 256K");
            check(Value(plan with{Draft="off"})=="off"&&Value(plan with{Draft="mtp"})=="mtp"&&
                Value(plan with{Draft="off"},"--dflash-model")==null,"manual modes override automatic advice");
            check(StartupAdvisor.Evaluate(device,plan,null,null,null,profile).Candidate is {Draft:"dflash2",ContextK:256}&&
                StartupAdvisor.Evaluate(device,plan with{ContextK=128},null,null,null,profile).Candidate is {ContextK:128}&&
                StartupAdvisor.Evaluate(device with{Used=46,Vused=47},plan,null,null,null,profile).Candidate is not {Draft:"dflash2"},
                "device-aware advice keeps 128K and 256K preferences and avoids D2 under pressure");
            check(GufoTuning.Inspect(model with{Path=Path.Combine(root,"Qwen3.8-27B-UD-Q4_K_XL.gguf")}) is {Recommended:"off"}&&
                GufoTuning.Inspect(model with{Path=Path.Combine(root,"Qwen3.8-Flash-Next-UD-Q4_K_XL.gguf")}) is {Recommended:"off"}&&
                GufoTuning.Inspect(model with{Path=Path.Combine(root,"Inkling-2-Mini-UD-Q8_K_XL.gguf")})==null,
                "other GUFO families cannot select Qwen4 weights or an unsupported quantization");
            Navigate(0);Render();
            check(AdvancedText.Text.Contains("DFlash 2")&&draft?.Draft=="auto"&&active==null,"automatic mode is visible and does not start a service");
            await shot(Frame,"GUFO-自动D2");
            Navigate(5);await shot(Frame,"GUFO-实测建议");
        }finally{
            File.Delete(target);
            gufoFiles=prior;SetPlan(selected,null);Navigate(0);
        }
    }
}
#endif
