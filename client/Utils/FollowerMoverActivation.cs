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
    /// right after the call, and it reads false again whenever the bot has no path),
    /// so _isWorks cannot tell whether an activation took. The activation is
    /// therefore retried every RetryDelaySeconds for RetryWindowSeconds after the
    /// mover was first seen in this raid, and not at all afterwards: the first call
    /// is what makes the mover work, the retries only cover a spawn that was not
    /// ready yet. Without the window an idle follower would be re-activated every
    /// RetryDelaySeconds for the whole raid.
    /// </summary>
    internal static class FollowerMoverActivation
    {
        /// <summary>How long after a mover is first seen activations may still be retried.</summary>
        private const float RetryWindowSeconds = 30f;

        /// <summary>Delay between two activation attempts for the same mover.</summary>
        private const float RetryDelaySeconds = 10f;

        private static readonly Dictionary<string, Attempt> Attempts =
            new Dictionary<string, Attempt>(StringComparer.Ordinal);

        private struct Attempt
        {
            internal IntPtr Mover;
            internal float FirstSeenAt;
            internal float NextAttemptAt;
        }

        /// <summary>Forgets every attempt; called when a raid stops or transits.</summary>
        internal static void ResetRaid()
        {
            Attempts.Clear();
        }

        /// <summary>
        /// Activates the impostor mover of an active follower. The first time a mover
        /// instance is seen the activation runs at once; further attempts follow every
        /// RetryDelaySeconds until RetryWindowSeconds after that first sighting and stop
        /// after that.
        /// </summary>
        internal static bool Ensure(BotOwner bot)
        {
            try
            {
                if (bot == null || bot.BotState != EBotState.Active) return false;
                if (!BossPlayers.IsFollower(bot)) return false;
                var impostor = bot.Mover as BotMoverImpostor;
                if (impostor == null) return false;

                string id = bot.ProfileId ?? bot.Id.ToString();
                IntPtr pointer = impostor.Pointer;
                // Time.time is the in-raid clock the other follower diagnostics use:
                // it starts at zero with every scene and stands still while the game is
                // paused, so the window opens with the first sighting of this mover in
                // this raid and is not spent on loading time.
                float now = Time.time;

                if (!Attempts.TryGetValue(id, out Attempt attempt) || attempt.Mover != pointer)
                {
                    attempt = new Attempt
                    {
                        Mover = pointer,
                        FirstSeenAt = now,
                        NextAttemptAt = now,
                    };
                }

                if (impostor._isWorks)
                {
                    Attempts[id] = attempt;
                    return true;
                }

                if (now - attempt.FirstSeenAt > RetryWindowSeconds)
                {
                    Attempts[id] = attempt;
                    return false;
                }

                if (now < attempt.NextAttemptAt)
                {
                    Attempts[id] = attempt;
                    return false;
                }

                attempt.NextAttemptAt = now + RetryDelaySeconds;
                Attempts[id] = attempt;

                bool before = impostor._isWorks;
                impostor.Activate();
                pitTeam.Modules.Logger.LogInfo(
                    $"[MoverActivate] bot={bot.Profile?.Nickname ?? id} " +
                    $"before={before} after={impostor._isWorks} " +
                    $"blocked={impostor.Blocked} hasPath={impostor.HasPathAndNoComplete} " +
                    $"seenFor={now - attempt.FirstSeenAt:F1}s");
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