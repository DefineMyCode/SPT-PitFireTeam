using System;
using System.Collections.Generic;
using EFT;
using pitTeam.Modules;
using UnityEngine;

namespace pitTeam.Utils
{
    /// <summary>
    /// Brings the impostor mover of a follower online.
    ///
    /// EFT 5.0 moves bots through BotMoverImpostor and only an active impostor
    /// (BotMoverImpostor._isWorks) applies the motion the simulation produced. A
    /// follower the mod creates by hand never gets that call from the game, so the
    /// follow action keeps asking for a move the mover never carries out.
    ///
    /// Activation belongs to the mover instance, not to the profile: a raid transit
    /// builds new actors and new movers for the same follower profiles, so every
    /// mover has to be activated again, not only the first one seen in the process.
    /// Activate() also takes effect asynchronously (the flag can still be false
    /// right after the call), so an attempt that did not take is retried later.
    /// </summary>
    internal static class FollowerMoverActivation
    {
        private const float RetryDelaySeconds = 10f;

        private static readonly Dictionary<string, Attempt> Attempts =
            new Dictionary<string, Attempt>(StringComparer.Ordinal);

        private struct Attempt
        {
            internal IntPtr Mover;
            internal float NextAttemptAt;
        }

        /// <summary>Forgets every attempt; called when a raid stops or transits.</summary>
        internal static void ResetRaid()
        {
            Attempts.Clear();
        }

        /// <summary>
        /// Activates the impostor mover of an active follower once per mover instance
        /// and retries when the mover still did not come online after the call.
        /// </summary>
        internal static bool Ensure(BotOwner bot)
        {
            try
            {
                if (bot == null || bot.BotState != EBotState.Active) return false;
                if (!BossPlayers.IsFollower(bot)) return false;
                var impostor = bot.Mover as BotMoverImpostor;
                if (impostor == null) return false;
                if (impostor._isWorks) return true;

                string id = bot.ProfileId ?? bot.Id.ToString();
                IntPtr pointer = impostor.Pointer;
                float now = Time.time;
                if (Attempts.TryGetValue(id, out Attempt attempt) &&
                    attempt.Mover == pointer && now < attempt.NextAttemptAt)
                {
                    return false;
                }
                Attempts[id] = new Attempt { Mover = pointer, NextAttemptAt = now + RetryDelaySeconds };

                bool before = impostor._isWorks;
                impostor.Activate();
                pitTeam.Modules.Logger.LogInfo(
                    $"[MoverActivate] bot={bot.Profile?.Nickname ?? id} " +
                    $"before={before} after={impostor._isWorks} " +
                    $"blocked={impostor.Blocked} hasPath={impostor.HasPathAndNoComplete}");
                return impostor._isWorks;
            }
            catch (Exception ex)
            {
                pitTeam.Modules.Logger.LogError("[MoverActivate] activate failed: " + ex.Message);
                return false;
            }
        }
    }
}
