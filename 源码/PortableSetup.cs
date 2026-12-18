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

    // Called only by the running desktop app. A later launch in the same place
    // respects deletion of the shortcut. A different copy gets its own link.
    internal static bool CreateShortcut(Settings settings,string desktop,string executable)
    {
        var key=Key(executable.ToUpperInvariant());
        if(settings.ShortcutLocationKey==key || !File.Exists(executable) || !Directory.Exists(desktop))return false;
        var shellType=Type.GetTypeFromProgID("WScript.Shell",throwOnError:true)!;
        dynamic shell=Activator.CreateInstance(shellType)!;
        for(int n=1;n<=100;n++)
        {
            var link=Path.Combine(desktop,n==1?"ModelDock.lnk":$"ModelDock ({n}).lnk");
            if(Path.Exists(link))
            {
                try
                {
                    dynamic existing=shell.CreateShortcut(link);
                    if(!string.Equals((string)existing.TargetPath,executable,StringComparison.OrdinalIgnoreCase)
                        || !string.IsNullOrEmpty((string)existing.Arguments))continue;
                }
                catch(System.Runtime.InteropServices.COMException){continue;}
            }
            else
            {
                var temp=Path.Combine(desktop,$".ModelDock-{Guid.NewGuid():N}.lnk");
                try
                {
                    dynamic shortcut=shell.CreateShortcut(temp);
                    shortcut.TargetPath=executable;
                    shortcut.WorkingDirectory=Path.GetDirectoryName(executable)!;
                    shortcut.IconLocation=executable+",0";
                    shortcut.Description="ModelDock 模型管理器";
                    shortcut.Save();
                    File.Move(temp,link);
                }
                finally{if(File.Exists(temp))File.Delete(temp);}
            }
            settings.ShortcutLocationKey=key;
            return true;
        }
        throw new IOException("桌面已有同名快捷方式。");
    }
}
