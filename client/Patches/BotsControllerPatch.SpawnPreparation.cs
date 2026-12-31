using System;
using System.Text.Json;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EFT;
using Comfort.Common;
using pitTeam.Components;
using pitTeam.Modules;
using pitTeam.Utils;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;
using NativeStopwatch = Il2CppSystem.Diagnostics.Stopwatch;

namespace pitTeam.Patches
{
    internal partial class BotsControllerPatch
    {
        private static async Task<Dictionary<string, BotDetails>> LoadSavedSpawnSettings(IEnumerable<string> accounts, Func<bool> valid)
        {
            var required = accounts.Distinct(StringComparer.Ordinal).ToArray();
            Exception failure = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!valid()) throw new OperationCanceledException("Raid ended during follower preflight");
                try
                {
                    string json = await Task.Run(() => RequestHandler.GetJson("/client/game/bot/followerdetails"));
                    if (!valid()) throw new OperationCanceledException("Raid ended during follower preflight");
                    var rows = FollowerSpawnMetadata.Read(json, required, requireSettings: true);
                    GameplayModeAddons.ConfirmSpawnSelection(json);
                    return rows.ToDictionary(pair => pair.Key, pair => pair.Value.Deserialize<BotDetails>(GameJson.Options)
                        ?? throw new InvalidOperationException("Follower settings deserialization failed"), StringComparer.Ordinal);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failure = ex;
                    Modules.Logger.LogInfo($"[FollowerSpawn] Metadata attempt {attempt + 1}/3 failed: {ex.Message}");
                    if (attempt < 2) await Task.Delay(250);
                }
            }
            throw new InvalidOperationException("Saved follower settings could not be validated", failure);
        }

        /// <summary>
        /// Dumps the requested spawn position next to the position the follower actually
        /// ended up at. Release builds strip the mod's info logging, so without this there is
        /// no way to tell "the game ignored the requested position" from "the position was
        /// applied but the follower never became active".
        /// </summary>
        private static void LogFollowerSpawnState(BotOwner bot, Profile profile, PositionNote requested)
        {
            try
            {
                Vector3 actual = bot?.GetPlayer?.Transform?.position ?? Vector3.zero;
                BaseBrain brain = bot?.Brain?.BaseBrain;
                pitTeam.Modules.Logger.LogInfo(
                    $"[FollowerSpawn] profile={profile?.ProfileId}, nickname={profile?.Nickname}, " +
                    $"role={profile?.Info?.Settings?.Role}, side={bot?.Side}, state={bot?.BotState}, " +
                    $"requested={requested?.position}, corePoint={requested?.CorePointId}, actual={actual}, " +
                    $"brain={brain?.ShortName()}, layer={brain?.CurLayerInfo?.Name() ?? "<null>"}, " +
                    $"node={bot?.Brain?.Agent?.GetActiveNodeName() ?? "<null>"}");
            }
            catch (Exception ex)
            {
                pitFireTeam.Log.LogWarning("[FollowerSpawn] diagnostics failed: " + ex.Message);
            }
        }

        /// <summary>Max distance between the requested spawn spot and the actual one before the follower is moved.</summary>
        private const float SpawnPositionTolerance = 5f;

        /// <summary>How close the follower has to stay to the chosen teleport spot for the fix to count.</summary>
        private const float SpawnPositionFixVerifyDistance = 1.5f;

        private const int SpawnPositionFixAttempts = 3;

        /// <summary>Time between a teleport and the position check, and between two attempts.</summary>
        private const int SpawnPositionFixSettleMs = 200;

        /// <summary>Search radius around the leader for the fallback navmesh point.</summary>
        private const float SpawnPositionFixSearchRadius = 15f;

        /// <summary>Allowed height difference between the leader and the fallback navmesh point.</summary>
        private const float SpawnPositionFixHeightTolerance = 4f;

        /// <summary>
        /// Native BotCreatorClient.ActivateBot does not always honour the requested spawn
        /// position: after a raid transit to Lighthouse it dropped every follower on the zone's
        /// default spawn point 150-170 m away from the leader. Nothing in the native flow moves
        /// them back, so the follower is checked once it is registered and, when it ended up
        /// far from the requested spot, teleported to a free navmesh point near the leader.
        /// The mover stop and teleport grace are the same ones the stranded-follower recovery
        /// uses. Best effort only: the result is logged and the spawn continues either way.
        /// </summary>
        private static async Task EnsureFollowerSpawnPosition(BotOwner bot, BotFollowerPlayer follower,
            pitAIBossPlayer leader, PositionNote requested, Func<bool> stillValid)
        {
            if (bot == null || leader?.realPlayer == null || requested == null) return;
            try
            {
                Vector3 wanted = requested.position;
                string name = bot.Profile?.Nickname ?? bot.ProfileId;
                float wantedDist = Vector3.Distance(bot.Position, wanted);
                pitTeam.Modules.Logger.LogInfo(
                    $"[FollowerSpawn] placement check: bot={name}, requested={wanted}, actual={bot.Position}, dist={wantedDist:F1}");
                if (wantedDist <= SpawnPositionTolerance) return;

                // Let the freshly activated actor run one frame before it is judged or moved.
                await Task.Yield();
                for (int attempt = 1; attempt <= SpawnPositionFixAttempts; attempt++)
                {
                    if (!stillValid() || bot.BotState == EBotState.Disposed || bot.IsDead) return;
                    Vector3 actual = bot.Position;
                    Vector3 leaderPosition = leader.realPlayer.Transform.position;
                    float leaderDist = Vector3.Distance(actual, leaderPosition);
                    if (leaderDist <= SpawnPositionTolerance)
                    {
                        pitTeam.Modules.Logger.LogInfo(
                            $"[FollowerSpawnFix] bot={name} already near leader: actual={actual}, leader={leaderPosition}, " +
                            $"dist={leaderDist:F1}, attempt={attempt}");
                        return;
                    }

                    var reserved = new List<Vector3> { leaderPosition };
                    int index = 0;
                    foreach (BotFollowerPlayer other in BossPlayers.GetFollowersByBoss(leader.realPlayer.ProfileId))
                    {
                        BotOwner otherBot = other?.GetBot();
                        if (otherBot == null || ReferenceEquals(otherBot, bot)) continue;
                        reserved.Add(otherBot.Position);
                        index++;
                    }

                    // Same tolerated tiers as the stranded-follower recovery, then one last
                    // fallback that only needs a walkable navmesh point on the leader's level:
                    // transit landing spots are often not covered by the navmesh at all.
                    float[][] tiers =
                    {
                        new[] { 0.65f, 0.65f, 5.05f, 1.4f },
                        new[] { 1.5f, 1.5f, 6.45f, 2.0f },
                        new[] { 2.5f, 2.5f, 9.25f, 3.0f },
                    };
                    Vector3 target = default;
                    int usedTier = -1;
                    float sampledOffset = 0f;
                    for (int tier = 0; tier < tiers.Length; tier++)
                    {
                        float[] t = tiers[tier];
                        if (pitFireTeam.TryFindTeleportSpot(leaderPosition, reserved, index, out target,
                            t[0], t[1], t[2], t[3], out sampledOffset))
                        {
                            usedTier = tier;
                            break;
                        }
                    }
                    if (usedTier < 0 &&
                        pitFireTeam.TryFindNearbyNavMeshSpot(leaderPosition, reserved, index,
                            SpawnPositionFixSearchRadius, SpawnPositionFixHeightTolerance, out target, out sampledOffset))
                    {
                        usedTier = tiers.Length;
                    }

                    if (usedTier < 0)
                    {
                        pitFireTeam.Log.LogWarning(
                            $"[FollowerSpawnFix] No free navmesh spot near leader for {name}: attempt={attempt}/{SpawnPositionFixAttempts}, " +
                            $"actual={actual}, leader={leaderPosition}, distToLeader={leaderDist:F1}, " +
                            $"distToRequested={Vector3.Distance(actual, wanted):F1}");
                        await Task.Delay(SpawnPositionFixSettleMs);
                        continue;
                    }

                    Vector3 before = actual;
                    follower?.BeginTeleportGrace(target);
                    bot.Mover?.Stop();
                    bot.GetPlayer?.Teleport(target);
                    // Keep the voxel binding in step with the new position.
                    FollowerNavMeshBinding.Ensure(bot);
                    FollowerMoverActivation.Ensure(bot);
                    await Task.Delay(SpawnPositionFixSettleMs);
                    if (!stillValid() || bot.BotState == EBotState.Disposed) return;

                    Vector3 settled = bot.Position;
                    float offsetToTarget = Vector3.Distance(settled, target);
                    float settledLeaderDist = Vector3.Distance(settled, leader.realPlayer.Transform.position);
                    bool fixedNow = offsetToTarget <= SpawnPositionFixVerifyDistance;
                    pitTeam.Modules.Logger.LogInfo(
                        $"[FollowerSpawnFix] attempt={attempt}/{SpawnPositionFixAttempts} bot={name}, tier={usedTier}, " +
                        $"sampledRadius={sampledOffset:F2}, from={before}, target={target}, actual={settled}, " +
                        $"offsetToTarget={offsetToTarget:F2}, distToLeader={settledLeaderDist:F1}, fixed={fixedNow}");
                    if (fixedNow) return;
                }

                pitFireTeam.Log.LogWarning(
                    $"[FollowerSpawnFix] Gave up for {name} after {SpawnPositionFixAttempts} attempts: actual={bot.Position}, " +
                    $"requested={wanted}, dist={Vector3.Distance(bot.Position, wanted):F1}; the regular stuck recovery still applies.");
            }
            catch (Exception ex)
            {
                pitFireTeam.Log.LogWarning("[FollowerSpawnFix] placement check failed: " + ex.Message);
            }
        }
        /// <summary>
        /// Gives a manually created follower its personal navmesh voxel data.
        ///
        /// EFT 5.0 hands the voxel cache to bots through
        /// BotOwner.PreActivate(..., AICoversData, ...). A follower the mod creates on its own
        /// never receives that data, so the personal voxel cache stays empty and every
        /// movement attempt throws "NullReferenceException ... BotVoxelesPersonalData.GetVoxelSafe"
        /// inside BotMover.NavMeshLinker - the follower cannot take a step and the client
        /// spams the exception every frame.
        /// </summary>
        private static void EnsureFollowerNavMeshData(BotOwner bot, BotsController controller)
        {
            if (bot == null) return;

            try
            {
                AICoversData covers = controller?.CoversData;
                if (covers == null)
                {
                    pitFireTeam.Log.LogWarning($"[FollowerSpawn] No covers data available for {bot.ProfileId}.");
                    return;
                }

                if (bot.VoxelesPersonalData == null)
                {
                    bot.VoxelesPersonalData = new BotVoxelesPersonalData(bot);
                }

                bot.VoxelesPersonalData.Activate(covers);
                // The voxel cache only holds the map data; the voxel the bot currently
                // stands in is a separate reference the game refreshes when a bot walks
                // into a new voxel. A follower the mod created never does that, so the
                // mover would dereference a null voxel while placing it on the navmesh.
                FollowerNavMeshBinding.Ensure(bot);
                pitTeam.Modules.Logger.LogInfo($"[FollowerSpawn] Navmesh data activated for {bot.ProfileId}.");
            }
            catch (Exception ex)
            {
                pitFireTeam.Log.LogWarning($"[FollowerSpawn] Navmesh data init failed for {bot?.ProfileId}: {ex.Message}");
            }
        }

        private static bool IsRegisteredSpawn(BotOwner bot, pitAIBossPlayer leader, BotFollowerPlayer follower) =>
            bot != null && bot.BotState == EBotState.Active && !bot.IsDead && bot.GetPlayer?.HealthController?.IsAlive == true &&
            follower != null && ReferenceEquals(BossPlayers.Instance?.GetFollower(bot), follower) &&
            ReferenceEquals(BossPlayers.ResolveBoss(bot.BotFollower?.BossToFollow), leader);

        private static bool IsSpawnReady(BotOwner bot, pitAIBossPlayer leader, BotFollowerPlayer follower, string expectedRole) =>
            IsRegisteredSpawn(bot, leader, follower) &&
            string.Equals(bot.Profile?.Info?.Settings?.Role.ToString(), expectedRole, StringComparison.OrdinalIgnoreCase) &&
            GameplayModeAddons.IsSpawnCombatReady(bot.ProfileId, expectedRole);

        private static void RestoreSpawnHealth(BotOwner bot)
        {
            if (FollowerTransitStateCache.IsTransitSpawnProfile(bot.ProfileId))
            {
                Modules.Logger.LogInfo($"[Transit] Preserved carried health for '{bot.Profile?.Nickname ?? bot.ProfileId}'.");
                return;
            }

            if (!FollowerRaidHealthRetention.Begin(bot)) bot.GetPlayer.ActiveHealthController.RestoreFullHealth();
        }

        private static void ActivatePitFireTeamBot(BotSpawner spawner, BotOwner bot, BotCreationData data,
            Action<BotOwner> callback, bool nativeGroup, NativeStopwatch spawnWatch)
        {
            // These spawns have no wave trigger. Older More Bots API hunt listeners
            // read the trigger ID during OnBotCreated and expect a string.
            if (data.SpawnParams is { } spawnParams) spawnParams.Id_spawn ??= string.Empty;
            spawner.ActivateBotCallback(bot, data, callback, nativeGroup, spawnWatch);
        }

        private static async Task SpawnSavedFollower(BotsController controller, BotCreatorClient creator, BotCreationData data,
            Profile profile, PositionNote position, BotZone zone, pitAIBossPlayer leader, EPlayerSide side, bool nativeGroup,
            Func<BotOwner, BotZone, BotsGroup> getGroup, Func<BotOwner, BotFollowerPlayer> attach,
            CancellationToken cancellationToken = default)
        {
            var spawner = controller.BotSpawner;
            if (creator == null || spawner == null)
            {
                ReportSpawnFailure(profile.Nickname, new InvalidOperationException("Native follower bot creator is unavailable"), leader);
                return;
            }
            var world = Singleton<GameWorld>.Instance;
            var game = creator._game;
            string profileId = profile.ProfileId;
            string expectedRole = profile.Info?.Settings?.Role.ToString();
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var nativeCancellation = new Il2CppSystem.Threading.CancellationTokenSource();
            using var cancelNative = cancellation.Token.Register(() =>
            {
                using var attachment = MainThread.AttachToIl2Cpp();
                nativeCancellation.Cancel();
            });
            var registration = new TaskCompletionSource<BotFollowerPlayer>(TaskCreationOptions.RunContinuationsAsynchronously);
            BotOwner bot = null;
            string watcherId = null;
            Task creation = null;
            bool pendingCount = false;
            bool nativeTracked = false;
            bool awaitingStartupActivation = false;
            bool SameRaid() => Controller?.Pointer == controller.Pointer && Singleton<GameWorld>.Instantiated &&
                Singleton<GameWorld>.Instance?.Pointer == world?.Pointer &&
                ReferenceEquals(BossPlayers.GetBoss(leader.realPlayer.ProfileId), leader);
            bool RaidValid() => SameRaid() && !cancellation.IsCancellationRequested && !data.SpawnStopped &&
                leader.realPlayer.HealthController?.IsAlive == true &&
                game.Status != GameStatus.Stopped && game.Status != GameStatus.Stopping && game.Status != GameStatus.SoftStopping;
            bool Started() => game.Status == GameStatus.Started;
            bool ActorValid() => RaidValid() && bot != null && bot.BotState != EBotState.Disposed &&
                !bot.IsDead && bot.GetPlayer?.HealthController?.IsAlive == true &&
                (spawner._bots.BotOwners.Contains(bot) || spawner._bots._botsToAdd.Contains(bot));

            void ObserveState(EBotState state)
            {
                // EFT 5.0 parks a manually created follower in PreActive: CreateBot
                // pre-activates it and the spawner's activation pass never reaches it.
                // PreActive is still the state that needs the manual activation below, so
                // it must not clear the flag.
                if (state != EBotState.NonActive && state != EBotState.PreActive) awaitingStartupActivation = false;
                if (state == EBotState.ActiveFail)
                    registration.TrySetException(new InvalidOperationException("Native follower activation failed"));
            }

            void Register(BotOwner active)
            {
                if (active == null || bot?.Pointer != active.Pointer || registration.Task.IsCompleted) return;
                BotOwnerManualUpdatePatch.BotOwnerUpdate.Remove(watcherId);
                try
                {
                    if (!ActorValid()) throw new OperationCanceledException("Follower disappeared before registration");
                    var follower = attach(active) ?? throw new InvalidOperationException("Follower initialization returned no registered follower");
                    registration.TrySetResult(follower);
                }
                catch (Exception ex) { registration.TrySetException(ex); }
            }

            // This is a diagnostic interval. It never ends a native spawn.
            Action PendingLog(string stage)
            {
                var elapsed = new Stopwatch();
                bool logged = false;
                return () =>
                {
                    if (logged || !Started()) return;
                    if (!elapsed.IsRunning) elapsed.Start();
                    if (elapsed.Elapsed < TimeSpan.FromSeconds(8)) return;
                    logged = true;
                    try
                    {
                        pitFireTeam.Log.LogWarning($"[FollowerSpawn] Still waiting for {stage}: profile={profileId}, role={expectedRole}, " +
                            $"state={bot?.BotState}, weaponReady={bot?.WeaponManager?.IsReady}, game={game.Status}, " +
                            $"position={position.position}, zone={zone?.name}, corePoint={position.CorePointId}");
                    }
                    catch { /* A diagnostic must never abort a spawn. */ }
                };
            }

            try
            {
                // The native single-profile wrapper yields before it starts creating the actor.
                await Task.Yield();
                if (!RaidValid()) return;
                InteractableObjects.StoreEquipment(profile);
                BossPlayers.ShallBeFollower(profileId);
                spawner._inSpawnProcess++;
                pendingCount = true;
                var spawnWatch = NativeStopwatch.StartNew();
                var groupParams = new BotSpawnBossAndGroupParams(profile.Info.Settings.Role.IsBoss(), nativeGroup);
                Func<BotOwner, BotZone, BotSpawnBossAndGroupParams, BotsGroup> selectGroup =
                    (owner, botZone, _) => getGroup(owner, botZone);

                // EFT 5.0 exposes the complete create+activate flow as
                // BotCreatorClient.ActivateBot(profile, position, zone, ...). Driving
                // CreateBot and ActivationFaze by hand leaves the follower in PreActive -
                // the game defers the activation to its own spawner pass, which never sees a
                // bot that was created outside of it. Use the game's own entry point.
                Action<BotOwner> onPrepared = prepared =>
                {
                    bot = prepared;
                    if (!RaidValid()) throw new OperationCanceledException("Raid ended during native follower creation");

                    EnsureFollowerNavMeshData(prepared, controller);

                    awaitingStartupActivation = prepared.BotState == EBotState.NonActive ||
                                              prepared.BotState == EBotState.PreActive;
                    watcherId = prepared.ProfileId;
                    BotOwnerManualUpdatePatch.BotOwnerUpdate.Add(watcherId, Register);
                    prepared.OnBotStateChange += ObserveState;

                    if (prepared.Side != side) prepared.GetPlayer.Profile.Info.Side = side;
                    int countBeforeCallback = spawner._inSpawnProcess;
                    try
                    {
                        ActivatePitFireTeamBot(spawner, prepared, data, null, nativeGroup, spawnWatch);
                    }
                    finally
                    {
                        // Native normally consumes the pending count, including when a spawn has stopped.
                        pendingCount = spawner._inSpawnProcess >= countBeforeCallback;
                        nativeTracked = !pendingCount || spawner._bots._botsToAdd.Contains(prepared);
                    }
                    pitTeam.Modules.Logger.LogInfo($"[FollowerSpawn] Native creation complete: profile={watcherId}, role={expectedRole}, state={prepared.BotState}, game={game.Status}");
                    ObserveState(prepared.BotState);
                };
                creation = creator.ActivateBot(profile, position, zone, groupParams, selectGroup, onPrepared, nativeCancellation.Token).AsManaged();
                await FollowerSpawnReadiness.AwaitSignal(creation, RaidValid, () => Task.Delay(100),
                    onPending: PendingLog("native creation"));
                if (watcherId == null) throw new InvalidOperationException("Native follower creation completed without an actor callback");

                var logRegistration = PendingLog("activation and registration");
                await FollowerSpawnReadiness.AwaitSignal(registration.Task, ActorValid, () => Task.Delay(100), Started, () =>
                {
                    // Native CheckActivation only visits bots already added to the list.
                    // An actor queued immediately before that pass can miss the startup transition.
                    // EFT 5.0 leaves a manually created follower in PreActive and nobody
                    // completes it, so the bot never becomes Active and its AI never starts.
                    if (awaitingStartupActivation && Started() &&
                        (bot.BotState == EBotState.NonActive || bot.BotState == EBotState.PreActive) &&
                        spawner._bots.BotOwners.Contains(bot))
                    {
                        awaitingStartupActivation = false;
                        pitTeam.Modules.Logger.LogInfo(
                            $"[FollowerSpawn] Completing deferred activation: profile={bot.ProfileId}, " +
                            $"role={expectedRole}, state={bot.BotState}, " +
                            $"activateTime={bot.ActivateTime:F2}.");
                        try
                        {
                            // EFT 5.0 split the activation: PreActivate only parks the bot in
                            // PreActive, Activate() performs the state transition and
                            // PostActivate() does the bookkeeping afterwards. The spawner runs
                            // that sequence for the bots it created itself, so a manually
                            // created follower has to finish it here.
                            bot.Activate();
                        }
                        catch (Exception ex)
                        {
                            pitFireTeam.Log.LogWarning(
                                $"[FollowerSpawn] Deferred activation failed for {bot.ProfileId}: {ex.Message}");
                        }
                        try
                        {
                            // Start the AI. The brain exists but never runs its layers for a
                            // follower the spawner did not activate itself, which leaves the
                            // bot standing still and ignoring every gesture.
                            bot.Brain?.Activate();
                        }
                        catch (Exception ex)
                        {
                            pitFireTeam.Log.LogWarning(
                                $"[FollowerSpawn] Brain activation failed for {bot.ProfileId}: {ex.Message}");
                        }
                        try
                        {
                            bot.PostActivate();
                        }
                        catch (Exception ex)
                        {
                            pitFireTeam.Log.LogWarning(
                                $"[FollowerSpawn] Deferred post-activation failed for {bot.ProfileId}: {ex.Message}");
                        }

                        pitTeam.Modules.Logger.LogInfo(
                            $"[FollowerSpawn] Deferred activation result: profile={bot.ProfileId}, " +
                            $"state={bot.BotState}, brain={bot.Brain?.ActiveLayerName() ?? "<null>"}, " +
                            $"node={bot.Brain?.GetLastNode() ?? "<null>"}, " +
                            $"activateTime={bot.ActivateTime:F2}.");

                        // The mover is only complete once the bot is active, so the voxel
                        // binding has to be repeated here.
                        FollowerNavMeshBinding.Ensure(bot);

                        if (bot.BotState != EBotState.Active)
                        {
                            // The spawner normally flips the state itself when it activates a
                            // bot it created itself. A follower created outside of that pass
                            // keeps the PreActive flag even though the activation work ran,
                            // and every follower specific check (registration, the follow
                            // behaviour, the gesture handling) is gated on BotState == Active.
                            bot.BotState = EBotState.Active;
                            pitTeam.Modules.Logger.LogInfo(
                                $"[FollowerSpawn] Activation flag forced: profile={bot.ProfileId}, state={bot.BotState}.");
                        }
                    }

                    // A new scene builds a new mover for the same follower profile, so
                    // the mover has to be brought online for every spawn, not only the
                    // first one of the process. Activation only takes once the bot is
                    // Active, hence the call after the flag has been forced.
                    FollowerMoverActivation.Ensure(bot);
                    ObserveState(bot.BotState);
                    logRegistration();
                });
                var follower = await registration.Task;
                LogFollowerSpawnState(bot, profile, position);
                await EnsureFollowerSpawnPosition(bot, follower, leader, position, ActorValid);
                await FollowerSpawnReadiness.Wait(() => ActorValid() && IsRegisteredSpawn(bot, leader, follower),
                    () => IsSpawnReady(bot, leader, follower, expectedRole), () => Task.Delay(100));
                Modules.Logger.LogInfo($"[FollowerSpawn] Registration and combat ready: follower={bot.ProfileId}");
                TrySayFollowerReadyControlled(bot, 2000, () => ActorValid() && IsSpawnReady(bot, leader, follower, expectedRole));
            }
            catch (Exception ex)
            {
                cancellation.Cancel();
                if (creation?.IsFaulted == true) _ = creation.Exception;
                else if (creation != null && !creation.IsCompleted) creation.HandleExceptions();
                if (registration.Task.IsFaulted) _ = registration.Task.Exception;
                if (SameRaid() && bot != null && bot.BotState != EBotState.Disposed)
                {
                    spawner._bots._botsToAdd.Remove(bot);
                    // Native despawn decrements the living count unless the actor was never counted.
                    if (!nativeTracked) bot.IsDead = true;
                }
                if (SameRaid()) BossPlayers.AbortSpawnFollower(profileId, bot, leader);
                if (!(ex is OperationCanceledException))
                    ReportSpawnFailure(profile.Nickname, ex, leader);
            }
            finally
            {
                if (pendingCount) spawner._inSpawnProcess--;
                if (bot != null) bot.OnBotStateChange -= ObserveState;
                if (watcherId != null &&
                    BotOwnerManualUpdatePatch.BotOwnerUpdate.TryGetValue(watcherId, out var current) && current == Register)
                    BotOwnerManualUpdatePatch.BotOwnerUpdate.Remove(watcherId);
            }
        }

        private static void ReportSpawnFailure(string nickname, Exception error, pitAIBossPlayer leader = null)
        {
            Modules.Logger.LogError($"[FollowerSpawn] Setup failed for {nickname}: {error}");
            if (leader != null && !ReferenceEquals(BossPlayers.GetBoss(leader.realPlayer.ProfileId), leader)) return;
            if (!Singleton<GameWorld>.Instantiated || GamePlayerOwner.MyPlayer?.HealthController?.IsAlive != true) return;
            try { AddTeammateCreationFlow.ShowToast(string.Format(pitFireTeam.GetSocialUiText("FollowerSpawnFailedToast"), nickname)); }
            catch (Exception ex) { Modules.Logger.LogError($"[FollowerSpawn] Could not show setup failure: {ex}"); }
        }
    }
}
