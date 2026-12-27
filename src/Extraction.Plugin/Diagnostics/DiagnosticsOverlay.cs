using System;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Diagnostics
{
    /// <summary>Developer panel, toggled with F9. Text is rebuilt four times a second.</summary>
    public sealed class DiagnosticsOverlay : MonoBehaviour
    {
        private const KeyCode ToggleKey = KeyCode.F9;
        private const float RefreshSeconds = 0.25f;
        private const float PanelWidth = 520f;
        private const float Margin = 12f;
        private const int CheckLines = 8;
        private const int LogLines = 8;

        private bool _visible;
        private float _nextRefreshAt;
        private string _text = string.Empty;
        private GUIStyle _style;
        private Texture2D _background;

        private void Update()
        {
            if (Input.GetKeyDown(ToggleKey))
            {
                _visible = !_visible;
                _nextRefreshAt = 0f;
            }
            if (!_visible || Time.realtimeSinceStartup < _nextRefreshAt)
                return;

            _nextRefreshAt = Time.realtimeSinceStartup + RefreshSeconds;
            try
            {
                _text = BuildText();
            }
            catch (Exception ex)
            {
                _text = "Diagnostics unavailable: " + ex.Message;
            }
        }

        private void OnGUI()
        {
            if (!_visible)
                return;
            if (_style == null)
                CreateStyle();

            var content = new GUIContent(_text);
            var height = Mathf.Min(_style.CalcHeight(content, PanelWidth), Screen.height - Margin * 2f);
            GUI.depth = -1000;
            GUI.Label(new Rect(Margin, Margin, PanelWidth, height), content, _style);
        }

        private void OnDestroy()
        {
            if (_background != null)
                Destroy(_background);
        }

        private void CreateStyle()
        {
            _background = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            _background.SetPixel(0, 0, new Color(0.04f, 0.05f, 0.05f, 0.9f));
            _background.Apply();
            _style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(10, 10, 8, 8)
            };
            _style.normal.background = _background;
            _style.normal.textColor = new Color(0.82f, 0.85f, 0.78f);
        }

        private static string BuildText()
        {
            var sb = new StringBuilder(2048);
            sb.AppendLine("DARKWOOD EXTRACTION  [F9]");

            var c = PluginServices.Coordinator;
            if (c != null)
            {
                var profile = c.CurrentProfile;
                var run = profile?.ActiveRun;
                sb.Append("Generation ").Append(c.SessionGenerationId)
                    .Append("   Revision ").Append(profile != null ? profile.CampaignRevision.ToString() : "-")
                    .AppendLine();
                sb.Append("Phase ").Append(c.Phase).Append("   Ledger ")
                    .Append(run != null ? run.Status.ToString() : "-")
                    .Append(run != null && run.CheckpointMirrorPending ? "  [MIRROR PENDING]" : string.Empty)
                    .AppendLine();
                sb.Append("Light ").Append(c.LightPhase).Append("   Extraction ").Append(c.ExtractionPhase)
                    .Append("   Player ").Append(c.PlayerPhase).AppendLine();

                var merchantName = profile != null
                    ? PluginServices.MerchantRotation?.GetActiveMerchant(profile)?.DisplayName
                    : null;
                var sectorId = c.ActiveRaid != null ? c.ActiveRaid.SectorId : c.SelectedSectorId;
                sb.Append("Merchant ").Append(string.IsNullOrEmpty(merchantName) ? "-" : merchantName)
                    .Append("   Sector ").AppendLine(string.IsNullOrEmpty(sectorId) ? "-" : sectorId);

                (PluginServices.Encounters as Raid.EncounterDirector)?.DescribePatrols(sb);
                PluginServices.Team?.Describe(sb);

                if (profile != null && profile.Upgrades != null)
                {
                    var u = profile.Upgrades;
                    sb.Append("Upgrades P").Append(u.PackRigLevel)
                        .Append("/R").Append(u.FieldRadioLevel)
                        .Append("/M").Append(u.MedStationLevel)
                        .Append("/W").Append(u.WorkbenchLevel)
                        .Append("/S").Append(u.SmugglerStashLevel)
                        .Append("/C").Append(u.SecureCaseLevel)
                        .Append("   Overflow ").Append(profile.OverflowItems != null ? profile.OverflowItems.Count.ToString() : "0")
                        .Append("   Flags ").AppendLine(profile.UnlockedFlags != null ? profile.UnlockedFlags.Count.ToString() : "0");
                }

                if (profile != null && profile.Hideout != null)
                {
                    var h = profile.Hideout;
                    var maxCap = PluginServices.GeneratorFuel != null
                        ? PluginServices.GeneratorFuel.GetMaxFuelCapacity(profile)
                        : DarkwoodExtraction.Domain.Campaign.HideoutState.BaseGeneratorCapacity;
                    var genOn = PluginServices.GeneratorFuel != null
                        ? PluginServices.GeneratorFuel.IsGeneratorOn(profile)
                        : (h.GeneratorOn && h.GeneratorFuelUnits > 0);
                    var perks = PluginServices.OvenPerks;
                    var sRank = perks != null ? perks.GetPerkRank(profile, "survivor") : 0;
                    var scRank = perks != null ? perks.GetPerkRank(profile, "scavenger") : 0;
                    var eRank = perks != null ? perks.GetPerkRank(profile, "engineer") : 0;
                    sb.Append("Generator ").Append(h.GeneratorFuelUnits).Append('/').Append(maxCap)
                        .Append(genOn ? " [ON]" : " [OFF]")
                        .Append("   Essence ").Append(h.RawEssence).Append("R/").Append(h.CookedEssence).Append('C')
                        .Append("   Perks S").Append(sRank).Append("/Sc").Append(scRank).Append("/E").Append(eRank);
                    if (c.Phase == SessionPhase.InRaid && run != null && run.EmergencyTreatmentDeployed)
                        sb.Append("   Med: DEPLOYED");
                    else if (c.Phase == SessionPhase.Hideout && h.PreparedEmergencyTreatment)
                        sb.Append("   Med: READY");
                    sb.AppendLine();

                    var forts = PluginServices.Fortifications;
                    var trapCount = h.PlacedTraps != null ? h.PlacedTraps.Count : 0;
                    var pendingKind = h.PendingSiege != null ? h.PendingSiege.Kind.ToString() : "none";
                    sb.Append("Heat ").Append(h.Heat).Append("/100")
                        .Append("   Pending ").Append(pendingKind)
                        .Append("   Fortified ")
                        .Append(forts != null ? (forts.FortifiedPerimeterCount + "/" + forts.TotalPerimeterCount) : "-")
                        .Append("   Traps ").Append(trapCount).Append('/').Append(DarkwoodExtraction.Domain.Campaign.HideoutFortificationCatalog.MaxPlacedTraps)
                        .AppendLine();
                }

                if (PluginServices.IsInSiege && PluginServices.SiegeDirector != null)
                {
                    var snap = PluginServices.SiegeDirector.HudSnapshot;
                    if (snap != null)
                    {
                        sb.Append("Siege W").Append(snap.WaveIndex).Append('/').Append(snap.TotalWaves)
                            .Append("   Hostiles ").Append(snap.ActiveHostiles)
                            .Append("   Slain ").Append(snap.EnemiesDefeated)
                            .Append("   Left ").Append(snap.RemainingSeconds.ToString("0")).Append('s')
                            .Append("   Fuel ").Append(PluginServices.SiegeDirector.FuelConsumed)
                            .AppendLine();
                    }
                }

                var pouch = PluginServices.SecurePouch;
                if (pouch != null)
                {
                    var used = InventoryOperations.EnumerateItems(pouch.CurrentSnapshot).Count();
                    sb.Append("Pouch ").Append(used).Append('/').Append(pouch.Capacity);
                    if (pouch.IsFrozen)
                        sb.Append(" [FROZEN]");
                    else if (pouch.IsChannelActive)
                        sb.Append(" [").Append(pouch.ActiveChannelKind).Append(' ')
                            .Append((pouch.ChannelProgress01 * 100f).ToString("0")).Append("%]");
                    sb.AppendLine();
                }

                if (c.Phase == DarkwoodExtraction.Domain.Raids.SessionPhase.InRaid)
                {
                    var encounters = PluginServices.Encounters;
                    var hvt = encounters?.HvtIntel;
                    sb.Append("Encounters ").Append(encounters != null ? encounters.ActiveDaytimeCount.ToString() : "-")
                        .Append("   Kills ").Append(encounters?.CapturedFacts != null ? encounters.CapturedFacts.PlayerAttributedKills.ToString() : "-")
                        .Append("   HVT ");
                    if (hvt != null && !string.IsNullOrEmpty(hvt.BossName))
                        sb.Append(hvt.BossName).Append(hvt.Defeated ? " [DOWN]" : " [" + hvt.CardinalHint + "]");
                    else
                        sb.Append("-");
                    sb.AppendLine();

                    var vault = PluginServices.Vaults?.HudState;
                    sb.Append("Vault ");
                    if (vault != null && vault.Present)
                    {
                        sb.Append(vault.DisplayName).Append(" [").Append(vault.State).Append("]");
                        if (vault.KeyInSecurePouch)
                            sb.Append(" (key in pouch)");
                        else if (vault.PlayerHasKey)
                            sb.Append(" (key carried)");
                        else
                            sb.Append(" (no key)");
                    }
                    else
                    {
                        sb.Append(VaultLifecycleState.NotPresent);
                    }
                    sb.AppendLine();
                }

                if (c.SettlementRetryPending)
                    sb.AppendLine("SETTLEMENT RETRY PENDING");
                if (!string.IsNullOrEmpty(c.LastError))
                    sb.Append("Last error: ").AppendLine(c.LastError);
            }

            var sector = PluginServices.SectorContainment;
            if (sector != null)
                sb.Append("Sector ").Append(sector.Occupancy).Append("   Chunks ")
                    .Append(sector.AcceptedChunkCount).AppendLine();

            var controller = Singleton<Controller>.Instance;
            var clock = PluginServices.RaidClock;
            sb.Append("Native clock ").Append(controller != null ? controller.CurrentTime.ToString() : "-");
            if (clock != null)
                sb.Append("   Raid ").Append(clock.ElapsedSeconds.ToString("0")).Append("s   Daylight ")
                    .Append(clock.RemainingDaylightSeconds.ToString("0")).Append("s   Night ")
                    .Append(clock.ElapsedNightSeconds.ToString("0")).Append("s");
            sb.AppendLine();

            var points = PluginServices.Extracts?.Points;
            if (points != null)
            {
                foreach (var p in points)
                {
                    if (p == null)
                        continue;
                    sb.Append("  ").Append(p.DisplayName).Append(": ").Append(p.DistanceFromPlayer.ToString("0"))
                        .Append(p.IsActiveSignal ? " signalling" : " idle")
                        .AppendLine(p.PlayerInsideZone ? ", inside" : string.Empty);
                }
            }

            var world = PluginServices.WorldSession;
            sb.Append("Save isolation ").Append(PluginServices.SaveIsolationVerified ? "OK" : "NOT VERIFIED")
                .Append("   Fallback hideout ").Append(world != null && world.UsingFallbackHideout ? "yes" : "no")
                .AppendLine();
            var gate = PluginServices.InputGate;
            sb.Append("Input owner ").Append(string.IsNullOrEmpty(gate?.CurrentOwner) ? "-" : gate.CurrentOwner);
            if (gate != null && gate.IsModalActive)
                sb.Append("   Policy ").Append(gate.ActivePolicy);
            sb.AppendLine();

            var diagnostics = PluginServices.Diagnostics;
            if (diagnostics == null)
                return sb.ToString();

            sb.AppendLine().AppendLine("TIMINGS");
            foreach (var timing in diagnostics.GetTimings())
                sb.Append("  ").Append(timing.Key).Append(' ').Append(timing.Value.ToString("0.00")).AppendLine("s");

            var service = diagnostics as DiagnosticsService;
            if (service != null)
            {
                sb.AppendLine().AppendLine("CHECKS");
                foreach (var check in service.GetRecentChecks(CheckLines))
                    sb.Append(check.Passed ? "  PASS " : "  FAIL ").Append(check.Stage).Append('/')
                        .Append(check.Name).Append("  ").AppendLine(check.Detail);
            }

            sb.AppendLine().AppendLine("LOG");
            foreach (var line in diagnostics.GetRecentLines(LogLines))
                sb.Append("  ").AppendLine(line);
            return sb.ToString();
        }
    }
}
