using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>The ways into the house, and the traps in front of them.</summary>
    internal sealed partial class HideoutBuilder
    {
        private const float OpeningHalf = 30f;
        private const float TrapGrab = 30f;

        private string _defenseShown;
        private List<DefenseOpening> _openings = new List<DefenseOpening>();
        private int _openingsRevision = -1;
        private HideoutOpeningReport _openingAudit;
        private int _auditRevision = -1;
        private string _trapType;
        private string _trapId;
        private float _trapYaw;
        private GameObject _trapPreview;

        /// <summary>The type of trap on the pointer, or null.</summary>
        internal string TrapType
        {
            get { return Tool == BuilderTool.Trap && _trapId == null ? _trapType : null; }
        }

        /// <summary>The ways in as they are now.</summary>
        internal List<DefenseOpening> Openings
        {
            get { return AllOpenings.FindAll(o => !o.IsInside); }
        }

        /// <summary>With the doors between the rooms.</summary>
        private List<DefenseOpening> AllOpenings
        {
            get
            {
                var revision = (int)(Profile?.CampaignRevision ?? 0);
                if (_openingsRevision != revision)
                {
                    _openings = HideoutDefensePolicy.Openings(PluginServices.Catalog.Furniture, Profile, true);
                    _openingsRevision = revision;
                }
                return _openings;
            }
        }

        /// <summary>How open the house is to attackers. Null without a profile.</summary>
        internal HideoutOpeningReport OpeningAudit
        {
            get
            {
                var profile = Profile;
                if (profile == null)
                    return null;
                var revision = (int)profile.CampaignRevision;
                if (_auditRevision != revision || _openingAudit == null)
                {
                    _openingAudit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, profile);
                    _auditRevision = revision;
                }
                return _openingAudit;
            }
        }

        /// <summary>Another campaign can have the same revision.</summary>
        private void ClearDefenseCache()
        {
            _auditRevision = -1;
            _openingAudit = null;
            _openingsRevision = -1;
            _openings.Clear();
        }

        internal void AutoFixOpenings()
        {
            Coordinator?.RequestAutoFixOpenings();
            ForgetOpening();
        }

        internal void SealAll()
        {
            Coordinator?.RequestDefense("seal", service => service.SealAll());
            ForgetOpening();
        }

        internal void PickTrap(string typeId)
        {
            Pick(BuilderTool.Trap);
            HoldTrap(typeId, null, _trapYaw);
        }

        /// <summary>What every camera, device and sandbag covers, the ways in, and the traps.</summary>
        internal void ShowDefense(bool visible)
        {
            if (!visible)
            {
                _overlay.ShowDefense(null, null, null);
                return;
            }
            var config = PluginServices.Catalog.Furniture;
            var reaches = (Profile.Hideout.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Where(b => b != null).Select(b => new { b, d = config.Find(b.TypeId) })
                .Where(p => HideoutBuildPolicy.IsPost(p.d) || HideoutBuildPolicy.IsDevice(p.d) && p.d.Reach > 0f)
                .Select(p => DeviceReach.Of(p.d, new Vector3(p.b.WorldX, 0f, p.b.WorldZ), p.b.RotationY)).ToList();
            _overlay.ShowDefense(AllOpenings.FindAll(o => !o.IsInside || o.IsOpen), reaches, Profile.Hideout.PlacedTraps ?? new List<HideoutTrapRecord>());
        }

        /// <summary>True if the pointer is on a trap or a way in, and nothing else has to be looked at.</summary>
        private bool TickDefense(Vector2 at, bool press, bool overUi, bool isFree)
        {
            var trap = isFree && !overUi ? TrapAt(at) : null;
            var opening = isFree && !overUi && trap == null ? OpeningUnder(at) : null;
            var key = trap != null ? "trap" + trap.TrapId : opening != null ? opening.Id + _openingsRevision : null;
            if (key != _defenseShown)
            {
                _defenseShown = key;
                _confirmId = null;
                if (trap != null)
                    _overlay.ShowMark(new Rect(trap.WorldX - TrapGrab, trap.WorldZ - TrapGrab, 2f * TrapGrab, 2f * TrapGrab), true);
                else if (opening != null)
                    _overlay.ShowMark(AreaOf(opening), !opening.IsOpen);
                else
                    _overlay.ClearStroke();
            }
            if (trap == null && opening == null)
                return false;
            _hovered = null;
            _hoveredNative = null;
            Problem = string.Empty;
            var pad = UiInput.ControllerMode;
            var remove = BuilderInput.GetKeyDown(KeyCode.X) || BuilderInput.GetKeyDown(KeyCode.Delete) || UiInput.PadDown("X");
            if (trap != null)
            {
                Label = NameOf(trap.TypeId) + (trap.Triggered ? "  SPRUNG" : string.Empty);
                Hint = (pad ? "[A] MOVE   " : "[LMB] MOVE   ") + "[X] " + (trap.Triggered ? "REMOVE" : "TAKE BACK");
                if (remove)
                {
                    Coordinator?.RequestDefense("remove the trap", service => service.RemoveTrap(trap.TrapId));
                    ForgetOpening();
                }
                else if (press)
                {
                    Pick(BuilderTool.Trap);
                    HoldTrap(trap.TypeId, trap.TrapId, trap.RotationY);
                }
                return true;
            }

            var work = HideoutDefensePolicy.NextWork(opening);
            var refund = HideoutDefensePolicy.Refund(opening);
            Label = StateOf(opening);
            Hint = (work == DefenseWork.None ? string.Empty : (pad ? "[RB] " : "[F] ") + (work == DefenseWork.Rebuild ? "REBUILD DOOR: " : work == DefenseWork.Repair ? "REPAIR: " : "BOARD UP: ")
                    + Amounts(HideoutDefensePolicy.Price(work)) + "   ")
                + (opening.Record.Barricaded ? "[X] TAKE BOARDS OFF" + (refund != null && refund.Count > 0 ? ": +" + Amounts(refund) : string.Empty) : string.Empty);
            if (work != DefenseWork.None && (BuilderInput.GetKeyDown(KeyCode.F) || UiInput.PadDown("RB")))
            {
                Coordinator?.RequestDefense("build", service => service.Fix(opening.Id));
                ForgetOpening();
            }
            else if (opening.Record.Barricaded && remove)
            {
                Coordinator?.RequestDefense("take the boards off", service => service.Unseal(opening.Id));
                ForgetOpening();
            }
            // A click still starts a box.
            return !press;
        }

        internal static string StateOf(DefenseOpening opening)
        {
            return opening.IsDoor ? opening.IsOpen ? "DOOR: BROKEN" : (opening.Record.Barricaded ? "DOOR, BOARDS " : "DOOR ") + opening.Health + "/" + opening.MaxHealth
                : opening.IsOpen ? "WINDOW: OPEN" : "WINDOW " + opening.Health + "/" + opening.MaxHealth;
        }

        private void ForgetOpening()
        {
            _defenseShown = null;
            _overlay.ClearStroke();
            Revision++;
        }

        private DefenseOpening OpeningUnder(Vector2 at)
        {
            return AllOpenings.Find(o => AreaOf(o).Contains(at));
        }

        private static Rect AreaOf(DefenseOpening opening)
        {
            const float along = HideoutPlanGrid.OpeningEdges * HideoutPlanGrid.CellSize / 2f;
            float x = opening.Vertical ? OpeningHalf : along, z = opening.Vertical ? along : OpeningHalf;
            return new Rect(opening.X - x, opening.Z - z, 2f * x, 2f * z);
        }

        private static HideoutTrapRecord TrapAt(Vector2 at)
        {
            return (Profile.Hideout.PlacedTraps ?? new List<HideoutTrapRecord>()).Where(t => t != null && (new Vector2(t.WorldX, t.WorldZ) - at).magnitude <= TrapGrab)
                .OrderBy(t => (new Vector2(t.WorldX, t.WorldZ) - at).magnitude).FirstOrDefault();
        }

        private static string NameOf(string typeId)
        {
            return (PluginServices.Catalog.FindItem(typeId)?.DisplayName ?? typeId).ToUpperInvariant();
        }

        // ---- a trap on the pointer -------------------------------------------------------

        private void HoldTrap(string typeId, string movedId, float yaw)
        {
            DropTrap();
            _trapType = typeId;
            _trapId = movedId;
            _trapYaw = yaw;
            _trapPreview = HideoutTrapService.CreatePreview(typeId);
            Revision++;
        }

        private void DropTrap()
        {
            if (_trapPreview != null)
                Object.Destroy(_trapPreview);
            _trapPreview = null;
        }

        private void TickTrap(Vector2 at, bool press, bool overUi)
        {
            var moving = _trapId != null;
            if (BuilderInput.GetKeyDown(KeyCode.R) || UiInput.PadDown("RB"))
                _trapYaw = Mathf.Repeat(_trapYaw + 45f, 360f);
            Label = NameOf(_trapType) + (moving ? string.Empty : "  x" + PluginServices.Defense.CountTraps(Profile, _trapType));
            Hint = UiInput.ControllerMode ? "[A] PLACE   [RB] TURN   [B] CANCEL" : "[LMB] PLACE   [R] TURN   [RMB] CANCEL";
            if (_trapPreview != null)
            {
                _trapPreview.SetActive(!overUi);
                _trapPreview.transform.position = new Vector3(at.x, Core.getYpos(PosType.objects, false), at.y);
                _trapPreview.transform.rotation = Quaternion.Euler(90f, _trapYaw, 0f);
            }
            if (overUi)
            {
                Problem = string.Empty;
                _overlay.ClearStroke();
                return;
            }
            Problem = HideoutDefensePolicy.FindTrapRefusal(PluginServices.Catalog.Furniture, Profile, at.x, at.y, _trapId);
            if (Problem.Length == 0 && !Core.isPointWalkable(new Vector3(at.x, Core.getYpos(PosType.character, false), at.y)))
                Problem = "BLOCKED";
            _overlay.ShowMark(new Rect(at.x - TrapGrab, at.y - TrapGrab, 2f * TrapGrab, 2f * TrapGrab), Problem.Length == 0);
            if (!press || Problem.Length > 0)
                return;
            var type = _trapType;
            var id = _trapId;
            var yaw = _trapYaw;
            Coordinator?.RequestDefense("place the trap", service => moving ? service.MoveTrap(id, at.x, at.y, yaw)
                : service.PlaceTrap(type, at.x, Core.getYpos(PosType.traps, false), at.y, yaw));
            // The next one, as long as there are any.
            if (moving || PluginServices.Defense.FindTrapRefusal(Profile, type).Length > 0)
                Pick(BuilderTool.Select);
            Revision++;
        }
    }
}
