using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// The weapon in a man's hands: a picture of it over every picture of him. It lies beside him when he is dead,
    /// until someone takes it out of the body.
    /// </summary>
    internal sealed class HeldWeapon : MonoBehaviour
    {
        private const float Lift = 0.2f;
        /// <summary>It falls with him, and only then there is a body to look into.</summary>
        private const float FallSeconds = 2.5f;

        private Character _character;
        private tk2dBaseSprite _sprite;
        private tk2dSpriteAnimator _animator;
        private Renderer _body;
        private GameObject _holder;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Color _tint;
        private string _type;
        private string _last;
        private float _diedAt = -1f;
        private tk2dSpriteAnimation _library;
        private Dictionary<string, object[]> _poses;
        private bool _posed;
        private float _barrel;

        /// <summary>From his middle to the end of the barrel, while the picture of the gun is on him. Otherwise 0.</summary>
        internal float Muzzle
        {
            get { return _posed && _renderer != null && _renderer.enabled ? (_holder.transform.localPosition.y + _barrel * _holder.transform.localScale.y) * transform.lossyScale.y : 0f; }
        }

        internal static void Attach(Character character)
        {
            if (character != null && HeldWeaponArt.Load() != null && character.GetComponent<HeldWeapon>() == null)
                character.gameObject.AddComponent<HeldWeapon>();
        }

        private void Awake()
        {
            _character = GetComponent<Character>();
            _sprite = GetComponent<tk2dBaseSprite>();
            _animator = GetComponent<tk2dSpriteAnimator>();
            _body = GetComponent<Renderer>();
            if (_sprite == null || _body == null)
            {
                Destroy(this);
                return;
            }

            _sprite.SpriteChanged += Follow;
        }

        private void OnDestroy()
        {
            if (_sprite != null)
                _sprite.SpriteChanged -= Follow;
            if (_mesh != null)
                Destroy(_mesh);
            if (_renderer != null)
                Destroy(_renderer.sharedMaterial);
            if (_holder != null)
                Destroy(_holder);
        }

        private void LateUpdate()
        {
            if (_sprite == null)
            {
                Show(false);
                return;
            }

            bool lived = _diedAt < 0f;
            string type = TypeInHand();
            // Parts may have worn out in the fight. What lies there is what can be taken.
            bool fell = lived && _diedAt >= 0f && FittedParts.AnyUsed(_character);
            // Changing weapons brings another library along.
            if (type != _type || fell || _animator != null && _library != _animator.Library)
            {
                if (_diedAt < 0f && _animator != null)
                {
                    WeaponLook.Hold(_animator, type != null);
                    _library = _animator.Library;
                }

                if (type != _type || fell)
                    Make(_type = type);
                Follow(_sprite);
            }

            if (_renderer == null)
                return;
            // A blow can move the weapon while the man's picture stays the same.
            if (StepPose() != null)
                Follow(_sprite);
            Show(_posed && _type != null && _body.enabled);
            _renderer.sortingOrder = _body.sortingOrder;
            if (_tint != _sprite.color)
                Tint();
        }

        private void Show(bool visible)
        {
            if (_renderer != null && _renderer.enabled != visible)
                _renderer.enabled = visible;
        }

        /// <summary>Null for empty hands.</summary>
        private string TypeInHand()
        {
            if (_character == null || !_character.alive)
            {
                if (_diedAt < 0f)
                    _diedAt = Time.time;
                return Time.time < _diedAt + FallSeconds || OwnWeapon.Contains(GetComponent<Inventory>(), _last) ? _last : null;
            }

            _diedAt = -1f;
            return _last = TypeOfLiving();
        }

        private string TypeOfLiving()
        {
            WeaponLook look = WeaponLook.Of(_animator);
            TeamMate mate = TeamMate.Of(_character);
            if (look == null || mate != null && IsOffDuty(mate))
                return null;
            if (look.Melee != null)
                return look.Melee;
            // Out of ammo.
            if (!_character.hasRangedAttack)
                return null;
            return mate != null && mate.Weapon != null && mate.Weapon.IsGun ? mate.Weapon.TypeId : OwnWeapon.TypeOf(_character);
        }

        /// <summary>At home nobody eats, works or sleeps with a weapon in his hands.</summary>
        private static bool IsOffDuty(TeamMate mate)
        {
            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            string duty = mate.Person?.Duty;
            return mate.AtRest || mate.Lying || PluginServices.Coordinator?.Phase == SessionPhase.Hideout
                && profile?.ActiveSiege == null && duty != TeamPolicy.DutyGuard && duty != TeamPolicy.DutyTrain;
        }

        private List<WeaponPart> PartsOf(string type)
        {
            TeamMate mate = TeamMate.Of(_character);
            if (mate != null && mate.Weapon != null && mate.Weapon.TypeId == type)
                return new List<WeaponPart>(mate.Weapon.PartsOn);
            if (mate != null && mate.Melee != null && mate.Melee.TypeId == type)
                return new List<WeaponPart>(mate.Melee.PartsOn);
            OwnWeapon own = GetComponent<OwnWeapon>();
            return own != null && own.TypeId == type ? WeaponPartPolicy.PartsOf(Runtime.PluginServices.Catalog?.WeaponParts, OwnWeapon.UpgradesNow(_character)) : new List<WeaponPart>();
        }

        private void Make(string type)
        {
            HeldWeaponArt art = HeldWeaponArt.Load();
            string name = art.PictureOf(type, PartsOf(type));
            float[] pivot;
            Texture2D picture = null;
            _poses = null;
            if (name == null || !art.Pivots.TryGetValue(name, out pivot) || (picture = art.Texture(name)) == null || !art.Poses.TryGetValue(art.GroupOf(name), out _poses))
                return;
            if (_holder == null)
            {
                _holder = new GameObject("ExtractionHeldWeapon") { layer = gameObject.layer };
                _holder.transform.SetParent(transform, false);
                _mesh = new Mesh { name = "ExtractionHeldWeapon", hideFlags = HideFlags.HideAndDontSave };
                _holder.AddComponent<MeshFilter>().sharedMesh = _mesh;
                _renderer = _holder.AddComponent<MeshRenderer>();
                // The same material, so the dark and the edge of the player's view hide it like the man.
                _renderer.sharedMaterial = new Material(_body.sharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
                _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            _renderer.sharedMaterial.mainTexture = picture;
            float left = -pivot[0], low = -pivot[1], right = left + picture.width, top = low + picture.height;
            _barrel = top;
            _mesh.Clear();
            _mesh.vertices = new[] { new Vector3(left, low), new Vector3(right, low), new Vector3(left, top), new Vector3(right, top) };
            _mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            _mesh.triangles = new[] { 0, 3, 1, 2, 3, 0 };
            _mesh.RecalculateBounds();
            Tint();
        }

        private void Tint()
        {
            _tint = _sprite.color;
            _mesh.colors = new[] { _tint, _tint, _tint, _tint };
        }

        /// <summary>The pose of this step of a blow, or null.</summary>
        private object[] StepPose()
        {
            WeaponLook look = _diedAt < 0f ? WeaponLook.Of(_animator) : null;
            List<object[]> steps;
            if (look == null || _animator.CurrentClip == null || !look.Steps.TryGetValue(_animator.CurrentClip, out steps))
                return null;
            return steps[Mathf.Clamp(_animator.CurrentFrame, 0, steps.Count - 1)];
        }

        private void Follow(tk2dBaseSprite sprite)
        {
            _posed = false;
            // The player's own pictures come with the weapon in hand.
            if (MenArt.Owns(sprite.Collection))
            {
                Show(false);
                return;
            }

            tk2dSpriteDefinition picture = sprite.CurrentSprite;
            object[] pose = StepPose();
            // The step names its picture first. While the animator changes over, the two may not fit for a moment.
            int first = pose != null && picture != null && (string)pose[0] == picture.name ? 1 : 0;
            if (first == 0)
                pose = null;
            if (_holder == null || _poses == null || picture == null || pose == null && !_poses.TryGetValue(picture.name, out pose) || pose == null)
            {
                Show(false);
                return;
            }

            _posed = true;
            Vector3 scale = sprite.scale;
            Transform place = _holder.transform;
            // He lies face up on the ground: further along his z is further from the camera.
            place.localPosition = new Vector3(Convert.ToSingle(pose[first]) * scale.x, Convert.ToSingle(pose[first + 1]) * scale.y, (string)pose[first + 3] == "under" ? Lift : -Lift);
            place.localRotation = Quaternion.Euler(0f, 0f, Convert.ToSingle(pose[first + 2]));
            place.localScale = new Vector3(scale.x, scale.y, 1f);
        }
    }
}
