using System;
using System.Reflection;
using EFT.Communications;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace pitTeam.Patches
{
    // An accepted group invite makes the native NotificationReceivedHandler rebuild the friend list
    // while the invite window is open; the rebuilt rows then ignore right-clicks until the window is
    // closed and reopened. Re-running Show() with the remembered arguments does the same rebuild
    // (same effect as closing and reopening the dialog). Active in Debug and Release builds.
    internal sealed class InviteAcceptedRefreshPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(MatchmakerPlayersController), nameof(MatchmakerPlayersController.NotificationReceivedHandler));
        }

        [PatchPostfix]
        private static void PatchPostfix(Notification __0, bool __runOriginal)
        {
            try
            {
                if (__runOriginal && __0 is NotificationInviteAccept)
                {
                    FriendListInvitePlayerPanelPatch.RefreshOpenInvitePanel();
                }
            }
            catch
            {
                // Never disturb the native notification handler.
            }
        }
    }
}