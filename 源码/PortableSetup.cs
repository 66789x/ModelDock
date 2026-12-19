using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ModelDock;

internal static class PortableSetup
{
    internal static string Key(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    internal static void Upgrade(Settings settings)
    {
        // Both 1.6 builds wrote absolute defaults. Keep existing resources, custom
        // removable drives and an intentionally empty list of scan locations.
        var oldRoots=settings.Roots;
        var oldEngine=settings.EngineRoot;
        settings.Roots=oldRoots.Select(p=>DefaultFolders.MissingOldDefault(p,"models")
            ? DefaultFolders.Models : p).ToArray();
        if(DefaultFolders.MissingOldDefault(settings.EngineRoot,"engines"))
            settings.EngineRoot=DefaultFolders.Engines;
        if(settings.Last is { } last && (oldEngine!=settings.EngineRoot||!oldRoots.SequenceEqual(settings.Roots)
            ||DefaultFolders.IsShared(last.Engine.Path)||!File.Exists(last.Model.Path)||!File.Exists(last.Engine.Path)))
        {
            settings.Last=null;
            settings.Selected=null;
        }
    }

    // A stored key does not mean the link still exists on this desktop.
    // Check numbered links before filling gaps left by other portable copies.
    internal static bool CreateShortcut(Settings settings,string desktop,string executable)
    {
        if(!File.Exists(executable) || !Directory.Exists(desktop))return false;
        var key=Key(executable.ToUpperInvariant());
        var shellType=Type.GetTypeFromProgID("WScript.Shell",throwOnError:true)!;
        dynamic shell=Activator.CreateInstance(shellType)!;
        foreach(var link in Directory.EnumerateFiles(desktop,"ModelDock*.lnk"))
        {
            try
            {
                dynamic existing=shell.CreateShortcut(link);
                if(!string.Equals((string)existing.TargetPath,executable,StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrEmpty((string)existing.Arguments))continue;
                if(settings.ShortcutLocationKey==key)return false;
                settings.ShortcutLocationKey=key;
                return true;
            }
            catch(Exception e) when(e is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
            {
                // Leave inaccessible or malformed links untouched.
            }
        }
        var temp=Path.Combine(desktop,$".ModelDock-{Guid.NewGuid():N}.lnk");
        try
        {
            dynamic shortcut=shell.CreateShortcut(temp);
            shortcut.TargetPath=executable;
            shortcut.WorkingDirectory=Path.GetDirectoryName(executable)!;
            shortcut.IconLocation=executable+",0";
            shortcut.Description="ModelDock 模型管理器";
            shortcut.Save();
            for(int n=1;n<=100;n++)
            {
                var link=Path.Combine(desktop,n==1?"ModelDock.lnk":$"ModelDock ({n}).lnk");
                if(Path.Exists(link))continue;
                try{File.Move(temp,link);}
                catch(IOException) when(Path.Exists(link)){continue;} // Another copy started concurrently.
                settings.ShortcutLocationKey=key;
                return true;
            }
            throw new IOException("桌面已有同名快捷方式。");
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
