using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
namespace ModelDock;

internal sealed class Hardware:IDisposable{
 [StructLayout(LayoutKind.Sequential)]struct Mem{public uint Size,Load;public ulong Total,Avail,Commit,FreeCommit,Virtual,FreeVirtual,Ex;}
 [StructLayout(LayoutKind.Sequential)]struct GMem{public ulong Total,Free,Used;}
 [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref Mem mem);
 [DllImport("kernel32.dll")]static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlInit_v2();
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlShutdown();
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetHandleByIndex_v2(uint i,out IntPtr device);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetName(IntPtr device, StringBuilder buf,uint len);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlSystemGetDriverVersion(StringBuilder buf,uint len);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetMemoryInfo(IntPtr device,out GMem mem);
 [StructLayout(LayoutKind.Sequential)]struct Utilization{public uint Gpu,Memory;}
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetUtilizationRates(IntPtr device,out Utilization stats);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetPowerUsage(IntPtr device,out uint power);
 [DllImport("nvml.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]static extern int nvmlDeviceGetTemperature(IntPtr device,uint type,out uint temperature);
 [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
 ulong previousTicks,previousIdle;
 double? ReadCpu(){
  if(!GetSystemTimes(out var idle,out var kernel,out var user))return null;
  var total=kernel+user;
  double? percent=previousTicks!=0&&total>previousTicks&&idle>=previousIdle?Math.Clamp((1-(idle-previousIdle)/(double)(total-previousTicks))*100,0,100):null;
  previousTicks=total;previousIdle=idle;return percent;
 }
 public sealed record Info(string Gpu,string Driver,string Cpu,double Vram,double? Vused,double Ram,double Used,double CommitLeft,int Index,bool Shared,double? GpuLoad,double? Temp,double? Watts,double? CpuLoad,double Commit,
   double? InstalledRam=null,double? SharedLimit=null,double? SharedUsed=null){
  // Count reserved UMA only when the adapter reports a dedicated segment
  // and Windows excludes it from usable RAM. SharedLimit is never additive.
  public double SeparateVram=>!Shared?Vram:Ram>0&&InstalledRam>Ram?
    Math.Min(Vram,InstalledRam.Value-Ram):0;
 }
 bool nv,init;
 readonly object gate=new();
 readonly WindowsGraphics graphics=new();
 List<WindowsGraphics.Adapter> adapters=[];
 double? installedRam;
 string name="未识别显卡",driver="—",cpu="—";
 bool shared;
 const double GiB=1073741824d;
 void Init(){
  init=true;
  if(GetPhysicallyInstalledSystemMemory(out var kib)&&kib>0)installedRam=kib/1048576d;
  try{
   using var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");cpu=(key?.GetValue("ProcessorNameString") as string)?.Trim()??cpu;
   using var cls=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
   foreach(var id in cls?.GetSubKeyNames()??[]){
    if(!int.TryParse(id,out _))continue;
    using var dev=cls!.OpenSubKey(id);
    if(dev?.GetValue("DriverDesc") is not string desc || !(desc.Contains("AMD")||desc.Contains("Intel")||desc.Contains("NVIDIA")))continue;
    name=desc;driver=dev.GetValue("DriverVersion") as string??"—";
    shared=cpu.Contains("AI MAX",StringComparison.OrdinalIgnoreCase)||desc.Contains("8060S")||desc.Contains("8050S");
    if(desc.Contains("AMD"))break;
   }
  }catch(Exception){}
  try{nv=nvmlInit_v2()==0;}catch(Exception){}
  try{
   adapters=WindowsGraphics.Enumerate();
   // Preserve NVML GPU numbers, then expose remaining Windows adapters.
   if(nv)adapters=adapters.OrderByDescending(a=>a.Vendor==0x10DE).ToList();
  }catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or COMException){}
 }
 public Info Read(int index=0){
  lock(gate){
   if(!init)Init();
   var mem=new Mem{Size=(uint)Marshal.SizeOf<Mem>()};
   if(!GlobalMemoryStatusEx(ref mem))mem=default;
   double v=0;double? used=null,gpuLoad=null,temp=null,power=null,sharedLimit=null,sharedUsed=null;
   bool fallback=adapters.Count==0&&index==0,nvidia=false,unified=fallback&&shared;
   string gpu=fallback?name:"未找到 GPU "+index,drv=fallback?driver:"—";
   if(nv)try{
    if(nvmlDeviceGetHandleByIndex_v2((uint)index,out var dev)==0){
     nvidia=true;unified=false;var sb=new StringBuilder(128);
     if(nvmlDeviceGetName(dev,sb,128)==0)gpu=sb.ToString();
     if(nvmlSystemGetDriverVersion(sb.Clear(),128)==0)drv=sb.ToString();
     if(nvmlDeviceGetMemoryInfo(dev,out var vm)==0){v=vm.Total/GiB;used=vm.Used/GiB;}
     if(nvmlDeviceGetUtilizationRates(dev,out var util)==0)gpuLoad=util.Gpu;
     if(nvmlDeviceGetTemperature(dev,0,out var t)==0)temp=t;
     if(nvmlDeviceGetPowerUsage(dev,out var p)==0)power=p/1000d;
    }
   }catch(Exception){}
   if(!nvidia&&index>=0&&index<adapters.Count){
    var adapter=adapters[index];
    gpu=adapter.Name;drv=adapter.Driver??(gpu==name?driver:"—");
    unified=adapter.Integrated;v=adapter.Dedicated;sharedLimit=adapter.SharedLimit;
    try{(used,sharedUsed)=graphics.Usage(adapter.Luid);}
    catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException){}
   }
   return new(gpu,drv,cpu,v,used,mem.Total/GiB,(mem.Total-mem.Avail)/GiB,mem.FreeCommit/GiB,index,unified,gpuLoad,temp,power,ReadCpu(),mem.Commit/GiB,
    installedRam,sharedLimit,sharedUsed);
  }
 }
 public void Dispose(){lock(gate){graphics.Dispose();if(nv)nvmlShutdown();nv=false;}}
}
