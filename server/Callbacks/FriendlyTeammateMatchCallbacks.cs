using pitTeam.Server.Models;
using pitTeam.Server.Services;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Ws;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Helpers.InRaid;

namespace pitTeam.Server.Callbacks;

[Injectable]
public class FriendlyTeammateMatchCallbacks(
    FriendlyTeammateService teammateService,
    FriendlyPostRaidService postRaidService,
    FollowerInsuranceRaidDiagnostics insuranceDiagnostics,
    HttpResponseUtil httpResponseUtil,
    NotificationSendHelper notificationSendHelper,
    MailSendService mailSendService,
    WeatherHelper weatherHelper,
    JsonUtil jsonUtil,
    ISptLogger<FriendlyTeammateMatchCallbacks> logger
)
{
    private const string InviteDiagTag = "[InviteDiag][srv]";

    public ValueTask<string> SendGroupInvite(
        string url,
        MatchGroupInviteSendRequest request,
        MongoId sessionId,
        string? previousOutput)
    {
        long modeGeneration = FriendlyModeRequestGate.Generation;
        // [InviteDiag] read-only: logs only, the invite flow below is unchanged.
        logger.Info($"{InviteDiagTag} SendGroupInvite enter session={sessionId} to={request.To ?? "<null>"} inLobby={request.InLobby} generation={modeGeneration} request={DiagCut(DiagJson(request), 1500)} previousOutput={DiagCut(previousOutput, 800)}");
        bool found = teammateService.TryGetRaidGroupCharacter(sessionId, request.To, out var teammate, out var rejectionReason, out var rejectionSender);
        logger.Info($"{InviteDiagTag} SendGroupInvite lookup session={sessionId} to={request.To ?? "<null>"} found={found} teammateId={teammate?.Id.ToString() ?? "<null>"} teammateAid={teammate?.Aid?.ToString() ?? "<null>"} nickname={teammate?.Info?.Nickname ?? "<null>"} isReady={teammate?.IsReady.ToString() ?? "<null>"} rejectionReason={rejectionReason ?? "<null>"} rejectionSender={rejectionSender?.ToString() ?? "<null>"}");
        if (!found)
        {
            if (teammate != null && !string.IsNullOrWhiteSpace(rejectionReason))
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1000);
                    bool pushed = false;
                    await FriendlyModeRequestGate.RunIfCurrent(modeGeneration, async () =>
                    {
                        var decline = new FriendlyGroupMatchInviteDecline
                        {
                            EventType = NotificationEventType.groupMatchInviteDecline,
                            EventIdentifier = new MongoId(),
                            Aid = teammate.Aid?.ToString(),
                            Nickname = teammate.Info?.Nickname ?? teammate.Aid?.ToString(),
                        };
                        logger.Info($"{InviteDiagTag} SendGroupInvite decline-push(+1000ms) session={sessionId} to={request.To ?? "<null>"} eventType={decline.EventType} eventIdentifier={decline.EventIdentifier} json={DiagCut(DiagJson(decline), 8000)}");
                        pushed = true;
                        await notificationSendHelper.SendMessageAsync(sessionId, decline);

                        if (rejectionSender != null)
                            teammateService.SendCompanionInvitationDecline(sessionId, rejectionSender, rejectionReason);
                        else
                            mailSendService.SendSystemMessageToPlayer(sessionId, rejectionReason, null);
                    });

                    if (!pushed)
                        logger.Warning($"{InviteDiagTag} SendGroupInvite decline-push skipped session={sessionId} generation={modeGeneration} currentGeneration={FriendlyModeRequestGate.Generation}");
                });

                return InviteResponse(teammate, sessionId, "decline");
            }

            logger.Info($"{InviteDiagTag} SendGroupInvite passthrough session={sessionId} to={request.To ?? "<null>"} returns={(previousOutput != null ? "previousOutput" : "NullResponse")} body={DiagCut(previousOutput ?? httpResponseUtil.NullResponse(), 1500)}");
            return new ValueTask<string>(previousOutput ?? httpResponseUtil.NullResponse());
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(1000);
            bool pushed = false;
            await FriendlyModeRequestGate.RunIfCurrent(modeGeneration, async () =>
            {
                var acceptedTeammate = teammate!;

                var accept = new FriendlyGroupMatchInviteAccept
                {
                    EventType = NotificationEventType.groupMatchInviteAccept,
                    EventIdentifier = new MongoId(),
                    Id = acceptedTeammate.Id,
                    Aid = acceptedTeammate.Aid?.ToString(),
                    Info = acceptedTeammate.Info,
                    VisualRepresentation = acceptedTeammate.VisualRepresentation,
                    IsReady = true,
                };
                logger.Info($"{InviteDiagTag} SendGroupInvite accept-push(+1000ms) session={sessionId} to={request.To ?? "<null>"} eventType={accept.EventType} eventIdentifier={accept.EventIdentifier} json={DiagCut(DiagJson(accept), 8000)}");
                pushed = true;
                await notificationSendHelper.SendMessageAsync(sessionId, accept);
            });

            if (!pushed)
                logger.Warning($"{InviteDiagTag} SendGroupInvite accept-push skipped session={sessionId} generation={modeGeneration} currentGeneration={FriendlyModeRequestGate.Generation}");
        });

        return InviteResponse(teammate!, sessionId, "accept");
    }

    private ValueTask<string> InviteResponse(GroupCharacter teammate, MongoId sessionId, string kind)
    {
        // SPT returns a bare string. EFT expects a pending group player here.
        // The separate accept or decline notification resolves the invitation.
        string requestId = new MongoId().ToString();
        string body = httpResponseUtil.GetBody(new
        {
            requestId,
            groupPlayer = teammate with { IsReady = false }
        });
        logger.Info($"{InviteDiagTag} SendGroupInvite response kind={kind} session={sessionId} requestId={requestId} json={DiagCut(body, 8000)}");
        return new ValueTask<string>(body);
    }

    // [InviteDiag] helpers: never throw into the invite flow.
    private string DiagJson<T>(T value)
    {
        try
        {
            return jsonUtil.Serialize(value) ?? "<null>";
        }
        catch (Exception ex)
        {
            return $"<serialize failed: {ex.GetType().Name}: {ex.Message}>";
        }
    }

    private static string DiagCut(string? text, int max)
    {
        if (text == null) return "<null>";
        return text.Length <= max ? text : $"{text[..max]}...<truncated total={text.Length}>";
    }

    public ValueTask<string> GenerateFollowerProfile(
        string url,
        FriendlyTeammateFollowerGenerateRequest request,
        MongoId sessionId)
    {
        var found = string.IsNullOrWhiteSpace(request.QuestCompanionRole)
            ? teammateService.TryGetSpawnProfile(sessionId, request.MemberId, request.Custom?.Health, out var teammate, request.PreparationToken)
            : teammateService.TryGetQuestCompanionProfile(sessionId, request.QuestCompanionRole, request.MemberId,
                request.SelectedMemberCount, request.Custom?.Health, out teammate, request.PreparationToken);
        if (!found)
        {
            return new ValueTask<string>(httpResponseUtil.GetBody(Array.Empty<object>()));
        }

        string profileId = teammate?.Id.ToString() ?? request.MemberId ?? "unknown";
        insuranceDiagnostics.CaptureGeneratedFollower(sessionId, teammate);
        HashSet<string> protectedSpawnIds = teammateService.GetProtectedSpawnItemIdsForExtraction(teammate);
        if (teammateService.ProtectsCompanionSpawnInventory(teammate))
        {
            postRaidService.RegisterCompanionSpawnProtection(sessionId, profileId, protectedSpawnIds);
        }
        else
        {
            postRaidService.RegisterProtectedRaidItemIds(sessionId, protectedSpawnIds, $"server-generated teammate spawn equipment {profileId}");
        }

        return new ValueTask<string>(httpResponseUtil.GetBody(new[] { teammate }));
    }

    public ValueTask<string> GetFollowerDetails(string url, EmptyRequestData request, MongoId sessionId)
    {
        var details = teammateService.ListFollowerDetails(sessionId);
        return new ValueTask<string>(httpResponseUtil.GetBody(details));
    }

    public ValueTask<string> PrepareCompanionRaid(FriendlyCompanionRaidPreparationRequest request, MongoId sessionId)
    {
        if (request.RaidConfiguration is { Location: { Length: > 0 } location } configuration)
            configuration.IsNightRaid = weatherHelper.IsNightTime(configuration.TimeVariant, location);
        return new(httpResponseUtil.GetBody(teammateService.PrepareCompanionRaid(sessionId, request)));
    }

    public ValueTask<string> PersistFollowerProgress(
        string url,
        FriendlyTeammateFollowerProgressBatchRequest request,
        MongoId sessionId)
    {
        teammateService.PersistFollowerProgress(sessionId, request.Entries);
        return new ValueTask<string>(httpResponseUtil.EmptyResponse());
    }
}
