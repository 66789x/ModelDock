using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ModelDock;

// A new hidden console isolates Ctrl+C. Assign the suspended root to a private,
// non-inheritable job before any engine or Python child can be created.
internal sealed class EngineJob : IDisposable
{
    readonly Action<string> log;
    readonly AnonymousPipeServerStream output = new(PipeDirection.In, HandleInheritability.Inheritable);
    readonly AnonymousPipeServerStream input = new(PipeDirection.Out, HandleInheritability.Inheritable);
    IntPtr job, process;
    uint pid;
    Task? reader;
    public EngineJob(Action<string> log) => this.log = log;
    public uint Pid => pid;
    public bool Running
    {
        get
        {
            if (job == IntPtr.Zero) return false;
            if (!QueryInformationJobObject(job, 1, out Accounting info, (uint)Marshal.SizeOf<Accounting>(), IntPtr.Zero))
                return process != IntPtr.Zero && WaitForSingleObject(process,0) == 258;
            return info.ActiveProcesses != 0;
        }
    }
    public string ExitCode => process != IntPtr.Zero && GetExitCodeProcess(process, out uint code)
        ? code.ToString() : "未知";

    internal static string ChildPath(EngineCommand p,string? inherited)
    {
        // An older Strata installation can leave a CLI shim in the user's PATH.
        // Only the engine process gets this filtered PATH. Keep vendor driver paths.
        var folders=new List<string>(p.Libs);
        foreach(string item in (inherited??"").Split(';',StringSplitOptions.RemoveEmptyEntries))
        {
            var path=item.Trim().Trim('"').Replace('/','\\').TrimEnd('\\')+"\\";
            if(path.Contains(@"\Strata\terminal\",StringComparison.OrdinalIgnoreCase)) continue;
            folders.Add(item);
        }
        return string.Join(';',folders);
    }

    public void Start(EngineCommand p)
    {
        job = CreateJobObjectW(IntPtr.Zero, null);
        Check(job != IntPtr.Zero);
        var limits = new JobLimits { Basic = new() { Flags = 0x2000 } }; // KILL_ON_JOB_CLOSE
        Check(SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>()));
        var si = new Startup
        {
            Size = Marshal.SizeOf<Startup>(), Flags = 0x101, Show = 0,
            StdIn = input.ClientSafePipeHandle.DangerousGetHandle(),
            StdOut = output.ClientSafePipeHandle.DangerousGetHandle(),
            StdErr = output.ClientSafePipeHandle.DangerousGetHandle()
        };
        var args = new StringBuilder(Quote(p.Exe));
        foreach(var arg in p.Args) args.Append(' ').Append(Quote(arg));
        var env = new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry v in Environment.GetEnvironmentVariables()) env[(string)v.Key] = (string)v.Value!;
        // Child-only cache redirection. Never inherit CLI overrides from unrelated launchers.
        foreach (var key in new List<string>(env.Keys))
            if (key.StartsWith("LLAMA_ARG_",StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("GUFO_",StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("BASALT_",StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("STRATA_",StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("PYTHON",StringComparison.OrdinalIgnoreCase)) env.Remove(key);
        env.Remove("VIRTUAL_ENV");
        foreach (var variable in new[]{"HF_TOKEN","HUGGING_FACE_HUB_TOKEN","OPENAI_API_KEY","ANTHROPIC_API_KEY","GITHUB_TOKEN","GH_TOKEN"})
            env.Remove(variable);
        env["PYTHONUTF8"] = env["PYTHONUNBUFFERED"] = env["PYTHONNOUSERSITE"] = env["PYTHONDONTWRITEBYTECODE"] = "1";
        env["PYTHONIOENCODING"] = "utf-8";
        string Sub(string sub) => Directory.CreateDirectory(Path.Combine(p.Work, sub)).FullName;
        env["TEMP"] = env["TMP"] = Sub("tmp");
        env["LOCALAPPDATA"] = Sub("local");
        env["APPDATA"] = Sub("roaming");
        env["USERPROFILE"] = env["HOME"] = p.Work;
        env["HF_HOME"] = Sub("hub");
        env["HF_HUB_OFFLINE"] = env["TRANSFORMERS_OFFLINE"] = "1";
        env["CUDA_CACHE_PATH"] = Sub("cuda");
        if(Path.GetFileName(p.Exe).Equals("gufo.exe",StringComparison.OrdinalIgnoreCase))
        {
            foreach(string name in new[]{"HIP_VISIBLE_DEVICES","ROCR_VISIBLE_DEVICES","HSA_OVERRIDE_GFX_VERSION",
                "CUDA_VISIBLE_DEVICES","ROCBLAS_TENSILE_LIBPATH","HIPBLASLT_TENSILE_LIBPATH"})
                env.Remove(name);
            env["GUFO_MODELS_DIR"]=Sub("models");
            env["GUFO_EXTENSIONS_DIR"]=Sub("extensions");
            env["XDG_CACHE_HOME"]=Sub("cache");
            env["XDG_DATA_HOME"]=Sub("data");
            env["MIOPEN_USER_DB_PATH"]=Sub("miopen-db");
            env["MIOPEN_CUSTOM_CACHE_DIR"]=Sub("miopen-cache");
        }
        // The offline Strata server reads the installed q4_lite manifest to
        // gate parallel slots and vision. Its settings still use private AppData.
        if (p.Exe.EndsWith("python.exe",StringComparison.OrdinalIgnoreCase))
        {
            var lib = new DirectoryInfo(p.Libs[0]);
            var components = lib.Parent?.Parent?.Parent?.Parent;
            if(components!=null && lib.Parent?.Parent?.Name=="q4_lite")
                env["STRATA_COMPONENTS_DIR"] = components.FullName;
        }
        env["PATH"] = ChildPath(p,Environment.GetEnvironmentVariable("PATH"));
        var block = new StringBuilder();
        foreach (var item in env) block.Append(item.Key).Append('=').Append(item.Value).Append('\0');
        IntPtr environment = Marshal.StringToHGlobalUni(block.Append('\0').ToString());
        try
        {
            Check(CreateProcessW(p.Exe, args, IntPtr.Zero, IntPtr.Zero, true, 0x414, environment, p.Cwd, ref si, out var pi));
            process = pi.Process;
            pid = pi.Pid;
            try
            {
                Check(AssignProcessToJobObject(job, process));
                output.DisposeLocalCopyOfClientHandle();
                input.DisposeLocalCopyOfClientHandle();
                reader = Task.Run(ReadEngine);
                Check(ResumeThread(pi.Thread) != uint.MaxValue);
            }
            catch { TerminateProcess(process, 2); throw; }
            finally { CloseHandle(pi.Thread); }
        }
        finally { Marshal.FreeHGlobal(environment); }
    }

    // CRT / CommandLineToArgvW rules. ProcessStartInfo.ArgumentList is unavailable
    // for CREATE_SUSPENDED, so explicitly quote generated arguments.
    static string Quote(string value)
    {
        if (value.Contains('\0')) throw new ArgumentException("命令行参数无效。");
        var result = new StringBuilder().Append('"');
        int pending = 0;
        foreach (char ch in value)
        {
            if (ch == '\\') { pending++; continue; }
            result.Append('\\', ch == '"' ? pending*2+1 : pending).Append(ch);
            pending = 0;
        }
        return result.Append('\\',pending*2).Append('"').ToString();
    }

    public bool Owns(uint id)
    {
        if (job == IntPtr.Zero) return false;
        IntPtr target = OpenProcess(0x1000, false, id);
        if (target == IntPtr.Zero) return false;
        try { return IsProcessInJob(target, job, out bool ours) && ours; }
        finally { CloseHandle(target); }
    }

    void ReadEngine()
    {
        try
        {
            using var r = new StreamReader(output, new UTF8Encoding(false, false));
            while (r.ReadLine() is { } line)
                if (!string.IsNullOrWhiteSpace(line)) log(line.Length > 1800 ? line[..1800] + "…" : line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    public void RequestShutdown()
    {
        try { if (Running) Signal(); } catch (Exception e) { log(e.Message); }
    }
    public async Task StopAsync()
    {
        if (!Running) return;
        bool sent = await Task.Run(Signal);
        log(sent ? "已请求服务正常停止，等待模型卸载…" : "控制台暂时不可用，等待本次服务退出…");
        for (int i = 0; i < (sent ? 150 : 35) && Running; i++) await Task.Delay(100);
        if (Running)
        {
            log("等待超时，正在结束本次启动的进程组。");
            if (!TerminateJobObject(job, 1)) log("系统未接受强制结束请求，改用关闭作业句柄清理。");
            for (int i = 0; i < 25 && Running; i++) await Task.Delay(100);
        }
        if (reader != null) await Task.WhenAny(reader, Task.Delay(500));
    }

    bool Signal()
    {
        // If the native wrapper has already exited, attach through a surviving
        // member of this job. Recheck membership after attachment to avoid PID reuse.
        var ids = new List<uint> {pid};
        const int bytes = 8 + 256 * 8;
        IntPtr list = Marshal.AllocHGlobal(bytes);
        try
        {
            if (QueryIds(job, 3, list, bytes, IntPtr.Zero))
                for (var i = 0; i < Marshal.ReadInt32(list, 4); i++)
                    ids.Add((uint)Marshal.ReadIntPtr(list, 8 + IntPtr.Size*i).ToInt64());
        }
        finally { Marshal.FreeHGlobal(list); }
        foreach (uint id in ids)
        {
            IntPtr target = OpenProcess(0x1000, false, id);
            if (target == IntPtr.Zero) continue;
            try
            {
                if (!IsProcessInJob(target, job, out bool ours) || !ours || !AttachConsole(id)) continue;
                try
                {
                    if (!SetConsoleCtrlHandler(IntPtr.Zero, true)) continue;
                    if (!GetExitCodeProcess(target, out uint result) || result != 259) continue;
                    if (GenerateConsoleCtrlEvent(0,0)) { Thread.Sleep(220); return true; }
                }
                finally { FreeConsole(); SetConsoleCtrlHandler(IntPtr.Zero, false); }
            }
            finally { CloseHandle(target); }
        }
        return false;
    }

    public void Dispose()
    {
        if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
        if (process != IntPtr.Zero) { CloseHandle(process); process = IntPtr.Zero; }
        input.Dispose();
        output.Dispose();
    }
    static void Check(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr Min, Max;
        public uint Active;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] struct JobLimits
    {
        public BasicLimits Basic;
        public ulong A,B,C,D,E,F;
        public UIntPtr ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)] struct Accounting
    {
        public long User, Kernel, PeriodUser, PeriodKernel;
        public uint PageFaults, TotalProcesses, ActiveProcesses, Terminated;
    }
    [StructLayout(LayoutKind.Sequential)] struct Startup
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X,Y,W,H,Cols,Rows,Attributes,Flags;
        public ushort Show, ReservedSize;
        public IntPtr Reserved2, StdIn, StdOut, StdErr;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process,Thread; public uint Pid,Tid; }
    const string Kernel = "kernel32.dll";
    [DllImport(Kernel, CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern bool CreateProcessW(string exe, StringBuilder command, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string cwd, ref Startup si, out ProcessInfo pi);
    [DllImport(Kernel, CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern IntPtr CreateJobObjectW(IntPtr attr, string? name);
    [DllImport(Kernel, SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr p);
    [DllImport(Kernel, SetLastError=true)] static extern bool SetInformationJobObject(IntPtr h,int type,ref JobLimits info,uint bytes);
    [DllImport(Kernel)] static extern bool QueryInformationJobObject(IntPtr h,int type,out Accounting info,uint bytes,IntPtr returned);
    [DllImport(Kernel, EntryPoint="QueryInformationJobObject")] static extern bool QueryIds(IntPtr h,int type,IntPtr list,int bytes,IntPtr returned);
    [DllImport(Kernel)] static extern bool TerminateJobObject(IntPtr h,uint code);
    [DllImport(Kernel)] static extern bool TerminateProcess(IntPtr p,uint code);
    [DllImport(Kernel)] static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
    [DllImport(Kernel)] static extern bool IsProcessInJob(IntPtr p,IntPtr j,out bool inJob);
    [DllImport(Kernel, SetLastError=true)] static extern uint ResumeThread(IntPtr t);
    [DllImport(Kernel)] static extern uint WaitForSingleObject(IntPtr p,uint ms);
    [DllImport(Kernel)] static extern bool GetExitCodeProcess(IntPtr p,out uint code);
    [DllImport(Kernel)] static extern bool CloseHandle(IntPtr h);
    [DllImport(Kernel)] static extern bool AttachConsole(uint pid);
    [DllImport(Kernel)] static extern bool FreeConsole();
    [DllImport(Kernel)] static extern bool SetConsoleCtrlHandler(IntPtr h,bool ignore);
    [DllImport(Kernel)] static extern bool GenerateConsoleCtrlEvent(uint signal,uint group);
}
