using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using DarkwoodExtraction.Plugin.Presentation;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Runtime
{
    public sealed class ActiveSkillState
    {
        public string SkillId { get; set; } = string.Empty;
        internal ModKey Key { get; set; }
        public string IconSpriteName { get; set; } = string.Empty;
        public bool Unlocked { get; set; }
        public int UsesLeft { get; set; }
        public float ActiveRemaining { get; set; }
        public float CooldownRemaining { get; set; }
    }

    /// <summary>Manages the three capstone Active Essence Skills ([Z], [X], [C]) and Moth Sanctuary light healing.</summary>
    public sealed class ActiveSkillController
    {
        public const int MaxUsesPerOperation = 2;
        public const float CooldownSeconds = 20f;
        public const float AdrenalineDuration = 12f;
        public const float ThirdEyeDuration = 14f;
        public const float ThirdEyeScanRadius = 800f;
        public const float ScreamRadius = 500f;
        public const float MothLightRadius = 260f;
        private const float ScanIntervalSeconds = 0.25f;
        private const int MaxThirdEyeContacts = 8;

        private readonly ActiveSkillState _adrenaline = new ActiveSkillState
        {
            SkillId = "body_adrenaline",
            Key = ModKey.Adrenaline,
            IconSpriteName = "skill_electrifiedBody"
        };
        private readonly ActiveSkillState _thirdEye = new ActiveSkillState
        {
            SkillId = "scav_third_eye",
            Key = ModKey.ThirdEye,
            IconSpriteName = "skill_thirdEye"
        };
        private readonly ActiveSkillState _scream = new ActiveSkillState
        {
            SkillId = "combat_scream",
            Key = ModKey.Scream,
            IconSpriteName = "skill_scaryFace"
        };

        private readonly List<Character> _thirdEyeContacts = new List<Character>();
        private float _nextScanAt;
        private bool _adrenalineWasActive;
        private bool _thirdEyeWasActive;

        public ActiveSkillState Adrenaline => _adrenaline;
        public ActiveSkillState ThirdEye => _thirdEye;
        public ActiveSkillState Scream => _scream;

        public bool IsAdrenalineActive => _adrenaline.ActiveRemaining > 0f;
        public bool IsThirdEyeActive => _thirdEye.ActiveRemaining > 0f;
        public IReadOnlyList<Character> ThirdEyeContacts => _thirdEyeContacts;
        public bool HasAnyUnlocked => _adrenaline.Unlocked || _thirdEye.Unlocked || _scream.Unlocked;

        public ActiveSkillState[] All => new[] { _adrenaline, _thirdEye, _scream };

        public void ResetForOperation(CampaignProfile profile)
        {
            var mods = PluginServices.OvenPerks?.ResolveModifiers(profile) ?? HideoutPerkModifiers.Default;
            ResetSlot(_adrenaline, mods.ActiveAdrenalineUnlocked);
            ResetSlot(_thirdEye, mods.ActiveThirdEyeUnlocked);
            ResetSlot(_scream, mods.ActiveScreamUnlocked);
            _thirdEyeContacts.Clear();
            _nextScanAt = 0f;
            _adrenalineWasActive = false;
            _thirdEyeWasActive = false;
            RestoreThirdEyeFlag();
        }

        public void Cleanup()
        {
            _adrenaline.ActiveRemaining = 0f;
            _adrenaline.CooldownRemaining = 0f;
            _thirdEye.ActiveRemaining = 0f;
            _thirdEye.CooldownRemaining = 0f;
            _scream.ActiveRemaining = 0f;
            _scream.CooldownRemaining = 0f;
            _thirdEyeContacts.Clear();
            _adrenalineWasActive = false;
            _thirdEyeWasActive = false;
            RestoreThirdEyeFlag();
            try
            {
                if (Player.Instance != null && Player.Instance.alive)
                    PluginServices.Hideout?.ApplyHideoutStatsProjection();
            }
            catch (Exception)
            {
                // Teardown path.
            }
        }

        public void Tick(float deltaTime, CampaignProfile profile, bool inRaid, bool inSiege, bool lightsPowered)
        {
            var player = Player.Instance;
            if (player == null || !player.alive || player.dying)
                return;

            TickSlot(_adrenaline, deltaTime);
            TickSlot(_thirdEye, deltaTime);
            TickSlot(_scream, deltaTime);

            if (_adrenalineWasActive && !IsAdrenalineActive)
            {
                _adrenalineWasActive = false;
                try
                {
                    PluginServices.Hideout?.ApplyHideoutStatsProjection();
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogWarning("[ActiveSkills] Restoring adrenaline stats failed: " + ex.Message);
                }
            }

            if (_thirdEyeWasActive && !IsThirdEyeActive)
            {
                _thirdEyeWasActive = false;
                RestoreThirdEyeFlag();
                _thirdEyeContacts.Clear();
            }

            if (IsThirdEyeActive && Time.unscaledTime >= _nextScanAt)
            {
                _nextScanAt = Time.unscaledTime + ScanIntervalSeconds;
                ScanHostiles(player.transform.position);
            }

            var mods = PluginServices.OvenPerks?.ResolveModifiers(profile);
            if (inSiege && lightsPowered && mods != null && mods.MothLightHealingPerSecond > 0f && player.Health < player.maxHealth)
                TryMothLightHeal(player, mods.MothLightHealingPerSecond * deltaTime);

            if (!inRaid && !inSiege)
                return;
            if (Core.forbidInputs || (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive))
                return;

            if (ModKeys.Down(ModKey.Adrenaline))
                TryActivateAdrenaline(player);
            else if (ModKeys.Down(ModKey.ThirdEye))
                TryActivateThirdEye(player);
            else if (ModKeys.Down(ModKey.Scream))
                TryActivateScream(player);
        }

        private void TryActivateAdrenaline(Player player)
        {
            if (!CanActivate(_adrenaline))
                return;

            _adrenaline.UsesLeft--;
            _adrenaline.ActiveRemaining = AdrenalineDuration;
            _adrenaline.CooldownRemaining = CooldownSeconds;
            _adrenalineWasActive = true;

            player.stamina = Mathf.Min(player.maxStamina, player.stamina + 35f);
            try
            {
                PluginServices.Hideout?.ApplyHideoutStatsProjection();
                player.staminaRunDrainValue = 0f;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[ActiveSkills] Adrenaline projection failed: " + ex.Message);
            }

            SpawnFx("FX/skills/hit_adrenalin_prefab", player.transform.position);
            DarkwoodAssetBridgePlay("UI_craftItem");
            PluginServices.Coordinator?.NotifyContractToast("ADRENALINE 12s");
        }

        private void TryActivateThirdEye(Player player)
        {
            if (!CanActivate(_thirdEye))
                return;

            _thirdEye.UsesLeft--;
            _thirdEye.ActiveRemaining = ThirdEyeDuration;
            _thirdEye.CooldownRemaining = CooldownSeconds;
            _thirdEyeWasActive = true;

            player.thirdEyeFOV = Mathf.Max(player.thirdEyeFOV, 370f);
            if (player.skills != null)
                player.skills.thirdEyeActive = true;

            _nextScanAt = Time.unscaledTime + ScanIntervalSeconds;
            ScanHostiles(player.transform.position);
            DarkwoodAssetBridgePlay("UI_selectItem");
            PluginServices.Coordinator?.NotifyContractToast("THIRD EYE 14s");
        }

        private void TryActivateScream(Player player)
        {
            if (!CanActivate(_scream))
                return;

            _scream.UsesLeft--;
            _scream.CooldownRemaining = CooldownSeconds;

            var playerPos = player.transform.position;
            var feared = 0;
            try
            {
                var hits = Physics.OverlapSphere(playerPos, ScreamRadius);
                var seen = new HashSet<Character>();
                foreach (var col in hits)
                {
                    if (col == null)
                        continue;
                    var ch = col.GetComponent<Character>() ?? col.GetComponentInParent<Character>();
                    if (!IsValidHostile(ch) || !seen.Add(ch))
                        continue;
                    ch.runAway(playerPos);
                    feared++;
                }
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[ActiveSkills] Dread scream scan failed: " + ex.Message);
            }

            SpawnFx("FX/skills/scaryface_prefab", playerPos);
            DarkwoodAssetBridgePlay("player_scream");
            PluginServices.Coordinator?.NotifyContractToast(feared > 0 ? "DREAD SCREAM (" + feared + ")" : "DREAD SCREAM");
        }

        private void ScanHostiles(Vector3 origin)
        {
            _thirdEyeContacts.Clear();
            try
            {
                var hits = Physics.OverlapSphere(origin, ThirdEyeScanRadius);
                var seen = new HashSet<Character>();
                var found = new List<Character>();
                foreach (var col in hits)
                {
                    if (col == null)
                        continue;
                    var ch = col.GetComponent<Character>() ?? col.GetComponentInParent<Character>();
                    if (!IsValidHostile(ch) || !seen.Add(ch))
                        continue;
                    found.Add(ch);
                }

                found.Sort((a, b) =>
                    RaidWorldUtil.FlatDistance(a.transform.position, origin)
                        .CompareTo(RaidWorldUtil.FlatDistance(b.transform.position, origin)));
                var limit = Math.Min(MaxThirdEyeContacts, found.Count);
                for (var i = 0; i < limit; i++)
                    _thirdEyeContacts.Add(found[i]);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[ActiveSkills] Third eye scan failed: " + ex.Message);
            }
        }

        private static bool IsValidHostile(Character ch)
        {
            if (ch == null || !ch.alive || ch.GetComponent<NPC>() != null)
                return false;
            var identity = ch.GetComponent<RaidEncounterIdentity>();
            return identity == null || !identity.IsTeammate;
        }

        private static void TryMothLightHeal(Player player, float amount)
        {
            if (amount <= 0f)
                return;
            try
            {
                var pos = player.transform.position;
                var hits = Physics.OverlapSphere(pos, MothLightRadius);
                var nearLit = false;
                foreach (var col in hits)
                {
                    if (col == null)
                        continue;
                    var item = col.GetComponent<Item>() ?? col.GetComponentInParent<Item>();
                    if (item != null && item.isLight && item.isOn && item.hasPower)
                    {
                        nearLit = true;
                        break;
                    }
                    var itemLight = col.GetComponent<ItemLight>() ?? col.GetComponentInParent<ItemLight>();
                    if (itemLight != null && itemLight.light != null && itemLight.light.gameObject.activeInHierarchy)
                    {
                        nearLit = true;
                        break;
                    }
                }
                if (nearLit)
                    player.setHealth(Mathf.Min(player.maxHealth, player.Health + amount));
            }
            catch (Exception)
            {
                // Cosmetic/bonus siege tick; ignore transient physics errors.
            }
        }

        private static bool CanActivate(ActiveSkillState slot)
        {
            return slot.Unlocked && slot.UsesLeft > 0 && slot.CooldownRemaining <= 0f && slot.ActiveRemaining <= 0f;
        }

        private static void ResetSlot(ActiveSkillState slot, bool unlocked)
        {
            slot.Unlocked = unlocked;
            slot.UsesLeft = unlocked ? MaxUsesPerOperation : 0;
            slot.ActiveRemaining = 0f;
            slot.CooldownRemaining = 0f;
        }

        private static void TickSlot(ActiveSkillState slot, float deltaTime)
        {
            if (slot.ActiveRemaining > 0f)
                slot.ActiveRemaining = Mathf.Max(0f, slot.ActiveRemaining - deltaTime);
            if (slot.CooldownRemaining > 0f)
                slot.CooldownRemaining = Mathf.Max(0f, slot.CooldownRemaining - deltaTime);
        }

        private static void RestoreThirdEyeFlag()
        {
            try
            {
                if (Player.Instance?.skills != null)
                    Player.Instance.skills.thirdEyeActive = false;
            }
            catch (Exception)
            {
                // Teardown path.
            }
        }

        private static void SpawnFx(string prefab, Vector3 position)
        {
            try
            {
                Core.AddPrefab(prefab, position, Quaternion.Euler(90f, 0f, 0f), null);
            }
            catch (Exception)
            {
                // Missing optional FX prefab must not break gameplay.
            }
        }

        private static void DarkwoodAssetBridgePlay(string audioId)
        {
            try
            {
                if (AudioController.DoesInstanceExist() != null && AudioController.IsValidAudioID(audioId))
                    AudioController.Play(audioId, 0.55f, 0f, 0f);
            }
            catch (Exception)
            {
                // Optional sound.
            }
        }
    }
}
