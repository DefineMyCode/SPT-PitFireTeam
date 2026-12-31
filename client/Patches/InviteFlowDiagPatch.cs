using System;
using System.Reflection;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UI.Matchmaker.Group;
using UnityEngine;
using UnityEngine.EventSystems;

namespace pitTeam.Patches
{
    // [InviteDiag] round 2: read-only traces for the native "invite to group" click chain.
    // Nothing here changes game state; every game-object read is guarded and failures only
    // produce one warning line.
    internal static class InviteFlowDiag
    {
        internal static RaidGroupContextInteractions? AsGroupContext(ContextInteractions<ERaidPlayerButton>? instance)
        {
            try
            {
                return instance == null ? null : instance.TryCast<RaidGroupContextInteractions>();
            }
            catch
            {
                return null;
            }
        }

        internal static string DescribeContext(RaidGroupContextInteractions? context)
        {
            if (context == null)
            {
                return "ctx=<null>";
            }

            string? aid = null;
            try
            {
                aid = context._selectedPlayer?.AccountId ?? context._accountId;
            }
            catch
            {
            }

            IMatchmakerController? controller = null;
            try
            {
                controller = context._matchmakerPlayersController;
            }
            catch
            {
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("acct=").Append(InviteDiag.Try(() => context._accountId ?? "<null>"));
            sb.Append(" inLobby=").Append(InviteDiag.Try(() => context._inLobby.ToString()));
            sb.Append(" selected=").Append(InviteDiag.Try(() => InviteDiag.DescribePlayer(context._selectedPlayer)));
            sb.Append(" canShowProfile=").Append(InviteDiag.Try(() => context._canShowProfile.ToString()));
            sb.Append(" allowFriendPin=").Append(InviteDiag.Try(() => context._allowFriendPin.ToString()));
            sb.Append(" | ").Append(InviteDiag.DescribeController(controller, string.IsNullOrEmpty(aid) ? null : aid));
            return sb.ToString();
        }

        internal static string DescribeSending(BaseMatchmakerController<RaidSettings> controller)
        {
            return "isSendingInvite=" + InviteDiag.Try(() => controller._isSendingInvite.ToString())
                + " isProcessingInvite=" + InviteDiag.Try(() => controller._isProcessingInvite.ToString())
                + " canHandleNextInvite=" + InviteDiag.Try(() => controller.CanHandleNextInvite.ToString())
                + " isInvited=" + InviteDiag.Try(() => controller.IsInvited.ToString());
        }

        internal static string DescribePanel(FriendListInvitePlayerPanel panel)
        {
            return "matchmakerNull=" + InviteDiag.Try(() => (panel._matchmaker == null).ToString())
                + " cachedRaidPlayers=" + InviteDiag.Try(() => (panel._cachedRaidPlayers?.Count ?? -1).ToString())
                + " rebuiltFriendPlayers=" + InviteDiag.Try(() => (panel._rebuiltFriendPlayers?.Count ?? -1).ToString())
                + " groupMemberAccountIds=" + InviteDiag.Try(() => (panel._groupMemberAccountIds?.Count ?? -1).ToString());
        }

        internal static string DescribeRaidPlayer(RaidPlayer? player)
        {
            if (player == null)
            {
                return "<null>";
            }

            return InviteDiag.Try(() => $"{player.AccountId}/{player.Id}(L={player.IsLeader},R={player.IsReady},{player.Info?.Nickname ?? "?"})");
        }
    }

    // [click] ContextInteractions<ERaidPlayerButton>.ExecuteInteraction(button): the native click entry.
    internal sealed class RaidContextExecuteInteractionDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ContextInteractions<ERaidPlayerButton>), "ExecuteInteraction", new[] { typeof(ERaidPlayerButton) });
        }

        [PatchPrefix]
        private static void PatchPrefix(ContextInteractions<ERaidPlayerButton> __instance, ERaidPlayerButton __0)
        {
            try
            {
                RaidGroupContextInteractions? ctx = InviteFlowDiag.AsGroupContext(__instance);
                string active = InviteDiag.Try(() => ctx == null ? "<n/a>" : ctx.IsActive(__0).ToString());
                string interactive = InviteDiag.Try(() =>
                {
                    if (ctx == null)
                    {
                        return "<n/a>";
                    }

                    IResult? result = ctx.IsInteractive(__0);
                    if (result == null)
                    {
                        return "<null>";
                    }

                    return $"interactive.Succeed={InviteDiag.Try(() => result.Succeed.ToString())} Failed={InviteDiag.Try(() => result.Failed.ToString())} ErrorCode={InviteDiag.Try(() => result.ErrorCode.ToString())} Error={InviteDiag.Try(() => result.Error ?? "<null>")}";
                });
                InviteDiag.Log($"[click] ENTER ExecuteInteraction button={__0} wrapperType={__instance?.GetType().Name ?? "<null>"} IsActive={active} {interactive} | {InviteFlowDiag.DescribeContext(ctx)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("click-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(ERaidPlayerButton __0, bool __result, bool __runOriginal)
        {
            try
            {
                InviteDiag.Log($"[click] EXIT ExecuteInteraction button={__0} result={__result} runOriginal={__runOriginal}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("click-postfix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(ContextInteractions<ERaidPlayerButton> __instance, ERaidPlayerButton __0, Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    RaidGroupContextInteractions? ctx = InviteFlowDiag.AsGroupContext(__instance);
                    InviteDiag.Log($"[click] THROW ExecuteInteraction button={__0} ex={__exception.GetType().Name}: {__exception.Message} | {InviteFlowDiag.DescribeContext(ctx)}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [exec] RaidGroupContextInteractions.ExecuteInteractionInternal(button): the native per-button handler.
    internal sealed class RaidContextExecuteInternalDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.DeclaredMethod(typeof(RaidGroupContextInteractions), "ExecuteInteractionInternal", new[] { typeof(ERaidPlayerButton) });
        }

        [PatchPrefix]
        private static void PatchPrefix(RaidGroupContextInteractions __instance, ERaidPlayerButton __0)
        {
            try
            {
                InviteDiag.Log($"[exec] ENTER ExecuteInteractionInternal button={__0} | {InviteFlowDiag.DescribeContext(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("exec-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(RaidGroupContextInteractions __instance, ERaidPlayerButton __0, bool __runOriginal)
        {
            try
            {
                InviteDiag.Log($"[exec] EXIT ExecuteInteractionInternal button={__0} runOriginal={__runOriginal} | {InviteFlowDiag.DescribeContext(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("exec-postfix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(RaidGroupContextInteractions __instance, ERaidPlayerButton __0, Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[exec] THROW ExecuteInteractionInternal button={__0} ex={__exception.GetType().Name}: {__exception.Message} | {InviteFlowDiag.DescribeContext(__instance)}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [invg] RaidGroupContextInteractions.InviteInGroup(): native invite button body (may be inlined into ExecuteInteractionInternal).
    internal sealed class RaidInviteInGroupDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(RaidGroupContextInteractions), "InviteInGroup", Type.EmptyTypes);
        }

        [PatchPrefix]
        private static void PatchPrefix(RaidGroupContextInteractions __instance)
        {
            try
            {
                InviteDiag.Log($"[invg] ENTER InviteInGroup | {InviteFlowDiag.DescribeContext(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("invg-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(RaidGroupContextInteractions __instance, bool __runOriginal)
        {
            try
            {
                InviteDiag.Log($"[invg] EXIT InviteInGroup runOriginal={__runOriginal} | {InviteFlowDiag.DescribeContext(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("invg-postfix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(RaidGroupContextInteractions __instance, Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[invg] THROW InviteInGroup ex={__exception.GetType().Name}: {__exception.Message} | {InviteFlowDiag.DescribeContext(__instance)}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [invg-cb] RaidGroupContextInteractions._InviteInGroup_b__20_0(): the callback handed to SendInvite by InviteInGroup.
    internal sealed class RaidInviteCallbackDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(RaidGroupContextInteractions), "_InviteInGroup_b__20_0", Type.EmptyTypes);
        }

        [PatchPrefix]
        private static void PatchPrefix(RaidGroupContextInteractions __instance)
        {
            try
            {
                InviteDiag.Log($"[invg-cb] callback _InviteInGroup_b__20_0 invoked | {InviteFlowDiag.DescribeContext(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("invg-cb-prefix", ex);
            }
        }
    }

    // [invited] RaidGroupContextInteractions.IsInvited(profileAid): gate used by the invite button.
    internal sealed class RaidIsInvitedDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(RaidGroupContextInteractions), "IsInvited", new[] { typeof(string) });
        }

        [PatchPostfix]
        private static void PatchPostfix(RaidGroupContextInteractions __instance, string __0, bool __result, bool __runOriginal)
        {
            try
            {
                string line = $"aid={__0 ?? "<null>"} result={__result} runOriginal={__runOriginal} acct={InviteDiag.Try(() => __instance._accountId ?? "<null>")} inLobby={InviteDiag.Try(() => __instance._inLobby.ToString())} sentInvites={InviteDiag.Try(() => (__instance._matchmakerPlayersController?.SentInvites?.Count ?? -1).ToString())}";
                InviteDiag.LogThrottled("invited", line, 1f);
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("invited-postfix", ex);
            }
        }
    }

    // [send] BaseMatchmakerController<RaidSettings>.SendInvite(string accountId, bool inLobby, Action callback).
    internal sealed class InviteSendDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BaseMatchmakerController<RaidSettings>), "SendInvite", new[] { typeof(string), typeof(bool), typeof(Action) });
        }

        [PatchPrefix]
        private static void PatchPrefix(BaseMatchmakerController<RaidSettings> __instance, string __0, bool __1, Action __2, ref string __state)
        {
            __state = string.Empty;
            try
            {
                MatchmakerPlayersController? matchmaker = __instance.TryCast<MatchmakerPlayersController>();
                IMatchmakerController? controller = matchmaker;
                string before = $"groupPlayers={InviteDiag.Try(() => (controller?.GroupPlayers?.Count ?? -1).ToString())} sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())}";
                __state = before;
                InviteDiag.Log($"[send] ENTER SendInvite accountId={__0 ?? "<null>"} inLobby={__1} callbackNull={__2 == null} {InviteFlowDiag.DescribeSending(__instance)} before: {before} | {InviteDiag.DescribeController(controller, __0)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("send-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(BaseMatchmakerController<RaidSettings> __instance, string __0, string __state, bool __runOriginal)
        {
            try
            {
                MatchmakerPlayersController? matchmaker = __instance.TryCast<MatchmakerPlayersController>();
                IMatchmakerController? controller = matchmaker;
                InviteDiag.Log($"[send] EXIT SendInvite accountId={__0 ?? "<null>"} runOriginal={__runOriginal} {InviteFlowDiag.DescribeSending(__instance)} before: {__state ?? "<null>"} -> after: groupPlayers={InviteDiag.Try(() => (controller?.GroupPlayers?.Count ?? -1).ToString())} sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())} isInvitedByMe={InviteDiag.Try(() => (controller?.IsInvitedByMe(__0 ?? string.Empty) ?? false).ToString())}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("send-postfix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[send] THROW SendInvite ex={__exception.GetType().Name}: {__exception.Message}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [sent] BaseMatchmakerController<RaidSettings>.AddSentInvite(GroupInvite): where SentInvites is filled natively.
    internal sealed class InviteAddSentDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BaseMatchmakerController<RaidSettings>), "AddSentInvite", new[] { typeof(GroupInvite) });
        }

        [PatchPrefix]
        private static void PatchPrefix(BaseMatchmakerController<RaidSettings> __instance, GroupInvite __0)
        {
            try
            {
                MatchmakerPlayersController? matchmaker = __instance.TryCast<MatchmakerPlayersController>();
                IMatchmakerController? controller = matchmaker;
                string invite = InviteDiag.Try(() => __0 == null ? "<null>" : $"id={__0.Id} requestId={__0.RequestId} from={__0.From} to={__0.To} members={__0.Members?.Length ?? 0}");
                InviteDiag.Log($"[sent] AddSentInvite invite={invite} before: sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())} groupPlayers={InviteDiag.Try(() => (controller?.GroupPlayers?.Count ?? -1).ToString())} {InviteFlowDiag.DescribeSending(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("addsent-prefix", ex);
            }
        }
    }

    // [sent] BaseMatchmakerController<RaidSettings>.RemoveSentInvite(playerAid).
    internal sealed class InviteRemoveSentDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BaseMatchmakerController<RaidSettings>), "RemoveSentInvite", new[] { typeof(string) });
        }

        [PatchPrefix]
        private static void PatchPrefix(BaseMatchmakerController<RaidSettings> __instance, string __0)
        {
            try
            {
                MatchmakerPlayersController? matchmaker = __instance.TryCast<MatchmakerPlayersController>();
                IMatchmakerController? controller = matchmaker;
                InviteDiag.Log($"[sent] RemoveSentInvite aid={__0 ?? "<null>"} before: sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("removesent-prefix", ex);
            }
        }
    }

    // [sent] BaseMatchmakerController<RaidSettings>.ClearSentInvites().
    internal sealed class InviteClearSentDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BaseMatchmakerController<RaidSettings>), "ClearSentInvites", Type.EmptyTypes);
        }

        [PatchPrefix]
        private static void PatchPrefix(BaseMatchmakerController<RaidSettings> __instance)
        {
            try
            {
                MatchmakerPlayersController? matchmaker = __instance.TryCast<MatchmakerPlayersController>();
                IMatchmakerController? controller = matchmaker;
                InviteDiag.Log($"[sent] ClearSentInvites before: sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("clearsent-prefix", ex);
            }
        }
    }

    // [req] FriendListInvitePlayerPanel.RequestGroupContextMenu(player, pos): row click that opens the native menu.
    internal sealed class FriendListRequestGroupContextMenuDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(FriendListInvitePlayerPanel), "RequestGroupContextMenu", new[] { typeof(RaidPlayer), typeof(Vector2) });
        }

        [PatchPrefix]
        private static void PatchPrefix(FriendListInvitePlayerPanel __instance, RaidPlayer __0, Vector2 __1)
        {
            try
            {
                InviteDiag.Log($"[req] ENTER RequestGroupContextMenu player={InviteFlowDiag.DescribeRaidPlayer(__0)} pos={__1} | {InviteFlowDiag.DescribePanel(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("req-group-prefix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(FriendListInvitePlayerPanel __instance, RaidPlayer __0, Vector2 __1, Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[req] THROW RequestGroupContextMenu player={InviteFlowDiag.DescribeRaidPlayer(__0)} ex={__exception.GetType().Name}: {__exception.Message}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [req] FriendListInvitePlayerPanel.RequestFriendContextMenu(player, pos): the other native menu entry.
    internal sealed class FriendListRequestFriendContextMenuDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(FriendListInvitePlayerPanel), "RequestFriendContextMenu", new[] { typeof(RaidPlayer), typeof(Vector2) });
        }

        [PatchPrefix]
        private static void PatchPrefix(FriendListInvitePlayerPanel __instance, RaidPlayer __0, Vector2 __1)
        {
            try
            {
                InviteDiag.Log($"[req] ENTER RequestFriendContextMenu player={InviteFlowDiag.DescribeRaidPlayer(__0)} pos={__1} | {InviteFlowDiag.DescribePanel(__instance)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("req-friend-prefix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(FriendListInvitePlayerPanel __instance, RaidPlayer __0, Vector2 __1, Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[req] THROW RequestFriendContextMenu player={InviteFlowDiag.DescribeRaidPlayer(__0)} ex={__exception.GetType().Name}: {__exception.Message}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [rebuild] FriendListInvitePlayerPanel.RebuildFriendList(): native list rebuild (runs on our patched list).
    internal sealed class FriendListRebuildDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(FriendListInvitePlayerPanel), "RebuildFriendList", Type.EmptyTypes);
        }

        [PatchPrefix]
        private static void PatchPrefix(FriendListInvitePlayerPanel __instance)
        {
            try
            {
                InviteDiag.LogThrottled("rebuild", $"ENTER RebuildFriendList before: {InviteFlowDiag.DescribePanel(__instance)}", 0.5f);
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("rebuild-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(FriendListInvitePlayerPanel __instance, bool __runOriginal)
        {
            try
            {
                InviteDiag.LogThrottled("rebuild", $"EXIT RebuildFriendList runOriginal={__runOriginal} after: {InviteFlowDiag.DescribePanel(__instance)}", 0.5f);
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("rebuild-postfix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[rebuild] THROW RebuildFriendList ex={__exception.GetType().Name}: {__exception.Message}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [InviteDiag] round 3: log-only trace of the teammate row click path in the invite dialog.
    // RaidReadyPlayerPanel.OnPointerClick should fire for every left/right click on a ready-player row
    // and hand the click to RaidReadyList.PlayerPanelOnPlayerClick via OnPlayerClickField.
    internal sealed class RaidReadyPlayerPanelClickDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(RaidReadyPlayerPanel), "OnPointerClick", new[] { typeof(PointerEventData) });
        }

        [PatchPrefix]
        private static void PatchPrefix(RaidReadyPlayerPanel __instance, PointerEventData __0)
        {
            try
            {
                string line = "ENTER RaidReadyPlayerPanel.OnPointerClick"
                    + $" button={InviteDiag.Try(() => __0 == null ? "<null>" : __0.button.ToString())}"
                    + $" player={InviteDiag.Try(() => InviteFlowDiag.DescribeRaidPlayer(__instance._player))}"
                    + $" enabled={InviteDiag.Try(() => __instance.enabled.ToString())}"
                    + $" activeInHierarchy={InviteDiag.Try(() => __instance.gameObject.activeInHierarchy.ToString())}"
                    + $" isActiveAndEnabled={InviteDiag.Try(() => __instance.isActiveAndEnabled.ToString())}"
                    + $" OnPlayerClickFieldNull={InviteDiag.Try(() => (__instance.OnPlayerClickField == null).ToString())}";
                InviteDiag.LogThrottled("rowclick", line, 0.5f);
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("rowclick-prefix", ex);
            }
        }

        [PatchFinalizer]
        private static Exception PatchFinalizer(Exception __exception)
        {
            try
            {
                if (__exception != null)
                {
                    InviteDiag.Log($"[rowclick] THROW RaidReadyPlayerPanel.OnPointerClick ex={__exception.GetType().Name}: {__exception.Message}");
                }
            }
            catch
            {
            }

            return __exception;
        }
    }

    // [InviteDiag] round 3: log-only trace of the list-side click relay. If [rowclick] fires but
    // [listclick] does not, the row's OnPlayerClickField is not wired to this list; if [listclick] fires
    // with OnPlayerClickFieldNull=True, the list itself lost its handler.
    internal sealed class RaidReadyListClickDiagPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(RaidReadyList), "PlayerPanelOnPlayerClick", new[] { typeof(RaidPlayer), typeof(Vector2) });
        }

        [PatchPrefix]
        private static void PatchPrefix(RaidReadyList __instance, RaidPlayer __0, Vector2 __1)
        {
            try
            {
                string line = "ENTER RaidReadyList.PlayerPanelOnPlayerClick"
                    + $" player={InviteDiag.Try(() => InviteFlowDiag.DescribeRaidPlayer(__0))}"
                    + $" pos={__1}"
                    + $" OnPlayerClickFieldNull={InviteDiag.Try(() => (__instance.OnPlayerClickField == null).ToString())}"
                    + $" playerPanels={InviteDiag.Try(() => (__instance._playerPanels?.Count ?? -1).ToString())}"
                    + $" displayPlayers={InviteDiag.Try(() => (__instance._displayPlayersList?.Count ?? -1).ToString())}"
                    + $" activeInHierarchy={InviteDiag.Try(() => __instance.gameObject.activeInHierarchy.ToString())}";
                InviteDiag.LogThrottled("listclick", line, 0.2f);
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("listclick-prefix", ex);
            }
        }
    }
}