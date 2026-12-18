#if HAVE_HOST
using LimtoSchemaCraft.Game;
using LimtoSchemaCraft.Store;
using LimtoSchemaCraft.Static;
using LimtoSchemaCraft.Wire;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenLethe.Plugins;
using OpenLethe.Server;

namespace LimtoSchemaCraft.Plugin;

/// <summary>
/// The DLL plugin: registers the engine with the host container and maps the 15 Limtochess
/// endpoints. Every route is a NEW path (the host maps 94 static packets and none of them
/// are Limto), so this can never collide with a built-in endpoint.
/// </summary>
public sealed class LimtoSchemaCraftPlugin : IPlugin
{
    public string Id => "limto-schemacraft";

    public void ConfigureServices(IServiceCollection services, IConfiguration cfg)
    {
        var contentRoot = cfg["contentRoot"];
        if (string.IsNullOrWhiteSpace(contentRoot)) contentRoot = AppContext.BaseDirectory;

        var staticRoot = FirstExisting(
            Environment.GetEnvironmentVariable("STATIC_DATA_DIR"),
            cfg["StaticDataDir"],
            Path.Combine(contentRoot, "static"));
        var dataDir = FirstExisting(
            Environment.GetEnvironmentVariable("LIMTO_DATA_DIR"),
            Path.Combine(contentRoot, "data", "limto"));

        var tables = StaticBundle.Load(staticRoot);
        services.AddSingleton(tables);
        services.AddSingleton(new RunStore(dataDir));
        services.AddSingleton<IRewardSink, AccountRewardSink>();

        // Modded identities (Lethe `custom_limbus_data/personality`). The client shows them
        // in its SchemaCraft start screen because its catalogue is built from the LIVE static
        // tables; the server's static data only has official rows, so resolve them from the
        // same mods tree on this machine. Loaded once per server process.
        services.AddSingleton(sp =>
        {
            var paths = sp.GetService<LocalPaths>();
            var root = ResolveModsRoot(cfg, paths, contentRoot);
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("limto-schemacraft");
            Action<string> warn = msg =>
            {
                if (logger is not null) logger.LogInformation("{Message}", msg);
                else Console.WriteLine("[limto-schemacraft] " + msg);
            };
            var officialIds = (tables.Catalog?.personalityList ?? new List<PersonalityRow>())
                .Select(p => p.personalityId).ToHashSet();
            if (root is null)
            {
                warn("custom personalities: no Lethe mods tree found (official personalities only); "
                     + "set LIMTO_MODS_DIR or LimtoModsDir if the mods live elsewhere");
                return CustomPersonalityIndex.Empty;
            }
            return CustomPersonalityIndex.Load(root, tables.CostDials, officialIds, warn);
        });

        services.AddSingleton(sp => new LimtoEngine(
            sp.GetRequiredService<StaticBundle>(),
            sp.GetRequiredService<RunStore>(),
            sp.GetRequiredService<IRewardSink>(),
            custom: sp.GetRequiredService<CustomPersonalityIndex>()));
    }

    /// <summary>
    /// The Lethe mods root (`.../Lethe/mods`). In a real PortableLethe install the framework
    /// exports MOD_FILES_DIR = the game's BepInEx/plugins (ServerRunner), so the first two
    /// candidates find it. LIMTO_MODS_DIR / LimtoModsDir is an explicit override for other
    /// layouts (community server, tests); the content-root guess is the last resort.
    /// </summary>
    private static string? ResolveModsRoot(IConfiguration cfg, LocalPaths? paths, string contentRoot)
    {
        var candidates = new List<string?>();
        var configured = Environment.GetEnvironmentVariable("LIMTO_MODS_DIR");
        if (string.IsNullOrWhiteSpace(configured)) configured = cfg["LimtoModsDir"];
        if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);

        if (paths is not null)
        {
            if (!string.IsNullOrWhiteSpace(paths.ModFilesDir))
                candidates.Add(Path.Combine(paths.ModFilesDir, "Lethe", "mods"));
            if (!string.IsNullOrWhiteSpace(paths.GameDir))
                candidates.Add(Path.Combine(paths.GameDir, "BepInEx", "plugins", "Lethe", "mods"));
        }

        try
        {
            candidates.Add(Path.GetFullPath(Path.Combine(contentRoot, "..", "..", "BepInEx", "plugins", "Lethe", "mods")));
        }
        catch (Exception)
        {
            // contentRoot may be a virtual/relative path in a test host; no fallback then.
        }

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(full)) return full;
            }
            catch (Exception)
            {
                // An invalid candidate is skipped; a later one can still win.
            }
        }
        return null;
    }

    /// <summary>First candidate that exists, else the first non-empty one, else a non-null
    /// fallback so a missing directory degrades to a path instead of a crash.</summary>
    private static string FirstExisting(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && Directory.Exists(c))
        ?? candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))
        ?? AppContext.BaseDirectory;

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/GetLimtoChessInfo", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqGetInfo>(ctx, engine, (e, r, ct) => e.GetInfoAsync(r, ct)));

        app.MapPost("/api/RollLimtoChessAutoSelect", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqRollAutoSelect>(ctx, engine, (e, r, ct) => e.RollAutoSelectAsync(r, ct)));

        app.MapPost("/api/StartLimtoChess", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqStart>(ctx, engine, (e, r, ct) => e.StartAsync(r, ct)));

        app.MapPost("/api/RollLimtoChessDice", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqRollDice>(ctx, engine, (e, r, ct) => e.RollDiceAsync(r, ct)));

        app.MapPost("/api/MoveLimtoChessRoom", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqMove>(ctx, engine, (e, r, ct) => e.MoveAsync(r, ct)));

        app.MapPost("/api/EndLimtoChessBattle", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqEndBattle>(ctx, engine, (e, r, ct) => e.EndBattleAsync(r, ct)));

        app.MapPost("/api/SelectLimtoChessChoice", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqSelectChoice>(ctx, engine, (e, r, ct) => e.SelectChoiceAsync(r, ct)));

        app.MapPost("/api/SelectLimtoChessSectionBossReward", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqSelectSectionBossReward>(ctx, engine,
                (e, r, ct) => e.SelectSectionBossRewardAsync(r, ct)));

        app.MapPost("/api/SelectLimtoChessTemptation", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqSelectTemptation>(ctx, engine, (e, r, ct) => e.SelectTemptationAsync(r, ct)));

        app.MapPost("/api/UseLimtoChessUniversalShard", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqUseUniversalShard>(ctx, engine, (e, r, ct) => e.UseUniversalShardAsync(r, ct)));

        app.MapPost("/api/RerollLimtoChessPack", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqRerollPack>(ctx, engine, (e, r, ct) => e.RerollPackAsync(r, ct)));

        app.MapPost("/api/RerollLimtoChessPackCard", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqRerollPackCard>(ctx, engine, (e, r, ct) => e.RerollPackCardAsync(r, ct)));

        app.MapPost("/api/GiveUpLimtoChess", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqGiveUp>(ctx, engine, (e, r, ct) => e.GiveUpAsync(r, ct)));

        app.MapPost("/api/GetLimtoChessReport", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqGetReport>(ctx, engine, (e, r, ct) => e.GetReportAsync(r, ct)));

        app.MapPost("/api/AcquireLimtoChessReward", (HttpContext ctx, LimtoEngine engine) =>
            Dispatch<ReqAcquireReward>(ctx, engine, (e, r, ct) => e.AcquireRewardAsync(r, ct)));
    }

    private static async Task<IResult> Dispatch<TReq>(
        HttpContext ctx,
        LimtoEngine engine,
        Func<LimtoEngine, TReq, CancellationToken, Task<Reply>> op)
        where TReq : class, new()
    {
        TReq? request;
        try
        {
            request = await RequestBody.ReadAsync<TReq>(ctx).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await Envelope.WriteErrorAsync(ctx, LimtoError.ConfigError, "unreadable parameters: " + e.Message)
                .ConfigureAwait(false);
            return Results.Empty;
        }

        // A missing `parameters` subtree is legal on these endpoints (the official client
        // always sends it, but a probe should still get a shaped answer, not a 400).
        request ??= new TReq();

        Reply reply;
        try
        {
            reply = await op(engine, request, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await Envelope.WriteErrorAsync(ctx, LimtoError.ConfigError, e.GetType().Name + ": " + e.Message)
                .ConfigureAwait(false);
            return Results.Empty;
        }

        if (reply.Ok)
            await Envelope.WriteOkAsync(ctx, reply.Result!).ConfigureAwait(false);
        else
            await Envelope.WriteErrorAsync(ctx, reply.ErrorCode, reply.ErrorMessage ?? "").ConfigureAwait(false);
        return Results.Empty;
    }
}
#endif
