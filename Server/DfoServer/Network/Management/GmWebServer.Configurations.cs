using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DfoServer.Network.Management;

internal static partial class GmWebServer
{
    sealed record ConfigurationBody(long? ExpectedRevision, JsonElement Configuration, bool? Confirm);
    sealed record BroadcastBody(string? Target, string? Message, bool? Confirm);
    static void MapConfigurations(WebApplication app, IGmWebData data)
    {
        app.MapGet("/api/configurations/{name}", (string name) =>
        {
            if (name is not ("monster-ai" or "drop-control" or "raid-start" or "ops-rules")) return Bad("未知运行配置");
            try { return Results.Json(new { ok = true, data = data.ReadRuntimeConfiguration(name) }); }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or JsonException or IOException or UnauthorizedAccessException) { return Bad(error.Message); }
        });
        app.MapPost("/api/configurations/{name}", (HttpContext http, string name, ConfigurationBody body) =>
        {
            if (name is not ("monster-ai" or "drop-control" or "raid-start" or "ops-rules")) return Bad("未知运行配置");
            if (body.Confirm != true || body.ExpectedRevision is not >= 0 || body.Configuration.ValueKind != JsonValueKind.Object)
                return Bad("请重新读取配置并确认保存");
            try
            {
                var current = data.SaveRuntimeConfiguration(name, body.ExpectedRevision.Value, body.Configuration);
                data.Audit.Append(new(DateTimeOffset.Now, Operator(http), "configuration", name,
                    "保存运行配置", true, "", "", "OK"));
                return Results.Json(new { ok = true, data = current });
            }
            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or JsonException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                data.Audit.Append(new(DateTimeOffset.Now, Operator(http), "configuration", name,
                    "保存运行配置", false, "", "", error.Message));
                return Bad(error.Message);
            }
        });
        app.MapPost("/api/broadcast", (HttpContext http, BroadcastBody body) =>
        {
            if (body.Confirm != true) return Bad("需要二次确认");
            string target = string.IsNullOrWhiteSpace(body.Target) ? "all" : body.Target.Trim();
            string message = (body.Message ?? "").Trim();
            if (!Token.IsMatch(target) || message.Length is < 1 or > 200 || message.Any(char.IsControl))
                return Bad("公告目标或文本无效（1–200 字符，不含控制字符）");
            return Run(http, data, "broadcast", target, "-", $"notice {target} {message}", null);
        });
        app.MapGet("/api/abyss-events", (long? after, int? limit) =>
            Results.Json(new { ok = true, data = data.ReadAbyssEvents(after ?? 0, Math.Clamp(limit ?? 200, 1, 1000)) }));
        app.MapGet("/api/configurations/privilege-accounts", () =>
            Results.Json(new { ok = true, data = data.ReadPrivilegeAccounts() }));
        app.MapPost("/api/configurations/privilege-accounts", (HttpContext http, PrivilegeAccountsBody body) =>
        {
            if (body.Confirm != true || body.Accounts is null) return Bad("请提供特权账号列表并确认");
            var saved = data.SavePrivilegeAccounts(body.Accounts);
            data.Audit.Append(new(DateTimeOffset.Now, Operator(http), "privilege-accounts", "-", $"同步 {saved.Length} 个特权账号", true, "", "", "OK"));
            return Results.Json(new { ok = true, data = saved });
        });
        app.MapGet("/api/rankings/power", (int? limit) =>
            Results.Json(new { ok = true, data = data.ReadPowerRankings(Math.Clamp(limit ?? 100, 1, 200)) }));
    }

    sealed record PrivilegeAccountsBody(string[]? Accounts, bool? Confirm);
}
