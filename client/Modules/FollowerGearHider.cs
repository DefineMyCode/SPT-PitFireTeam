using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using pitTeam.Components;
using UnityEngine;

namespace pitTeam.Modules
{
    /// <summary>
    /// Visually hides the headwear, armor vest, tactical rig and backpack worn by squad followers.
    /// Mirrors the approach used by the external GearToggle mod for the local player:
    /// collect the slot renderers (SlotView.Renderers, Dress renderers and the SlotView.Model
    /// subtree) and toggle Renderer.forceRenderingOff, rescanning periodically so LOD or gear
    /// refreshes cannot re-enable them. Weapons are never touched, and nothing here changes
    /// inventory items, stats or saves.
    /// </summary>
    internal static class FollowerGearHider
    {
        private const string LogPrefix = "[HideGear]";
        private const float ScanInterval = 0.12f;
        private const float ErrorLogInterval = 5f;

        private static readonly EquipmentSlot[] HiddenSlots =
        {
            EquipmentSlot.Headwear,
            EquipmentSlot.ArmorVest,
            EquipmentSlot.TacticalVest,
            EquipmentSlot.Backpack
        };

        private static readonly HashSet<Renderer> _owned = new HashSet<Renderer>();
        private static readonly HashSet<Renderer> _wanted = new HashSet<Renderer>();
        private static readonly List<Renderer> _expired = new List<Renderer>();

        private static float _lastScanTime = -999f;
        private static float _lastErrorLogTime = -999f;
        private static int _lastHiddenCount = -1;
        private static int _lastHiredFollowers = -1;
        private static int _lastRecruitedFollowers = -1;

        internal static void RequestImmediateScan()
        {
            _lastScanTime = -999f;
        }

        internal static void Tick()
        {
            bool hideHired = pitFireTeam.hideHiredGear != null && pitFireTeam.hideHiredGear.Value;
            bool hideRecruited = pitFireTeam.hideRecruitedGear != null && pitFireTeam.hideRecruitedGear.Value;

            if (!hideHired && !hideRecruited)
            {
                if (_owned.Count > 0)
                {
                    RestoreAll("settings disabled");
                }
                return;
            }

            if (BossPlayers.Instance == null)
            {
                if (_owned.Count > 0)
                {
                    RestoreAll("left raid");
                }
                return;
            }

            float now = Time.unscaledTime;
            if (now - _lastScanTime < ScanInterval)
            {
                return;
            }
            _lastScanTime = now;

            _wanted.Clear();

            int hiredFollowers = 0;
            int recruitedFollowers = 0;
            List<BotFollowerPlayer> followers = BossPlayers.GetFollowers();
            if (followers != null)
            {
                for (int i = 0; i < followers.Count; i++)
                {
                    BotFollowerPlayer follower = followers[i];
                    if (ReferenceEquals(follower, null))
                    {
                        continue;
                    }

                    bool isHired = follower.IsSquadMate;
                    if (isHired ? !hideHired : !hideRecruited)
                    {
                        continue;
                    }

                    if (!CollectFollower(follower, isHired))
                    {
                        continue;
                    }

                    if (isHired) hiredFollowers++;
                    else recruitedFollowers++;
                }
            }

            Apply();

            if (_owned.Count != _lastHiddenCount ||
                hiredFollowers != _lastHiredFollowers ||
                recruitedFollowers != _lastRecruitedFollowers)
            {
                _lastHiddenCount = _owned.Count;
                _lastHiredFollowers = hiredFollowers;
                _lastRecruitedFollowers = recruitedFollowers;
                pitFireTeam.Log.LogInfo(
                    $"{LogPrefix} hiddenRenderers={_owned.Count} hiredFollowers={hiredFollowers} recruitedFollowers={recruitedFollowers}");
            }
        }

        /// <summary>
        /// Restores every renderer this module has hidden. Safe to call at any time.
        /// </summary>
        internal static void RestoreAll(string reason)
        {
            _wanted.Clear();
            Apply();
            if (_lastHiddenCount != 0 || _lastHiredFollowers != 0 || _lastRecruitedFollowers != 0)
            {
                _lastHiddenCount = 0;
                _lastHiredFollowers = 0;
                _lastRecruitedFollowers = 0;
                pitFireTeam.Log.LogInfo($"{LogPrefix} restored all hidden follower gear ({reason}).");
            }
        }

        private static bool CollectFollower(BotFollowerPlayer follower, bool isHired)
        {
            string profileId = null;
            try
            {
                BotOwner bot = follower.GetBot();
                if (bot == null || bot.IsDead)
                {
                    return false;
                }
                profileId = bot.ProfileId;

                Player player = bot.GetPlayer;
                if (player == null)
                {
                    return false;
                }

                PlayerBody body = player.PlayerBody;
                if (body == null)
                {
                    return false;
                }

                CollectBody(body);
                return true;
            }
            catch (Exception ex)
            {
                float now = Time.unscaledTime;
                if (now - _lastErrorLogTime >= ErrorLogInterval)
                {
                    _lastErrorLogTime = now;
                    pitFireTeam.Log.LogWarning(
                        $"{LogPrefix} failed to scan follower gear (profile={profileId ?? "?"}, hired={isHired}): {ex.GetType().Name}: {ex.Message}");
                }
                return false;
            }
        }

        private static void CollectBody(PlayerBody body)
        {
            var views = body.SlotViews;
            if (views == null)
            {
                return;
            }

            for (int i = 0; i < HiddenSlots.Length; i++)
            {
                EquipmentSlot slot = HiddenSlots[i];
                if (!views.ContainsKey(slot))
                {
                    continue;
                }

                var view = views.GetByKey(slot);
                if (view == null)
                {
                    continue;
                }

                GameObject model = view.Model;
                if (model != null)
                {
                    Renderer[] modelRenderers = model.GetComponentsInChildren<Renderer>(true);
                    if (modelRenderers != null)
                    {
                        for (int j = 0; j < modelRenderers.Length; j++)
                        {
                            Include(modelRenderers[j]);
                        }
                    }
                }

                var renderers = view.Renderers;
                if (renderers != null)
                {
                    for (int j = 0; j < renderers.Length; j++)
                    {
                        Include(renderers[j]);
                    }
                }

                var dresses = view.Dresses;
                if (dresses != null)
                {
                    for (int j = 0; j < dresses.Length; j++)
                    {
                        var dress = dresses[j];
                        if (dress == null)
                        {
                            continue;
                        }

                        var dressRenderers = dress.Renderers;
                        if (dressRenderers == null)
                        {
                            continue;
                        }

                        for (int k = 0; k < dressRenderers.Length; k++)
                        {
                            Include(dressRenderers[k]);
                        }
                    }
                }
            }
        }

        private static void Include(Renderer renderer)
        {
            if (renderer == null)
            {
                return;
            }
            _wanted.Add(renderer);
        }

        private static void Apply()
        {
            _expired.Clear();
            foreach (Renderer renderer in _owned)
            {
                bool alive = renderer != null;
                if (alive && _wanted.Contains(renderer))
                {
                    continue;
                }

                _expired.Add(renderer);
                if (alive && renderer.forceRenderingOff)
                {
                    renderer.forceRenderingOff = false;
                }
            }

            for (int i = 0; i < _expired.Count; i++)
            {
                _owned.Remove(_expired[i]);
            }
            _expired.Clear();

            foreach (Renderer renderer in _wanted)
            {
                if (renderer == null || renderer.forceRenderingOff)
                {
                    continue;
                }

                renderer.forceRenderingOff = true;
                _owned.Add(renderer);
            }

            _wanted.Clear();
        }
    }
}
