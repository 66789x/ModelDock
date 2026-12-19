#if INTEGRATION_TESTS
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ModelDock;

internal static class VerifyCcSwitch
{
    const string Lib = "winsqlite3.dll";
    [DllImport(Lib)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Lib)] static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, nint error);
    [DllImport(Lib)] static extern int sqlite3_close(nint db);

    internal static void Check()
    {
        // Never open the user's CC Switch database in these tests.
        string path=Path.Combine(Path.GetTempPath(),$"模拟CC-{Guid.NewGuid():N}.db");
        void Expect(string alias,int? expected,string note,int port=18080)
        {
            var result=CcSwitchContext.Read(alias,port,path);
            if(result.ContextK!=expected||!result.Note.Contains(note))
                throw new Exception($"CC Switch {alias} / {port}: {result.ContextK}K {result.Note}");
        }
        try
        {
            Expect("local.1",null,"未找到");
            if(File.Exists(path))throw new Exception("CC read created a database");
            const string fixture="""
                CREATE TABLE providers(app_type TEXT, settings_config TEXT);
                INSERT INTO providers VALUES
                ('dsh', 'invalid JSON'),
                ('codex', '{"options":{"baseURL":"http://127.0.0.1:18080/v1"},"models":{"local.1":{"contextWindow":8192}}}'),
                ('dsh', '{"options":{"baseURL":"http://remote.invalid:18080/v1"},"models":{"local.1":{"contextWindow":8192}}}'),
                ('dsh', '{"options":{"baseURL":"http://localhost:18080/v1/other"},"models":{"local.1":{"contextWindow":8192}}}'),
                ('dsh', '{"options":{"baseURL":"http://127.0.0.1:18080/v1"},"models":{
                  "local.1":{"limit":{"context":262144,"output":4096},"contextWindow":131072},
                  "decimal":{"limit":{"context":200000}},
                  "empty":{"limit":{"output":8192}},
                  "invalid":{"limit":{"context":"131072"},"contextWindow":131072},
                  "small":{"contextWindow":2047},
                  "large":{"contextWindow":1048577},
                  "duplicate":{"contextWindow":131072}
                }}'),
                ('dsh', '{"baseURL":" http://LOCALHOST:18080/v1/ ","models":{
                  "legacy":{"limit":{"context":null},"contextWindow":128000},
                  "duplicate":{}
                }}');
                """;
            const int createReadWrite=6;
            int opened=sqlite3_open_v2(path,out var db,createReadWrite,0);
            try
            {
                if(opened!=0||sqlite3_exec(db,fixture,0,0,0)!=0)throw new Exception("CC fixture creation failed");
            }
            finally { if(db!=0)sqlite3_close(db); }
            Expect("local.1",256,"262144");
            Expect("decimal",195,"向下取整");
            Expect("legacy",125,"128000");
            Expect("duplicate",null,"多条");
            Expect("local.1",null,"没有同时匹配",18081);
            Expect("other",null,"没有同时匹配");
            foreach(string alias in new[]{"invalid","empty"})Expect(alias,null,"无效");
            foreach(string alias in new[]{"small","large"})Expect(alias,null,"超出");
        }
        finally { if(File.Exists(path))File.Delete(path); }
    }
}
#endif
