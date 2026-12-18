using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ModelDock;

// DXGI reports capacities. Windows GPU Adapter Memory counters report current
// system-wide usage. DXGI QueryVideoMemoryInfo would only measure this process.
internal sealed class WindowsGraphics : IDisposable
{
    internal sealed record Adapter(string Name,string? Driver,ulong Luid,uint Vendor,
        bool Integrated,double Dedicated,double SharedLimit);
    private const double GiB=1073741824d;

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
        public uint Vendor,Device,Subsystem,Revision;
        public nuint DedicatedVideo,DedicatedSystem,SharedSystem;
        public ulong Luid;
        public uint Flags;
    }
    [DllImport("dxgi.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(in Guid iid,out nint factory);
    [DllImport("dxcore.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DXCoreCreateAdapterFactory(in Guid iid,out nint factory);
    private delegate int EnumAdapters1(nint factory,uint index,out nint adapter);
    private delegate int GetDesc1(nint adapter,out AdapterDesc1 desc);
    private delegate int GetAdapterByLuid(nint factory,in ulong luid,in Guid iid,out nint adapter);
    private delegate int GetProperty(nint adapter,uint property,nuint size,out ulong value);
    private static T Method<T>(nint instance,int slot) where T:Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),slot*IntPtr.Size));

    internal static List<Adapter> Enumerate()
    {
        var result=new List<Adapter>();
        if(CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"),out var factory)<0)return result;
        try
        {
            var next=Method<EnumAdapters1>(factory,12); // IDXGIFactory1
            for(uint i=0;next(factory,i,out var adapter)>=0;i++)
            {
                try
                {
                    if(Method<GetDesc1>(adapter,10)(adapter,out var d)<0||(d.Flags&3)!=0)continue;
                    if(d.Description.Contains("Virtual Display",StringComparison.OrdinalIgnoreCase))continue;
                    var (integrated,version)=Details(d.Luid);
                    // Both dedicated segments are reserved for this adapter. Never
                    // infer VRAM from the difference between installed and OS RAM.
                    var dedicated=(d.DedicatedVideo+(double)d.DedicatedSystem)/GiB;
                    bool shared=integrated??(d.DedicatedSystem>0||d.Description.Contains("8060S",StringComparison.OrdinalIgnoreCase)
                        ||d.Description.Contains("8050S",StringComparison.OrdinalIgnoreCase)||dedicated<1&&d.SharedSystem>0);
                    result.Add(new(d.Description,version,d.Luid,d.Vendor,shared,dedicated,d.SharedSystem/GiB));
                }
                finally{Marshal.Release(adapter);}
            }
        }
        finally{Marshal.Release(factory);}
        // Indirect display drivers may also enumerate mirrors of the renderer
        // under new LUIDs. Retain real same-model adapters identified by DXCore.
        var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var a in result)if(a.Driver!=null)known.Add(a.Name);
        result.RemoveAll(a=>a.Driver==null&&known.Contains(a.Name));
        return result;
    }

    // DXCore is optional on older Windows builds. Match by adapter LUID, not
    // by position: virtual adapters and device enumeration order vary by API.
    private static (bool? Integrated,string? Version) Details(ulong luid)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,18936))return default;
        try
        {
            if(DXCoreCreateAdapterFactory(new Guid("78ee5945-c36e-4b13-a669-005dd11c0f06"),out var factory)<0)return default;
            try
            {
                var iid=new Guid("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e");
                if(Method<GetAdapterByLuid>(factory,4)(factory,luid,iid,out var adapter)<0)return default;
                try
                {
                    var read=Method<GetProperty>(adapter,6); // IDXCoreAdapter::GetProperty
                    bool? integrated=read(adapter,12,1,out var flag)>=0?(byte)flag!=0:null;
                    string? version=read(adapter,1,8,out var v)>=0&&v>0?
                        $"{v>>48}.{(ushort)(v>>32)}.{(ushort)(v>>16)}.{(ushort)v}":null;
                    return (integrated,version);
                }
                finally{Marshal.Release(adapter);}
            }
            finally{Marshal.Release(factory);}
        }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException){return default;}
    }

    [StructLayout(LayoutKind.Sequential)] private struct CounterValue{public uint Status;public long Bytes;}
    [DllImport("pdh.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhOpenQueryW(nint source,nuint user,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhAddEnglishCounterW(nint query,string path,nuint user,out nint counter);
    [DllImport("pdh.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhGetFormattedCounterValue(nint counter,uint format,nint type,out CounterValue value);
    [DllImport("pdh.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PdhCloseQuery(nint query);

    private ulong? current;
    private nint query,dedicated,shared;
    internal (double? Dedicated,double? Shared) Usage(ulong luid)
    {
        if(current!=luid)
        {
            Dispose();
            if(PdhOpenQueryW(0,0,out query)!=0){query=0;return default;}
            current=luid;
            string prefix=$@"\GPU Adapter Memory(luid_0x{luid>>32:X8}_0x{(uint)luid:X8}_phys_0)\";
            if(PdhAddEnglishCounterW(query,prefix+"Dedicated Usage",0,out dedicated)!=0)dedicated=0;
            if(PdhAddEnglishCounterW(query,prefix+"Shared Usage",0,out shared)!=0)shared=0;
        }
        if(PdhCollectQueryData(query)!=0)return default;
        return (Read(dedicated),Read(shared));
    }
    private static double? Read(nint counter)
    {
        const uint LargeUnscaled=0x400|0x1000; // PDH_FMT_LARGE | PDH_FMT_NOSCALE
        return counter!=0&&PdhGetFormattedCounterValue(counter,LargeUnscaled,0,out var value)==0
            &&value.Status<=1&&value.Bytes>=0?value.Bytes/GiB:null;
    }
    public void Dispose()
    {
        if(query!=0)PdhCloseQuery(query);
        query=dedicated=shared=0;current=null;
    }
}
