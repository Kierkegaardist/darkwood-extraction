using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;

    /// <summary>
    /// The man of another faction who is held in a base, and whom that faction has asked the player to bring out. Nobody
    /// touches him before; afterwards he follows the player like an escort.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        private const string PrisonerTargetId = "base_prisoner";
        private const float UnitsPerMetre = 20f;

        private RadioCall _rescue;
        private Character _prisoner;
        private Vector3 _cellAt;
        private float _cellYaw;
        private bool _prisonerFreed;
        private ExtractionInteractable _prisonerPrompt;

        /// <summary>Until he is freed.</summary>
        internal Character HeldPrisoner
        {
            get { return _prisonerFreed ? null : _prisoner; }
        }

        /// <summary>For the display, or null. The distance leads to him.</summary>
        internal string PrisonerText
        {
            get
            {
                Vector3 player;
                if (_rescue == null)
                    return null;
                string name = _rescue.PersonName.ToUpperInvariant();
                if (_prisoner == null || !_prisoner.alive || _prisoner.dying)
                    return name + " KILLED";
                if (_prisonerFreed || !RaidWorldUtil.TryGetPlayerPosition(out player))
                    return name + ": EXTRACT";
                return "FREE " + name + ": " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(player, _cellAt) / UnitsPerMetre) + "m";
            }
        }

        private void PlacePrisoner(FactionCompound compound)
        {
            RadioCall call = PluginServices.Coordinator?.CurrentProfile?.War?.Calls.Find(c => c.Accepted && c.Kind == RadioCallKind.Rescue && c.Done < c.Amount
                && string.Equals(c.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase));
            Person person = call != null ? RaidPeople.Prisoner(call.PersonId) : null;
            if (person == null)
                return;
            BaseLife.Place cell = _baseLife.ClaimCell(compound) ?? _baseLife.Claim(null, false, false);
            Character man = cell == null ? null : Spawn(cell.Spot, person.Model, BaseGroupPrefix + "prisoner", EncounterOrigin.BaseResident, string.Empty, true, false, null, person.FactionId, person);
            _diagnostics?.RecordCheck("base", "prisoner", man != null, person.Name + " of " + person.FactionId + (cell == null ? ": no room" : " at " + (cell.Spot - compound.Center) + " " + cell.Post.Kind));
            if (man == null)
                return;
            _rescue = call;
            _prisoner = man;
            _prisonerFreed = false;
            _cellAt = cell.Spot;
            _cellYaw = Quaternion.LookRotation(cell.View).eulerAngles.y;
            FactionCombatAdapter.ConfigureOutsider(man);
            FactionCombatAdapter.DressAs(man, person.FactionId);
            _trackedFactionCharacters.Remove(man);
            man.blind = true;
            man.canOpenDoor = false;
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            identity.KillCreditEligible = false;
            identity.IsPrisoner = true;
            identity.MutantDamageTaken = HuntedDamageShare;
            GameObject proxy = new GameObject("ExtractionPrisoner");
            proxy.transform.SetParent(man.transform, false);
            proxy.transform.position = Core.getYPos(man.transform.position, PosType.objects, false);
            _prisonerPrompt = RaidWorldUtil.MakeInteractable(proxy, person.Name, InteractionKind.BasePrisoner, PrisonerTargetId, _sessionId, "FREE " + person.Name.ToUpperInvariant());
        }

        /// <summary>He stays where they have put him.</summary>
        private void TickPrisoner()
        {
            if (_prisoner == null || _prisonerFreed || !_prisoner.alive || _prisoner.dying || !_prisoner.gameObject.activeInHierarchy)
                return;
            Rigidbody body = _prisoner.GetComponent<Rigidbody>();
            if (body != null)
                body.isKinematic = true;
            _prisoner.target = null;
            _prisoner.transform.position = new Vector3(_cellAt.x, _prisoner.transform.position.y, _cellAt.z);
            _prisoner.transform.rotation = Quaternion.Euler(90f, _cellYaw, 0f);
        }

        internal void OnPrisonerInteracted(long sessionGenerationId)
        {
            if (sessionGenerationId != _sessionId || _prisoner == null || _prisonerFreed || !_prisoner.alive || _prisoner.dying || PluginServices.Team == null || !RaidWorldUtil.IsPlayerAlive())
                return;
            _prisonerFreed = true;
            if (_prisonerPrompt != null)
                UnityEngine.Object.Destroy(_prisonerPrompt.gameObject);
            _prisonerPrompt = null;
            Rigidbody body = _prisoner.GetComponent<Rigidbody>();
            if (body != null)
                body.isKinematic = false;
            _prisoner.blind = false;
            RaidEncounterIdentity identity = _prisoner.GetComponent<RaidEncounterIdentity>();
            identity.IsPrisoner = false;
            _awaitingCulling.Remove(_prisoner);
            StayAwake(_prisoner);
            PluginServices.Team.Accompany(_prisoner, identity);
            PersonFate fate = RaidPeople.FateOf(identity);
            if (fate != null)
                fate.Freed = true;
            PluginServices.Coordinator?.NotifyContractToast(identity.Person.Name.ToUpperInvariant() + " FOLLOWS\n+" + _rescue.Credits + " CR ON EXTRACT");
            if (IsSeen(_prisoner.transform.position))
                ProvokeFaction(_baseFactionId, "PRISONER FREED", _prisoner.transform.position, BaseReach);
        }

        private void CleanupPrisoner()
        {
            _rescue = null;
            _prisoner = null;
            _prisonerPrompt = null;
            _prisonerFreed = false;
        }
    }
}
