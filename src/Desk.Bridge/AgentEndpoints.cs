using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;

namespace Desk.Bridge;

public static class AgentEndpoints
{
    public static void Map(WebApplication app, Settings settings, AgentMemory memory, VoiceService voice, ArkModel model)
    {
        app.MapGet("/api/agent/config", () => settings.Agent.View());
        app.MapGet("/api/agent/catalog", () => AgentCatalog.Data);
        app.MapGet("/api/agent/profile", () => settings.Profile.Read());
        app.MapPost("/api/agent/profile", async (HttpContext context) =>
        {
            try {
                var input = await context.Request.ReadFromJsonAsync<AgentProfileOptions>(context.RequestAborted) ?? throw new InvalidDataException("角色配置为空。");
                settings.Profile.Save(input); memory.InvalidatePending(); voice.Cancel();
                return Results.Ok(new { status = "角色与记忆设置已保存，下次对话立即生效。", profile = settings.Profile.Read() });
            } catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException) {
                return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "角色保存失败，请检查输入。" });
            }
        });
        app.MapPost("/api/agent/config", async (HttpContext context) =>
        {
            try {
                var input = await context.Request.ReadFromJsonAsync<AgentInput>(context.RequestAborted) ?? throw new InvalidDataException("配置为空。");
                settings.Agent.Save(input); voice.Cancel();
                return Results.Ok(new { status = "豆包配置已保存。", config = settings.Agent.View() });
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or CryptographicException or IOException) { return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "配置保存失败，请检查输入。" }); }
        });
        app.MapPost("/api/agent/test/text", async (HttpContext context) =>
        {
            try {
                var input = context.Request.ContentLength is > 0 ? await context.Request.ReadFromJsonAsync<PreviewInput>(context.RequestAborted) : null;
                var preview = input?.Model is { } selected ? AgentCatalog.Preview(settings.Agent.Read(), model: selected) : null;
                var result = await model.Complete("用简短中文回答。", "只回答：文字模型连接成功。", context.RequestAborted, preview: preview);
                return Results.Ok(new { status = result });
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "请检查所选模型。" }); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or CryptographicException) { return Results.Json(new { error = ex is IOException ? ex.Message : "连接失败或超时，请检查网络及密钥。" }, statusCode: 502); }
        });
        app.MapGet("/api/memory", () => memory.List());
        app.MapPost("/api/agent/test/voice", async (HttpContext context) =>
        {
            try {
                var input = context.Request.ContentLength is > 0 ? await context.Request.ReadFromJsonAsync<PreviewInput>(context.RequestAborted) : null;
                var options = settings.Agent.Read();
                if (input?.Speaker is { } selected) options = AgentCatalog.Preview(options, speaker: selected);
                context.Response.Headers.CacheControl = "no-store";
                return Results.Bytes(options.IsPlan ? await PlanSpeech.Test(options, context.RequestAborted) : await DoubaoConnection.Test(options, context.RequestAborted), "audio/wav");
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { return Results.BadRequest(new { error = ex is InvalidDataException ? ex.Message : "请检查所选音色。" }); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or System.Net.WebSockets.WebSocketException or OperationCanceledException or CryptographicException)
            { return Results.Json(new { error = ex is IOException ? ex.Message : "豆包语音连接失败，请检查网络与所选服务的凭据。" }, statusCode: 502); }
        });
        app.MapPost("/api/agent/test/asr", async (HttpContext context) =>
        {
            try {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted); timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var recognition = new PlanSpeech.Recognition(_ => { }, timeout.Token);
                await recognition.Connect(settings.Agent.Read());
                await recognition.Audio(new byte[6400]); _ = await recognition.Finish();
                return Results.Ok(new { status = "语音识别连接成功（静音协议测试；真实识别请使用 KEY）。" });
            } catch (Exception ex) when (ex is IOException or HttpRequestException or System.Net.WebSockets.WebSocketException or OperationCanceledException or TimeoutException or CryptographicException)
            { return Results.Json(new { error = ex is IOException ? ex.Message : "Agent Plan 语音识别连接失败或超时。" }, statusCode: 502); }
        });
        app.MapGet("/api/history", () => memory.History());
        app.MapPost("/api/memory/save", async (HttpContext context) =>
        {
            try {
                var input = await context.Request.ReadFromJsonAsync<MemoryInput>(context.RequestAborted) ?? throw new InvalidDataException("记忆为空。");
                var id = memory.Save(input.Id, input.Category, input.Text, input.Keywords, title: input.Title);
                voice.Cancel(); return Results.Ok(new { id });
            } catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { return Results.BadRequest(new { error = ex.Message }); }
        });
        app.MapPost("/api/memory/delete", async (HttpContext context) =>
        {
            var input = await context.Request.ReadFromJsonAsync<DeleteInput>(context.RequestAborted);
            if (input is null || !input.All && input.Id is null) return Results.BadRequest(new { error = "请指定要删除的记忆。" });
            memory.Delete(input.All ? null : input.Id); voice.Cancel(); return Results.Ok();
        });
        app.MapPost("/api/history/clear", () => { memory.ClearHistory(); voice.Cancel(); return Results.Ok(); });
    }
    private sealed record MemoryInput(long? Id, string Category = "个人偏好", string Text = "", string Keywords = "", string Title = "");
    private sealed record DeleteInput(long? Id = null, bool All = false);
    private sealed record PreviewInput(string? Model = null, string? Speaker = null);
}
