using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using EFT;
using EFT.Communications;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace pitTeam.Patches
{
    // [InviteDiag] read-only helpers for the group-invite diagnostics. Nothing here changes game state;
    // every game-object read is guarded and failures only produce one warning line.
    internal static class InviteDiag
    {
        internal const string Tag = "[InviteDiag][cli]";

        private static readonly Dictionary<string, float> LastLoggedAt = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly List<string> ExpiredKeys = new List<string>();

        internal static void Log(string message)
        {
            try
            {
                pitFireTeam.Log.LogInfo(Tag + " " + message);
            }
            catch
            {
            }
        }

        internal static void LogFailure(string where, Exception ex)
        {
            try
            {
                pitFireTeam.Log.LogWarning($"{Tag} {where} diagnostics failed: {ex.GetType().Name}: {ex.Message}");
            }
            catch
            {
            }
        }

        // Time-based dedupe: entries older than the window are dropped on every call, so a stale
        // menu/raid state cannot survive in the dictionary (Unity time resets also expire them).
        internal static void LogThrottled(string kind, string line, float windowSeconds)
        {
            float now = Time.time;
            ExpiredKeys.Clear();
            foreach (KeyValuePair<string, float> pair in LastLoggedAt)
            {
                if (now < pair.Value || now - pair.Value >= windowSeconds)
                {
                    ExpiredKeys.Add(pair.Key);
                }
            }

            for (int i = 0; i < ExpiredKeys.Count; i++)
            {
                LastLoggedAt.Remove(ExpiredKeys[i]);
            }

            string key = kind + "|" + line;
            if (LastLoggedAt.ContainsKey(key))
            {
                return;
            }

            LastLoggedAt[key] = now;
            Log($"[{kind}] {line}");
        }

        internal static string Try(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                return $"<err:{ex.GetType().Name}>";
            }
        }

        internal static bool TryBool(Func<bool> read)
        {
            try
            {
                return read();
            }
            catch
            {
                return false;
            }
        }

        internal static string DescribePlayer(GroupPlayer? player)
        {
            if (player == null)
            {
                return "<null>";
            }

            return $"{player.AccountId}/{player.Id}(L={player.IsLeader},R={player.IsReady},{player.Info?.Nickname ?? "?"})";
        }

        internal static string DescribeController(IMatchmakerController? controller, string? accountId = null)
        {
            if (controller == null)
            {
                return "controller=<null>";
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("controller=").Append(Try(() => controller.GetHashCode().ToString("X8")));
            sb.Append(" groupPlayers=").Append(Try(() =>
            {
                var players = controller.GroupPlayers;
                if (players == null)
                {
                    return "<null>";
                }

                int count = players.Count;
                List<string> parts = new List<string>();
                for (int i = 0; i < count && i < 10; i++)
                {
                    parts.Add(DescribePlayer(players[i]));
                }

                return $"{count}[{string.Join(" ", parts)}]";
            }));
            sb.Append(" sentInvites=").Append(Try(() =>
            {
                var invites = controller.SentInvites;
                if (invites == null)
                {
                    return "<null>";
                }

                int count = invites.Count;
                List<string> parts = new List<string>();
                for (int i = 0; i < count && i < 10; i++)
                {
                    GroupInvite invite = invites[i];
                    if (invite == null)
                    {
                        parts.Add("<null>");
                        continue;
                    }

                    string to = invite.To ?? string.Empty;
                    bool invited = TryBool(() => controller.IsInvitedByMe(to));
                    parts.Add($"id={invite.Id} requestId={invite.RequestId} from={invite.From} to={to} members={invite.Members?.Length ?? 0} isInvitedByMe(to)={invited}");
                }

                return $"{count}[{string.Join(" ; ", parts)}]";
            }));
            sb.Append(" groupIsFull=").Append(Try(() => controller.GroupIsFull.ToString()));
            sb.Append(" maxGroupPlayers=").Append(Try(() => controller.MaxGroupPlayersCount.ToString()));
            sb.Append(" groupId=").Append(Try(() => controller.GroupId ?? "<null>"));
            sb.Append(" isOwner=").Append(Try(() => controller.IsOwner.ToString()));
            sb.Append(" myAid=").Append(Try(() => controller.CurrentProfileAid ?? "<null>"));
            sb.Append(" isLocalGame=").Append(Try(() => controller.IsLocalGame.ToString()));
            if (!string.IsNullOrEmpty(accountId))
            {
                string aid = accountId!;
                sb.Append(" isInvitedByMe(").Append(aid).Append(")=").Append(Try(() => controller.IsInvitedByMe(aid).ToString()));
                sb.Append(" isInGroup(").Append(aid).Append(")=").Append(Try(() => controller.IsInGroup(aid).ToString()));
            }

            return sb.ToString();
        }

        internal static string DescribeNotification(Notification? notification)
        {
            if (notification == null)
            {
                return "notification=<null>";
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("type=").Append(Try(() => notification.Type.ToString()));
            sb.Append(" description=").Append(Try(() => notification.Description ?? "<null>"));
            sb.Append(" show=").Append(Try(() => notification.ShowNotification.ToString()));
            try
            {
                switch (notification)
                {
                    case NotificationInviteAccept accept:
                        sb.Append($" | InviteAccept AccountId={accept.AccountId} PlayerId={accept.PlayerId} IsReady={accept.IsReady} Info.Nickname={Try(() => accept.Info?.Nickname ?? "<null>")} Info.Level={Try(() => accept.Info?.Level.ToString() ?? "<null>")} hasVisual={Try(() => (accept.PlayerVisualRepresentation != null).ToString())}");
                        break;
                    case NotificationInviteReceived received:
                        sb.Append($" | InviteReceived RequestId={received.RequestId} Aid={received.Aid} Members=").Append(Try(() =>
                        {
                            var members = received.Members;
                            if (members == null)
                            {
                                return "<null>";
                            }

                            List<string> parts = new List<string>();
                            for (int i = 0; i < members.Length && i < 10; i++)
                            {
                                parts.Add(DescribePlayer(members[i]));
                            }

                            return $"{members.Length}[{string.Join(" ", parts)}]";
                        }));
                        break;
                    case NotificationInviteDecline decline:
                        sb.Append($" | InviteDecline PlayerAid={decline.PlayerAid} Name={decline.Name}");
                        break;
                    case NotificationInviteCanceled canceled:
                        sb.Append($" | InviteCanceled PlayerAid={canceled.PlayerAid} Nickname={canceled.Nickname}");
                        break;
                    case NotificationInviteExpired expired:
                        sb.Append($" | InviteExpired PlayerAid={expired.PlayerAid} Nickname={expired.Nickname}");
                        break;
                    case NotificationGroupLeft left:
                        sb.Append($" | GroupLeft PlayerAid={left.PlayerAid} Name={left.Name}");
                        break;
                    case NotificationLeaderChanged leader:
                        sb.Append($" | LeaderChanged OwnerAid={leader.OwnerAid}");
                        break;
                    case NotificationGroupMatchRaidReady ready:
                        sb.Append(" | GroupMatchRaidReady GroupPlayer=").Append(Try(() => DescribePlayer(ready.GroupPlayer)));
                        break;
                    case NotificationGroupMatchRaidNotReady notReady:
                        sb.Append($" | GroupMatchRaidNotReady PlayerAid={notReady.PlayerAid}");
                        break;
                }
            }
            catch (Exception ex)
            {
                sb.Append($" | <field dump failed:{ex.GetType().Name}>");
            }

            return sb.ToString();
        }

        internal static bool IsInviteRelated(Notification? notification)
        {
            if (notification == null)
            {
                return false;
            }

            string name;
            try
            {
                name = notification.GetType().Name;
            }
            catch
            {
                return false;
            }

            return name.IndexOf("Invite", StringComparison.Ordinal) >= 0
                || name.IndexOf("Group", StringComparison.Ordinal) >= 0
                || name.IndexOf("Leader", StringComparison.Ordinal) >= 0;
        }
    }

    // [InviteDiag] observes every notification that reaches MatchmakerPlayersController and logs the
    // group/invite ones (plus any notification that changes SentInvites / GroupPlayers) before and
    // after the native handler. The original method always runs; nothing is modified.
    internal sealed class InviteNotificationDiagPatch : ModulePatch
    {
        internal sealed class NotificationState
        {
            public bool Related;
            public string BeforeCounts = string.Empty;
        }

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(MatchmakerPlayersController), nameof(MatchmakerPlayersController.NotificationReceivedHandler));
        }

        [PatchPrefix]
        private static void PatchPrefix(MatchmakerPlayersController __instance, Notification __0, ref NotificationState __state)
        {
            NotificationState state = new NotificationState();
            __state = state;
            try
            {
                IMatchmakerController controller = __instance;
                state.Related = InviteDiag.IsInviteRelated(__0);
                state.BeforeCounts = $"groupPlayers={InviteDiag.Try(() => (controller?.GroupPlayers?.Count ?? -1).ToString())} sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())}";
                if (!state.Related)
                {
                    return;
                }

                InviteDiag.Log($"[notify] BEFORE handler: {InviteDiag.DescribeNotification(__0)} | before: {state.BeforeCounts} | {InviteDiag.DescribeController(controller)}");
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("notify-prefix", ex);
            }
        }

        [PatchPostfix]
        private static void PatchPostfix(MatchmakerPlayersController __instance, Notification __0, NotificationState __state, bool __runOriginal)
        {
            try
            {
                if (__state != null)
                {
                    IMatchmakerController controller = __instance;
                    string afterCounts = $"groupPlayers={InviteDiag.Try(() => (controller?.GroupPlayers?.Count ?? -1).ToString())} sentInvites={InviteDiag.Try(() => (controller?.SentInvites?.Count ?? -1).ToString())}";
                    if (__state.Related || !string.Equals(afterCounts, __state.BeforeCounts, StringComparison.Ordinal))
                    {
                        InviteDiag.Log($"[notify] AFTER handler: {InviteDiag.DescribeNotification(__0)} | before: {__state.BeforeCounts} | after: {afterCounts} | {InviteDiag.DescribeController(controller)}");
                    }
                }
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("notify-postfix", ex);
            }

            // [InviteDiag] fix: an accepted group invite makes the native handler rebuild the friend list
            // while the invite window is open; the rebuilt rows then ignore right-clicks until the window
            // is closed and reopened. Re-running Show() with the remembered arguments does the same rebuild.
            try
            {
                if (__runOriginal && __0 is NotificationInviteAccept)
                {
                    FriendListInvitePlayerPanelPatch.RefreshOpenInvitePanel("invite-accept");
                }
            }
            catch (Exception ex)
            {
                InviteDiag.LogFailure("refresh-notify", ex);
            }
        }
    }
}
