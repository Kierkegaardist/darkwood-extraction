using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>In the world: who is who, where they have been sent, whom they attack, and where someone is down.</summary>
    internal sealed class SquadMarks
    {
        private const int MaxMen = 6;
        private const float TagBelow = 34f;
        private const float TagWidth = 96f;
        private const float EdgeMargin = 46f;
        private const float BarWidth = 44f;
        private const float LineHeight = 15f;
        /// <summary>Someone who is almost there needs no mark.</summary>
        private const float SpotDistance = 70f;

        private sealed class Mark
        {
            internal RectTransform Tag;
            internal Text Name;
            internal RectTransform Bar;
            internal RectTransform Spot;
            internal Image SpotFill;
            internal Text SpotName;
        }

        private sealed class Step
        {
            internal RectTransform Spot;
            internal Image Fill;
            internal Text Name;
            internal Image Line;
            internal Image Look;
        }

        private readonly List<Step> _steps = new List<Step>();
        private const int MaxContacts = 8;
        private const float ContactAbove = 34f;
        private const float HotbarMargin = 135f;
        /// <summary>Below the clock and the compass.</summary>
        private const float ClockMargin = 100f;

        private readonly RectTransform[] _contacts = new RectTransform[MaxContacts];
        private readonly RectTransform _canvas;
        private readonly GameObject _root;
        private readonly Mark[] _marks = new Mark[MaxMen];
        private readonly List<Vector2> _taken = new List<Vector2>();

        internal SquadMarks(Transform canvas)
        {
            _canvas = (RectTransform)canvas;
            var root = SovietUiStyle.NewRect("SquadMarks", canvas);
            root.anchorMin = root.anchorMax = root.pivot = Vector2.zero;
            root.anchoredPosition = Vector2.zero;
            root.sizeDelta = Vector2.zero;
            _root = root.gameObject;
            for (var i = 0; i < MaxMen; i++)
            {
                var mark = new Mark { Tag = Point("Tag", root), Spot = Point("Spot", root) };
                mark.Name = Label(mark.Tag, 11, 0f);
                mark.Bar = SovietUiStyle.CreateProgressBar("Health", mark.Tag, SovietUiStyle.SurfaceInset, SovietUiStyle.BloodBright);
                Center(mark.Bar, 0f, -10f, BarWidth, 3f);
                var rim = SovietUiStyle.CreatePanel("Rim", mark.Spot, SovietUiStyle.SurfaceDeep, false);
                Center(rim.rectTransform, 0f, 0f, 15f, 15f);
                rim.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
                mark.SpotFill = SovietUiStyle.CreatePanel("Fill", mark.Spot, SovietUiStyle.Ember, false);
                Center(mark.SpotFill.rectTransform, 0f, 0f, 9f, 9f);
                mark.SpotFill.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
                mark.SpotName = Label(mark.Spot, 10, -17f);
                _marks[i] = mark;
            }
            for (var i = 0; i < MaxContacts; i++)
            {
                _contacts[i] = Point("Contact", root);
                var rim = SovietUiStyle.CreatePanel("Rim", _contacts[i], SovietUiStyle.SurfaceDeep, false);
                Center(rim.rectTransform, 0f, 0f, 15f, 15f);
                rim.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
                var fill = SovietUiStyle.CreatePanel("Fill", _contacts[i], SovietUiStyle.BloodBright, false);
                Center(fill.rectTransform, 0f, 0f, 9f, 9f);
                fill.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
                Label(_contacts[i], 10, -17f).text = "CONTACT";
            }
            _root.SetActive(false);
        }

        private static RectTransform Point(string name, Transform parent)
        {
            var rect = SovietUiStyle.NewRect(name, parent);
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = Vector2.zero;
            return rect;
        }

        private static void Center(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static Text Label(Transform parent, int size, float y)
        {
            var text = SovietUiStyle.CreateText("Text", parent, string.Empty, size, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.AddOutline(text);
            Center(text.rectTransform, 0f, y, TagWidth * 2f, 16f);
            return text;
        }

        internal void Tick(bool visible)
        {
            var team = PluginServices.Team;
            var men = team?.Mates;
            var security = (PluginServices.SiegeDirector as Hideout.HideoutSiegeDirector)?.Security;
            var thirdEye = PluginServices.ActiveSkills != null && PluginServices.ActiveSkills.IsThirdEyeActive
                ? PluginServices.ActiveSkills.ThirdEyeContacts
                : null;
            var hasThirdEye = thirdEye != null && thirdEye.Count > 0;
            var camera = visible && ((men != null && men.Count > 0) || (security != null && security.IsWatching) || hasThirdEye || MarkedMen.All().Count > 0) && CamMain.Instance != null
                ? CamMain.Instance.GetComponent<Camera>()
                : null;
            if (_root.activeSelf != (camera != null))
                _root.SetActive(camera != null);
            if (camera == null)
                return;
            _taken.Clear();
            if (men != null)
            {
                for (var i = 0; i < MaxMen; i++)
                {
                    var mate = i < men.Count ? men[i] : null;
                    var shows = mate != null && mate.IsUp && !mate.Lying;
                    Show(_marks[i].Tag, shows && PlaceTag(_marks[i], mate, team.Selected == mate, camera));
                    Show(_marks[i].Spot, shows && !mate.Down && PlaceSpot(_marks[i], mate, men, i, camera));
                }
                PlacePlans(men, team.Selected, camera);
            }
            var used = 0;
            var seen = new HashSet<Character>();
            if (team != null)
            {
                foreach (var enemy in team.Contacts())
                {
                    if (enemy == null || !seen.Add(enemy))
                        continue;
                    if (used < MaxContacts && PlaceContact(_contacts[used], enemy.transform.position, camera, security != null && security.Sees(enemy) || TeamDirector.IsHiddenFromPlayer(enemy)))
                        used++;
                }
            }
            if (thirdEye != null)
            {
                foreach (var enemy in thirdEye)
                {
                    if (enemy == null || !enemy.alive || !seen.Add(enemy))
                        continue;
                    if (used < MaxContacts && PlaceContact(_contacts[used], enemy.transform.position, camera, true))
                        used++;
                }
            }
            foreach (var enemy in MarkedMen.All())
            {
                if (seen.Add(enemy) && used < MaxContacts && PlaceContact(_contacts[used], enemy.transform.position, camera, true))
                    used++;
            }
            for (var i = 0; i < MaxContacts; i++)
                Show(_contacts[i], i < used);
        }

        /// <summary>Every step of every plan, with a line from one to the next.</summary>
        private void PlacePlans(IReadOnlyList<TeamMate> men, TeamMate selected, Camera camera)
        {
            var used = 0;
            foreach (var mate in men)
            {
                if (mate == null || !mate.IsUp || mate.Down || mate.Steps.Count == 0)
                    continue;
                var going = mate.RunsPlan && mate.Order != MateOrder.Hold;
                var from = OnCanvas(camera, !going ? mate.transform.position : mate.Order == MateOrder.Attack && mate.Victim != null ? mate.Victim.transform.position : mate.Spot);
                for (var i = 0; i < mate.Steps.Count; i++)
                {
                    if (used == _steps.Count)
                        _steps.Add(CreateStep());
                    var step = mate.Steps[i];
                    var mark = _steps[used++];
                    var at = OnCanvas(camera, step.At);
                    var color = step.Kind == StepKind.Attack ? SovietUiStyle.BloodBright : step.Kind == StepKind.Search ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
                    var strength = selected == null || selected == mate ? 1f : 0.45f;
                    mark.Spot.anchoredPosition = at;
                    mark.Fill.color = SovietUiStyle.Alpha(color, strength);
                    mark.Line.color = SovietUiStyle.Alpha(color, strength * 0.55f);
                    var way = at - from;
                    mark.Line.rectTransform.anchoredPosition = from;
                    mark.Line.rectTransform.sizeDelta = new Vector2(way.magnitude, 2f);
                    mark.Line.rectTransform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(way.y, way.x) * Mathf.Rad2Deg);
                    Set(mark.Name, (i + 1) + "  " + mate.Person.Name + (step.Wait == PlanWait.All ? "  \u2022  ALL" : step.Wait == PlanWait.Signal ? "  \u2022  SIGNAL" : string.Empty));
                    if (step.Fire.HasValue)
                        Set(mark.Name, mark.Name.text + "  \u2022  " + SquadHud.FireText(step.Fire));
                    mark.Name.color = SovietUiStyle.Alpha(SovietUiStyle.Bone, strength);
                    Show(mark.Look.rectTransform, step.Looks);
                    if (step.Looks)
                    {
                        var look = OnCanvas(camera, step.Point + step.View.normalized * 60f) - at;
                        mark.Look.color = SovietUiStyle.Alpha(SovietUiStyle.Bone, strength);
                        mark.Look.rectTransform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(look.y, look.x) * Mathf.Rad2Deg);
                    }
                    from = at;
                }
            }
            for (var i = 0; i < _steps.Count; i++)
            {
                Show(_steps[i].Spot, i < used);
                Show(_steps[i].Line.rectTransform, i < used);
            }
        }

        private Step CreateStep()
        {
            var step = new Step { Line = SovietUiStyle.CreatePanel("Way", _root.transform, SovietUiStyle.Ember, false), Spot = Point("Step", _root.transform) };
            var line = step.Line.rectTransform;
            line.anchorMin = line.anchorMax = Vector2.zero;
            line.pivot = new Vector2(0f, 0.5f);
            line.SetAsFirstSibling();
            var rim = SovietUiStyle.CreatePanel("Rim", step.Spot, SovietUiStyle.SurfaceDeep, false);
            Center(rim.rectTransform, 0f, 0f, 15f, 15f);
            rim.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            step.Fill = SovietUiStyle.CreatePanel("Fill", step.Spot, SovietUiStyle.Ember, false);
            Center(step.Fill.rectTransform, 0f, 0f, 9f, 9f);
            step.Fill.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            step.Name = Label(step.Spot, 10, -17f);
            step.Name.rectTransform.sizeDelta = new Vector2(TagWidth * 4f, 16f);
            step.Look = SovietUiStyle.CreatePanel("Look", step.Spot, SovietUiStyle.Bone, false);
            Center(step.Look.rectTransform, 0f, 0f, 34f, 3f);
            step.Look.rectTransform.pivot = new Vector2(0f, 0.5f);
            step.Look.rectTransform.SetAsFirstSibling();
            return step;
        }

        private static void Show(RectTransform rect, bool on)
        {
            if (rect.gameObject.activeSelf != on)
                rect.gameObject.SetActive(on);
        }

        private Vector2 OnCanvas(Camera camera, Vector3 at)
        {
            Vector2 screen = camera.WorldToScreenPoint(at);
            return screen / (_canvas.localScale.x > 0f ? _canvas.localScale.x : 1f);
        }

        /// <summary>For an enemy off the screen, as the men shout where he is. One that a device sees is marked on the screen as well.</summary>
        private bool PlaceContact(RectTransform mark, Vector3 enemy, Camera camera, bool onScreen)
        {
            var at = OnCanvas(camera, enemy);
            var size = _canvas.rect.size;
            if (at.x > 0f && at.x < size.x && at.y > 0f && at.y < size.y)
            {
                mark.anchoredPosition = at + new Vector2(0f, ContactAbove);
                Name(mark, false);
                return onScreen;
            }
            Name(mark, true);
            // Health and hotbar are at the upper left.
            var left = at.y > size.y * 0.5f ? HotbarMargin : EdgeMargin;
            mark.anchoredPosition = new Vector2(Mathf.Clamp(at.x, left, size.x - EdgeMargin), Mathf.Clamp(at.y, EdgeMargin, size.y - ClockMargin));
            return true;
        }

        private static void Name(RectTransform mark, bool visible)
        {
            mark.GetComponentInChildren<Text>(true).enabled = visible;
        }

        private bool PlaceTag(Mark mark, TeamMate mate, bool selected, Camera camera)
        {
            var at = OnCanvas(camera, mate.transform.position) - new Vector2(0f, TagBelow);
            var size = _canvas.rect.size;
            var inside = at.x > 0f && at.x < size.x && at.y > 0f && at.y < size.y;
            // Someone who bleeds to death is shown at the edge of the screen too.
            if (!inside && (!mate.Down || mate.Missing))
                return false;
            at = new Vector2(Mathf.Clamp(at.x, EdgeMargin, size.x - EdgeMargin), Mathf.Clamp(at.y, EdgeMargin, size.y - EdgeMargin));
            // One below the other where men stand close together.
            for (var tries = 0; tries < MaxMen && _taken.Exists(t => Mathf.Abs(t.x - at.x) < TagWidth && Mathf.Abs(t.y - at.y) < LineHeight); tries++)
                at.y = _taken.FindAll(t => Mathf.Abs(t.x - at.x) < TagWidth && Mathf.Abs(t.y - at.y) < LineHeight).ConvertAll(t => t.y).ToArray().Min() - LineHeight;
            _taken.Add(at);
            mark.Tag.anchoredPosition = at;
            // Who is who shows under the pointer. A name only for who bleeds to death and who is picked for orders.
            Set(mark.Name, mate.Down ? mate.Person.Name + "  " + mate.StateText : selected ? mate.Person.Name : string.Empty);
            mark.Name.color = mate.Down ? SovietUiStyle.BloodBright : selected ? SovietUiStyle.Ember : SovietUiStyle.Alpha(SovietUiStyle.Bone, 0.7f);
            var health = mate.Character.health / Mathf.Max(1f, mate.Character.maxHealth);
            Show(mark.Bar, !mate.Down && health < 0.99f);
            SovietUiStyle.SetProgress(mark.Bar, health);
            return true;
        }

        private bool PlaceSpot(Mark mark, TeamMate mate, IReadOnlyList<TeamMate> men, int index, Camera camera)
        {
            var attacks = mate.Order == MateOrder.Attack && mate.Victim != null;
            var searches = mate.Order == MateOrder.Loot && mate.Container != null;
            if (!attacks && !searches && (mate.Order != MateOrder.Go && mate.Order != MateOrder.Hold || mate.Settled && mate.Order == MateOrder.Hold
                || RaidWorldUtil.FlatDistance(mate.transform.position, mate.Spot) < SpotDistance))
                return false;
            if (attacks)
            {
                // One mark is enough for everyone who goes after the same enemy.
                for (var i = 0; i < index; i++)
                {
                    if (men[i] != null && men[i].IsUp && men[i].Order == MateOrder.Attack && men[i].Victim == mate.Victim)
                        return false;
                }
            }
            mark.Spot.anchoredPosition = OnCanvas(camera, attacks ? mate.Victim.transform.position : searches ? mate.Container.transform.position : mate.Spot);
            mark.SpotFill.color = attacks ? SovietUiStyle.BloodBright : searches ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
            Set(mark.SpotName, attacks ? "ATTACK" : searches && mate.WorkedFor > 0f ? "SEARCH " + Mathf.RoundToInt(100f * Mathf.Clamp01(mate.WorkedFor / PluginServices.Catalog.Team.SearchSeconds)) + "%" : mate.Person.Name);
            return true;
        }

        private static void Set(Text text, string value)
        {
            if (text.text != value)
                text.text = value;
        }
    }
}
