using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Microsoft.AspNetCore.Http;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers.Http;

namespace pitTeam.Server.Services;

// [InviteDiag] read-only HTTP observation for the invite / group routes. It logs method, path and
// final status code (something /client/match/group/delete never reaches a callback for) and never
// changes the request pipeline: the prefix always returns true and every callback is guarded.
[Injectable(TypePriority = OnLoadOrder.Preload + 3)]
public sealed class FriendlyInviteDiagnosticsHooks(ISptLogger<FriendlyInviteDiagnosticsHooks> logger) : IOnLoad
{
    private const string Tag = "[InviteDiag][srv]";
    private const string GroupRouteMarker = "/client/match/group/";
    private static ISptLogger<FriendlyInviteDiagnosticsHooks>? log;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        log = logger;
        var harmony = new Harmony("xyz.pit.fireteam.server.invite-diag");
        try
        {
            var handle = typeof(SptHttpListener).GetMethod(
                "HandleAsync",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(MongoId), typeof(HttpContext), typeof(CancellationToken)],
                null);
            if (handle == null || handle.ReturnType != typeof(Task)) throw new MissingMethodException(typeof(SptHttpListener).FullName, "HandleAsync");
            harmony.Patch(handle, prefix: new HarmonyMethod(typeof(FriendlyInviteDiagnosticsHooks).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static)!));
            logger.Info($"{Tag} http invite/group diagnostics hook enabled.");
        }
        catch (Exception ex)
        {
            harmony.UnpatchSelf();
            logger.Warning($"{Tag} http invite/group diagnostics hook unavailable: {ex}");
        }

        return Task.CompletedTask;
    }

    private static bool Prefix(MongoId __0, HttpContext __1)
    {
        try
        {
            HttpRequest request = __1.Request;
            string path = request.Path.Value ?? string.Empty;
            if (path.IndexOf(GroupRouteMarker, StringComparison.OrdinalIgnoreCase) < 0) return true;

            string method = request.Method;
            string query = request.QueryString.HasValue ? request.QueryString.Value ?? string.Empty : string.Empty;
            long started = Stopwatch.GetTimestamp();
            log?.Info($"{Tag} http --> {method} {path}{query} session={__0}");

            __1.Response.OnCompleted(() =>
            {
                try
                {
                    double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    log?.Info($"{Tag} http <-- {method} {path} status={__1.Response.StatusCode} elapsed={ms:F0}ms session={__0}");
                }
                catch (Exception ex)
                {
                    log?.Warning($"{Tag} http completion log failed for {path}: {ex.Message}");
                }

                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            log?.Warning($"{Tag} http request log failed: {ex.Message}");
        }

        return true;
    }
}
