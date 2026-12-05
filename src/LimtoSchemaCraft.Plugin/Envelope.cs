#if HAVE_HOST
using System.Text.Json;
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Wire;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace LimtoSchemaCraft.Plugin;

/// <summary>
/// Writes the six-key envelope the game expects, with the same framing discipline the host
/// uses: serialize to a buffer and set ContentLength so the response is not chunked.
/// </summary>
internal static class Envelope
{
    internal static async Task WriteOkAsync(HttpContext ctx, object result, WireUpdated? updated = null)
    {
        var body = new WireEnvelope<object>
        {
            result = result,
            updated = updated ?? new WireUpdated
            {
                isInitialized = false,
                chanceList = new List<object>(),
                mailList = new List<object>(),
                missionList = new List<object>(),
                isResetMirrorDungeon = false,
            },
            synchronized = new WireSynchronized
            {
                noticeList = new List<object>(),
                mailContentList = new List<object>(),
            },
        };
        await WriteAsync(ctx, body).ConfigureAwait(false);
    }

    /// <summary>
    /// Business errors keep HTTP 200 (the client parses the body either way) and set
    /// `state` away from "ok" so the client's OnError path runs its resync instead of
    /// treating a refused write as applied.
    /// </summary>
    internal static async Task WriteErrorAsync(HttpContext ctx, int code, string message)
    {
        var body = new WireEnvelope<object>
        {
            state = "error",
            result = new Dictionary<string, object?>
            {
                ["errorCode"] = code,
                ["message"] = message,
            },
        };
        await WriteAsync(ctx, body).ConfigureAwait(false);
    }

    private static async Task WriteAsync(HttpContext ctx, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, LimtoJson.Options);
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength = bytes.Length;
        await ctx.Response.Body.WriteAsync(bytes).ConfigureAwait(false);
    }
}

/// <summary>
/// Reads `parameters` for a request. The host's LocalUserMiddleware already parsed and
/// stashed the envelope subtree (under the same literal key it uses), so most requests do
/// not need to touch the body again; the fallback re-reads it for any route the middleware
/// exempts.
/// </summary>
internal static class RequestBody
{
    private const string ParamsItemKey = "packet.parameters";

    internal static async Task<T?> ReadAsync<T>(HttpContext ctx) where T : class
    {
        if (ctx.Items[ParamsItemKey] is JsonElement element && element.ValueKind == JsonValueKind.Object)
            return element.Deserialize<T>(LimtoJson.Options);

        try
        {
            var envelope = await JsonSerializer.DeserializeAsync<RequestEnvelope<T>>(
                ctx.Request.Body, LimtoJson.Options).ConfigureAwait(false);
            return envelope?.parameters;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class RequestEnvelope<T>
    {
        // Assigned by the deserializer.
#pragma warning disable CS0649
        public T? parameters;
#pragma warning restore CS0649
    }
}

/// <summary>
/// Grants Limto rewards into the account's item list through the host's EF model, so the
/// drops actually land in the player's inventory instead of only being displayed.
/// </summary>
internal sealed class AccountRewardSink(IServiceProvider services) : IRewardSink
{
    public async Task GrantAsync(IReadOnlyList<WireElement> rewards, CancellationToken ct)
    {
        if (rewards.Count == 0) return;
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenLethe.Data.AppDbContext>();
            var store = new OpenLethe.Data.AccountStore(db);
            var account = await store.GetLocalAsync(ct).ConfigureAwait(false);
            if (account is null) return;

            var current = OpenLethe.Server.AccountFields.Get<List<OpenLethe.Server.Wire.AcquiredFromLostGlobalPieces>>(
                account.ItemList) ?? new List<OpenLethe.Server.Wire.AcquiredFromLostGlobalPieces>();

            foreach (var reward in rewards)
            {
                var existing = current.FirstOrDefault(i => i.item_id == reward.id);
                if (existing is null)
                    current.Add(new OpenLethe.Server.Wire.AcquiredFromLostGlobalPieces
                    {
                        item_id = reward.id,
                        num = reward.num,
                    });
                else
                    existing.num += reward.num;
            }

            account.ItemList = OpenLethe.Server.AccountFields.Set(current);
            account.UpdatedAt = DateTime.UtcNow;
            await store.SaveAsync(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A failed grant must not fail the request: the run is already settled and the
            // client has already been told the reward. The plugin log records it.
            throw;
        }
    }
}
#endif
