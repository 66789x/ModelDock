using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ModelDock;

internal static class CcSwitchContext
{
    const string Lib = "winsqlite3.dll";
    const int ReadOnly = 1, Row = 100, Done = 101;
    [DllImport(Lib)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(Lib)] static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint stmt, nint tail);
    [DllImport(Lib)] static extern int sqlite3_bind_text(nint stmt, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int bytes, nint destructor);
    [DllImport(Lib)] static extern int sqlite3_step(nint stmt);
    [DllImport(Lib)] static extern long sqlite3_column_int64(nint stmt, int index);
    [DllImport(Lib)] static extern int sqlite3_finalize(nint stmt);
    [DllImport(Lib)] static extern int sqlite3_close(nint db);

    // CC Switch exports a non-null limit.context as DSH contextWindow.
    // Return only that integer. Even a second match with no limit is ambiguous.
    const string Query = """
        WITH sources AS (
            SELECT CASE WHEN json_valid(settings_config) THEN settings_config ELSE '{}' END AS cfg
            FROM providers WHERE app_type = 'dsh'
        ), matches AS (
            SELECT coalesce(json_extract(cfg, ?1 || '.limit.context'),
                            json_extract(cfg, ?1 || '.contextWindow')) AS tokens
            FROM sources
            WHERE json_type(cfg, ?1) = 'object'
              AND trim(coalesce(nullif(trim(json_extract(cfg, '$.options.baseURL')), ''),
                                json_extract(cfg, '$.baseURL'))) COLLATE NOCASE
                  IN (?2, ?3, ?2 || '/', ?3 || '/')
            LIMIT 2
        )
        SELECT CASE WHEN typeof(tokens) = 'integer' THEN tokens END FROM matches
        """;

    public static (int? ContextK, string Note) Read(string alias,int port, string? database = null)
    {
        database ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cc-switch", "cc-switch.db");
        if (!File.Exists(database)) return (null, "未找到 CC Switch 数据库。");
        nint db = 0, stmt = 0;
        try
        {
            if (sqlite3_open_v2(database, out db, ReadOnly, 0) != 0)
                return (null, "无法以只读方式打开 CC Switch 数据库。");
            if (sqlite3_busy_timeout(db, 250) != 0 || sqlite3_prepare_v2(db, Query, -1, out stmt, 0) != 0)
                return (null, "CC Switch 数据库繁忙或格式不兼容。");

            // Quote the model key so an alias such as qwen4.1 stays a single JSON key.
            bool Bind(int i, string value) => sqlite3_bind_text(stmt, i, value, -1, -1) == 0; // SQLITE_TRANSIENT
            if (!Bind(1, "$.models." + JsonSerializer.Serialize(alias)) ||
                !Bind(2, $"http://127.0.0.1:{port}/v1") || !Bind(3, $"http://localhost:{port}/v1"))
                return (null, "无法匹配 CC Switch 模型与本机地址。");

            const string failed = "读取 CC Switch 失败，数据库可能繁忙，请稍后重试。";
            int result = sqlite3_step(stmt);
            if (result == Done) return (null, $"CC Switch 的 DeepSeek Harness 中，没有同时匹配本机 {port}/v1 和模型 ID 的配置。");
            if (result != Row) return (null, failed);
            long tokens = sqlite3_column_int64(stmt, 0);
            result = sqlite3_step(stmt);
            if (result == Row) return (null, "CC Switch 中有多条匹配的 DeepSeek Harness 配置，无法确定上下文。");
            if (result != Done) return (null, failed);
            if (tokens <= 0) return (null, "CC Switch 中的上下文为空或无效，请填写正整数。");
            if (tokens < 2048 || tokens > 1024*1024)
                return (null, $"CC Switch 中的 {tokens} 个 token 超出支持范围（2K 到 1024K）。");
            // RunPlan and engine CLI builders operate in whole 1024-token blocks.
            // A decimal window such as 200000 must never be rounded up to 196K.
            int k = (int)(tokens / 1024);
            string size=tokens%1024==0 ? $"即 {k}K" : $"向下取整为 {k}K（{k*1024} 个 token）";
            return (k, $"CC Switch 的 DeepSeek Harness 上下文为 {tokens} 个 token，{size}。");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return (null, "系统 SQLite 组件不可用，无法读取 CC Switch。");
        }
        finally
        {
            if (stmt != 0) sqlite3_finalize(stmt);
            if (db != 0) sqlite3_close(db);
        }
    }
}
