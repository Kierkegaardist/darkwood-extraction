using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// The compass at the top of the screen. North stays up, the player is the pin. The needle is about one exit, the
    /// rings are the others, a red one the exit that takes a flare or gasoline. Beside it is the time. Places are pixels from the middle of the dial, y down.
    /// </summary>
    internal sealed class RaidCompass
    {
        /// <summary>What it takes up at the top of the screen, in its own pixels.</summary>
        internal const float Reserved = 126f;

        private const float UnitsPerMetre = 20f;
        private const float Near = 30f;
        private const float Rim = 51f;
        private const float DoubleRing = 5f;
        private const float Follow = 0.065f;
        private const float ChangeAfter = 0.35f;
        private const float Jump = 10f;
        private const string CacheKey = "\ncache";
        private static readonly Color FlareRing = new Color(1f, 0.42f, 0.16f, 1f);
        private static readonly float[] Radii = { Rim, 31f, 17f };
        private static readonly Dictionary<string, Texture2D> Parts = new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        private sealed class Track
        {
            internal float Angle;
            internal float Target;
            internal float Metres;
            internal bool Seen;
        }

        private readonly RectTransform _root;
        private readonly Canvas _canvas;
        private readonly RectTransform _ringRoot;
        private readonly List<RawImage> _rings = new List<RawImage>();
        private readonly RawImage _needle;
        private readonly RawImage _tip;
        private readonly RawImage _crate;
        private readonly RawImage _pin;
        private readonly Dictionary<string, Track> _tracks = new Dictionary<string, Track>(StringComparer.Ordinal);
        private readonly List<ExtractionPointInfo> _exits = new List<ExtractionPointInfo>();
        private readonly List<Vector2> _taken = new List<Vector2>();
        private readonly List<float> _room = new List<float>();
        private ExtractionPointInfo _focus;
        private TransmissionState _cache;
        private string _focusId = string.Empty;
        private string _challenger = string.Empty;
        private float _challengedFor;
        private bool _wasFixed;

        internal readonly Print Clock;

        internal RaidCompass(Transform parent)
        {
            _root = SovietUiStyle.Anchor(SovietUiStyle.NewRect("Compass", parent), new Vector2(0.5f, 1f), Vector2.zero, Vector2.zero);
            _canvas = parent.GetComponentInParent<Canvas>();
            RectTransform dial = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Dial", _root), -68f, 62f, 0f, 0f);
            RectTransform plate = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Plate", dial), 49f, -27f, 150f, 54f);
            Paper.Frame("Frame", plate, new Vector2(0.5f, 1f), 0f, 150f, 54f);
            Part(dial, "face");
            _needle = Part(dial, "needle");
            _tip = Part(dial, "focus");
            _ringRoot = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Rings", dial), 0f, 0f, 0f, 0f);
            _crate = Part(dial, "cache");
            _pin = Part(dial, "pin");
            Clock = Paper.Type(dial, 128f, -14f, "--:--", 3f, Paper.Bone, Side.Center, true);
        }

        /// <summary>Its pixels against those of the canvas: never smaller than one on the screen.</summary>
        internal float Scale
        {
            get { return _canvas == null ? 1f : Mathf.Max(1f, _canvas.scaleFactor) / _canvas.scaleFactor; }
        }

        internal bool Shown
        {
            set
            {
                if (_root.gameObject.activeSelf != value)
                    _root.gameObject.SetActive(value);
                if (!value)
                    Forget();
            }
        }

        internal void Forget()
        {
            _tracks.Clear();
            _exits.Clear();
            _focus = null;
            _cache = null;
            _focusId = _challenger = string.Empty;
            _wasFixed = false;
        }

        internal void Update(RaidHudSnapshot snapshot)
        {
            _root.localScale = new Vector3(Scale, Scale, 1f);
            _exits.Clear();
            foreach (ExtractionPointInfo point in snapshot.Extracts ?? new List<ExtractionPointInfo>())
            {
                if (point != null)
                    _exits.Add(point);
            }

            _exits.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            Choose();

            _cache = null;
            foreach (TransmissionState one in snapshot.Transmissions ?? new List<TransmissionState>())
            {
                if (one == null || !one.Triggered || one.Looted)
                    continue;
                bool open = string.IsNullOrEmpty(one.TakenBy);
                if (_cache == null || open && (!string.IsNullOrEmpty(_cache.TakenBy) || one.DistanceFromPlayer < _cache.DistanceFromPlayer))
                    _cache = one;
            }

            foreach (Track track in _tracks.Values)
                track.Seen = false;
            foreach (ExtractionPointInfo exit in _exits)
                Aim(exit.Id, exit.BearingDegrees, exit.DistanceFromPlayer);
            if (_cache != null)
                Aim(CacheKey + _cache.WorldX + "|" + _cache.WorldZ, _cache.BearingDegrees, _cache.DistanceFromPlayer);
            foreach (string gone in _tracks.Where(one => !one.Value.Seen).Select(one => one.Key).ToList())
                _tracks.Remove(gone);
            Draw();
        }

        // ---- Which exit ----

        private void Choose()
        {
            ExtractionPointInfo called = _exits.Find(one => one.IsActiveSignal);
            ExtractionPointInfo here = _exits.Find(one => one.PlayerInsideZone && one.Id == _focusId) ?? Nearest(true);
            ExtractionPointInfo current = _exits.Find(one => one.Id == _focusId), nearest = Nearest(false);
            bool isFixed = called != null || here != null;
            ExtractionPointInfo next = called ?? here;
            if (next == null)
            {
                next = current;
                if (current == null || _wasFixed)
                {
                    next = nearest;
                }
                else if (nearest != current && current.DistanceFromPlayer - nearest.DistanceFromPlayer
                    > Mathf.Clamp(0.04f * current.DistanceFromPlayer / UnitsPerMetre, 2f, 6f) * UnitsPerMetre)
                {
                    _challengedFor = nearest.Id == _challenger ? _challengedFor + Time.unscaledDeltaTime : 0f;
                    _challenger = nearest.Id;
                    if (_challengedFor >= ChangeAfter)
                        next = nearest;
                }
                else
                {
                    _challenger = string.Empty;
                }
            }

            _wasFixed = isFixed;
            _focus = next;
            string id = next != null ? next.Id : string.Empty;
            if (id != _focusId)
                _challenger = string.Empty;
            _focusId = id;
        }

        /// <summary>The flare exit costs something, so the needle leaves it alone until the player is there or has lit it.</summary>
        private static bool IsFree(ExtractionPointInfo exit)
        {
            return exit.Kind != ExtractionPointKind.ConditionalShortcut || exit.IsActiveSignal;
        }

        private ExtractionPointInfo Nearest(bool inside)
        {
            ExtractionPointInfo best = null;
            foreach (ExtractionPointInfo one in _exits)
            {
                if ((inside ? one.PlayerInsideZone : IsFree(one)) && (best == null || one.DistanceFromPlayer < best.DistanceFromPlayer))
                    best = one;
            }

            return best;
        }

        // ---- Bearings ----

        private void Aim(string id, float bearing, float distance)
        {
            Track track;
            float metres = distance / UnitsPerMetre;
            if (!_tracks.TryGetValue(id, out track))
                _tracks[id] = track = new Track { Angle = bearing, Target = bearing, Metres = metres };
            track.Seen = true;
            // On top of it there is no direction.
            if (metres > 0.1f)
                track.Target = bearing;
            if (Mathf.Abs(metres - track.Metres) > Jump)
                track.Angle = track.Target;
            else
                track.Angle += Mathf.DeltaAngle(track.Angle, track.Target) * (1f - Mathf.Exp(-Time.unscaledDeltaTime / Follow));
            track.Metres = metres;
        }

        // ---- Picture ----

        private void Draw()
        {
            _taken.Clear();
            _room.Clear();
            bool here = _focus != null && _focus.PlayerInsideZone, called = _focus != null && _focus.IsActiveSignal, points = _focus != null && !here;
            Show(_needle, points);
            Show(_tip, points);
            _pin.texture = PartOf(!here ? "pin" : called ? "called_here" : "arrived");
            _pin.rectTransform.sizeDelta = new Vector2(_pin.texture.width, _pin.texture.height);
            if (points)
            {
                float angle = _tracks[_focus.Id].Angle;
                _needle.texture = PartOf(called ? "called_needle" : "needle");
                _tip.texture = PartOf(called ? "called" : _focus.DistanceFromPlayer / UnitsPerMetre < Near ? "near" : "focus");
                Put(_needle, 0f, 0f, angle);
                Vector2 end = On(angle, Rim);
                Put(_tip, end.x, end.y, angle);
                Take(end, 20f);
            }

            Show(_crate, _cache != null);
            if (_cache != null)
            {
                _crate.texture = PartOf(string.IsNullOrEmpty(_cache.TakenBy) ? "cache" : "looted");
                Vector2 at;
                TryPlace(_tracks[CacheKey + _cache.WorldX + "|" + _cache.WorldZ].Angle, 20f, out at);
                Put(_crate, at.x, at.y, 0f);
                Take(at, 20f);
            }

            int used = 0;
            foreach (ExtractionPointInfo exit in _exits)
            {
                if (exit == _focus)
                    continue;
                Vector2 at;
                float angle = _tracks[exit.Id].Angle;
                if (!TryPlace(angle, 14f, out at))
                    at = On(angle, Rim - DoubleRing);
                if (used == _rings.Count)
                    _rings.Add(Part(_ringRoot, "exit"));
                Put(_rings[used], at.x, at.y, 0f);
                _rings[used].color = IsFree(exit) ? Color.white : FlareRing;
                Show(_rings[used++], true);
                Take(at, 14f);
            }

            for (; used < _rings.Count; used++)
                Show(_rings[used], false);
        }

        /// <summary>Further in along the same bearing when the rim is taken.</summary>
        private bool TryPlace(float angle, float room, out Vector2 at)
        {
            foreach (float radius in Radii)
            {
                at = On(angle, radius);
                bool free = true;
                for (int i = 0; free && i < _taken.Count; i++)
                    free = Vector2.Distance(at, _taken[i]) >= Mathf.Max(room, _room[i]);
                if (free)
                    return true;
            }

            at = On(angle, Radii[Radii.Length - 1]);
            return false;
        }

        private void Take(Vector2 at, float room)
        {
            _taken.Add(at);
            _room.Add(room);
        }

        private static Vector2 On(float bearing, float radius)
        {
            float angle = bearing * Mathf.Deg2Rad;
            return new Vector2(Mathf.Round(Mathf.Sin(angle) * radius), Mathf.Round(-Mathf.Cos(angle) * radius));
        }

        private static void Put(RawImage part, float x, float y, float bearing)
        {
            // The middle of a pixel, not its corner.
            part.rectTransform.anchoredPosition = new Vector2(x + 0.5f, -y - 0.5f);
            part.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -bearing);
        }

        private static void Show(Component part, bool shown)
        {
            if (part.gameObject.activeSelf != shown)
                part.gameObject.SetActive(shown);
        }

        private static RawImage Part(Transform parent, string name)
        {
            RawImage image = SovietUiStyle.NewRect(name, parent).gameObject.AddComponent<RawImage>();
            image.texture = PartOf(name);
            image.raycastTarget = false;
            RectTransform rect = image.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(image.texture.width, image.texture.height);
            Put(image, 0f, 0f, 0f);
            return image;
        }

        private static Texture2D PartOf(string name)
        {
            Texture2D texture;
            if (Parts.TryGetValue(name, out texture) && texture != null)
                return texture;
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "ExtractionCompass_" + name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            string file = Path.Combine(PluginServices.PluginDirectory, "content", "art", "compass_" + name + ".png");
            try
            {
                texture.LoadImage(File.ReadAllBytes(file));
            }
            catch (IOException ex)
            {
                PluginServices.Diagnostics?.LogWarning("Hud: " + file + " is missing: " + ex.Message);
            }

            return Parts[name] = texture;
        }
    }
}
