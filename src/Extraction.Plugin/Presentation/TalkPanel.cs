using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>A single leaf of the journal showing who somebody is and what can be asked of him.</summary>
    internal sealed class TalkPanel : PaperPanel
    {
        private const float LeafX = 639f;
        private const float LeafY = 60f;
        private const float Left = 700f;
        private const float Right = 1220f;
        private const float ColumnWidth = Right - Left;
        private const float SwatchX = 696f;
        private const float SwatchY = 116f;
        private const float NameWithSwatchX = 794f;
        private const float TitleY = 154f;
        private const float CreditsY = 147f;
        private const float TitleRuleY = 172f;
        private const float InfoStep = 42f;
        private const float HeaderCap = 426f;
        private const float RollX = 688f;
        private const float RollWidth = 544f;
        private const float RollBottom = 988f;
        private const float RollGap = 20f;
        private const float FirstHeadingGap = 66f;
        private const float SectionExtraGap = 22f;
        private const float FitBottom = 964f;
        private const float MaxPitch = 68f;
        private const float MinPitch = 54f;
        private const float WrapStep = 36f;
        private const float FocusWrapStep = 44f;
        private const float ColGap = 20f;
        private const float ItemCenterX = 723f;
        private const float ItemVerbX = 762f;
        private const float ItemRoom = 46f;
        private const string OptionPrefix = "TalkOpt_";

        private static readonly float[] TitleSteps = { 3f, 2.5f, 2f, 1.875f, 1.75f };
        private static readonly float[] BodySteps = { 2f, 1.875f, 1.75f };
        private static readonly TalkSection[] SectionOrder = { TalkSection.Primary, TalkSection.Aid, TalkSection.Barter };

        private sealed class MeasuredRow
        {
            internal TalkOption Option;
            internal bool HasIcon;
            internal float VerbX;
            internal float Size;
            internal List<string> LeftLines = new List<string>();
            internal List<string> RightLines = new List<string>();
            internal float RightSize;
            internal bool Stacked;
            internal float ExtraHeight;
        }

        private sealed class MeasuredGroup
        {
            internal string Heading;
            internal readonly List<MeasuredRow> Rows = new List<MeasuredRow>();
        }

        private readonly Action _onClose;
        private global::Character _who;
        private bool _stoodStill;
        private TalkPage _page;
        private string _firstOptionName = string.Empty;
        private readonly List<string> _enabledOrder = new List<string>();

        internal TalkPanel(Transform parent, Action onClose)
            : base(parent, "Talk", onClose)
        {
            _onClose = onClose;
        }

        protected override string FirstName
        {
            get { return _firstOptionName; }
        }

        private static EncounterDirector Director
        {
            get { return PluginServices.Encounters as EncounterDirector; }
        }

        internal void Show(global::Character who)
        {
            _who = who;
            _page = TalkPage.Main;
            _stoodStill = who.dontMoveTemporary;
            who.dontMoveTemporary = true;
            SetStatus(string.Empty, true);
            Open();
            Redraw();
        }

        internal void Hide()
        {
            if (_who != null)
                _who.dontMoveTemporary = _stoodStill;
            _who = null;
            Close();
        }

        /// <summary>He is gone, busy or angry.</summary>
        internal void Tick()
        {
            if (!IsVisible)
                return;
            Vector3 player;
            if (_who == null || Director == null || !Director.CanTalk(_who) || !RaidWorldUtil.TryGetPlayerPosition(out player)
                || RaidWorldUtil.FlatDistance(player, _who.transform.position) > EncounterDirector.TalkReach)
                _onClose();
        }

        // ---- PaperPanel ----

        protected override void DrawSheets()
        {
            Paper.SingleLeaf(Sheets, LeafX, LeafY);
        }

        protected override void Draw()
        {
            _firstOptionName = string.Empty;
            _enabledOrder.Clear();
            if (_who == null || Director == null)
                return;
            RaidEncounterIdentity identity = _who.GetComponent<RaidEncounterIdentity>();
            if (identity == null || identity.Person == null)
                return;

            List<string> overflowHeader;
            float headerBottom = DrawHeader(identity, out overflowHeader);
            DrawOptions(headerBottom, overflowHeader);
        }

        // ---- Pinned header ----

        private float DrawHeader(RaidEncounterIdentity identity, out List<string> overflowLines)
        {
            overflowLines = new List<string>();
            bool hasSwatch = !identity.IsTeammate && !identity.IsOutsider && !string.IsNullOrEmpty(identity.FactionId);
            if (hasSwatch)
                Paper.Swatch(Body, identity.FactionId, SwatchX, SwatchY, 82, 40);

            float nameX = hasSwatch ? NameWithSwatchX : Left;
            string name = identity.Person.Name ?? string.Empty;
            string credits = identity.IsTeammate ? string.Empty : Director.CreditsLeft + " CR";
            float creditsW = credits.Length > 0 ? Writing.WidthOf(credits, Paper.Body) : 0f;
            float titleAvail = Right - nameX - (creditsW > 0f ? creditsW + ColGap : 0f);
            float titleSize = Array.Find(TitleSteps, step => Writing.WidthOf(name, step) <= titleAvail);
            float ruleY = TitleRuleY;

            if (titleSize > 0f)
            {
                Paper.Write(Body, nameX, TitleY, name, titleSize, Paper.Ink, Side.Left);
                if (credits.Length > 0)
                    Paper.Write(Body, Right, CreditsY, credits, Paper.Body, Paper.Ink, Side.Right);
            }
            else
            {
                List<string> wrappedName = WrapText(name, Paper.Body, Right - nameX);
                float ny = TitleY;
                for (int i = 0; i < wrappedName.Count; i++)
                {
                    Paper.Write(Body, nameX, ny, wrappedName[i], Paper.Body, Paper.Ink, Side.Left);
                    if (i < wrappedName.Count - 1)
                        ny += InfoStep;
                }
                if (credits.Length > 0)
                {
                    ny += InfoStep;
                    Paper.Write(Body, Right, ny, credits, Paper.Body, Paper.Ink, Side.Right);
                }
                ruleY = ny + 18f;
            }

            Paper.Rule(Body, Left - 1f, ruleY, ColumnWidth + 1f);

            // Side line (baseline 216 normally), split at " / REP " when present.
            float y = ruleY + 44f;
            string side = Director.SideOf(_who);
            const string repSep = " / REP ";
            int split = side.IndexOf(repSep, StringComparison.Ordinal);
            if (split > 0)
            {
                string leftPart = side.Substring(0, split);
                string rightPart = "REP " + side.Substring(split + repSep.Length);
                y = DrawHeaderPair(y, leftPart, rightPart, Paper.Ink);
            }
            else
            {
                y = DrawHeaderLine(y, side, Paper.Ink);
            }

            // Collect optional context & state lines.
            List<string> detailLines = new List<string>();
            string context = Director.ContextOf(_who);
            if (context.Length > 0)
                detailLines.AddRange(WrapHeaderDetail(context));
            string state = EncounterDirector.StateOf(_who);
            if (state.Length > 0)
                detailLines.AddRange(WrapHeaderDetail(state));
            string mateTraits = EncounterDirector.MateTraitsOf(_who);
            if (mateTraits.Length > 0)
                detailLines.AddRange(WrapHeaderDetail(mateTraits));

            foreach (string line in detailLines)
            {
                if (y + InfoStep > HeaderCap)
                {
                    overflowLines.Add(line);
                    continue;
                }
                y += InfoStep;
                Paper.WriteFit(Body, Left, y, line, Paper.Body, Paper.Grey, Side.Left, ColumnWidth);
            }

            return y;
        }

        private float DrawHeaderPair(float y, string left, string right, Color color)
        {
            foreach (float step in BodySteps)
            {
                if (Writing.WidthOf(left, step) + ColGap + Writing.WidthOf(right, step) <= ColumnWidth)
                {
                    Paper.Write(Body, Left, y, left, step, color, Side.Left);
                    Paper.Write(Body, Right, y, right, step, color, Side.Right);
                    return y;
                }
            }

            Paper.WriteFit(Body, Left, y, left, Paper.Body, color, Side.Left, ColumnWidth);
            y += WrapStep;
            Paper.WriteFit(Body, Right, y, right, Paper.Body, color, Side.Right, ColumnWidth);
            return y;
        }

        private float DrawHeaderLine(float y, string text, Color color)
        {
            float size = Array.Find(BodySteps, step => Writing.WidthOf(text, step) <= ColumnWidth);
            if (size > 0f)
            {
                Paper.Write(Body, Left, y, text, size, color, Side.Left);
                return y;
            }
            List<string> lines = WrapHeaderDetail(text);
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    y += InfoStep;
                Paper.WriteFit(Body, Left, y, lines[i], Paper.Body, color, Side.Left, ColumnWidth);
            }
            return y;
        }

        private static List<string> WrapHeaderDetail(string text)
        {
            if (Writing.WidthOf(text, Paper.Body) <= ColumnWidth)
                return new List<string> { text };
            float shrunk = Array.Find(BodySteps, step => Writing.WidthOf(text, step) <= ColumnWidth);
            if (shrunk > 0f)
                return new List<string> { text };

            // Prefer splitting at " / " or ", " boundaries before plain words.
            List<string> result = new List<string>();
            string current = string.Empty;
            string[] segments = text.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in segments)
            {
                string candidate = current.Length == 0 ? segment : current + " / " + segment;
                if (current.Length > 0 && Writing.WidthOf(candidate, Paper.Body) > ColumnWidth)
                {
                    result.Add(current);
                    current = segment;
                }
                else
                {
                    current = candidate;
                }
            }
            if (current.Length > 0)
                result.Add(current);

            List<string> finalLines = new List<string>();
            foreach (string part in result)
            {
                if (Writing.WidthOf(part, Paper.Body) <= ColumnWidth)
                    finalLines.Add(part);
                else
                    finalLines.AddRange(WrapText(part, Paper.Body, ColumnWidth));
            }
            return finalLines;
        }

        // ---- Scrollable sections & options ----

        private void DrawOptions(float headerBottom, List<string> overflowHeader)
        {
            float rollTop = headerBottom + RollGap;
            float rollHeight = Mathf.Max(120f, RollBottom - rollTop);
            RectTransform content = Roll("TalkOptions", RollX, rollTop, RollWidth, rollHeight);

            float y = headerBottom + FirstHeadingGap;
            if (overflowHeader.Count > 0)
            {
                float oy = headerBottom + InfoStep;
                foreach (string extra in overflowHeader)
                {
                    Paper.WriteFit(content, Left - RollX, oy - rollTop, extra, Paper.Body, Paper.Grey, Side.Left, ColumnWidth);
                    oy += InfoStep;
                }
                y = oy + (FirstHeadingGap - InfoStep);
            }

            // Nobody has to be won over twice.
            if (_page == TalkPage.Give && _who.GetComponent<RaidEncounterIdentity>().IsFriend)
                _page = TalkPage.Main;
            List<TalkOption> raw = Director.TalkOptions(_who, _page);
            List<MeasuredGroup> groups = new List<MeasuredGroup>();
            foreach (TalkSection section in SectionOrder)
            {
                List<TalkOption> items = raw.FindAll(o => o.Section == section);
                if (items.Count == 0)
                    continue;
                MeasuredGroup group = new MeasuredGroup { Heading = Director.SectionTitle(_who, section, _page) };
                foreach (TalkOption opt in items)
                    group.Rows.Add(MeasureRow(opt));
                groups.Add(group);
            }

            if (groups.Count == 0)
            {
                Paper.SetHeight(content, rollHeight);
                return;
            }

            int totalOptions = groups.Sum(g => g.Rows.Count);
            int groupCount = groups.Count;
            int stepCount = totalOptions + groupCount - 1;
            float extraWrap = groups.Sum(g => g.Rows.Sum(r => r.ExtraHeight));

            float pitch = MinPitch;
            for (float candidate = MaxPitch; candidate >= MinPitch; candidate -= 2f)
            {
                if (y + stepCount * candidate + SectionExtraGap * (groupCount - 1) + extraWrap <= FitBottom)
                {
                    pitch = candidate;
                    break;
                }
            }

            float lastBaseline = y;
            for (int gi = 0; gi < groups.Count; gi++)
            {
                MeasuredGroup group = groups[gi];
                if (gi > 0)
                    y += pitch + SectionExtraGap;

                // Section caption with horizontal rule extending to x1220.
                Paper.Write(content, Left - RollX, y - rollTop, group.Heading, Paper.Body, Paper.Grey, Side.Left);
                float captionW = Writing.WidthOf(group.Heading, Paper.Body);
                float ruleStart = Left + captionW + ColGap;
                if (ruleStart < Right - 10f)
                    Paper.Rule(content, ruleStart - RollX, y - 12f - rollTop, Right - ruleStart);

                foreach (MeasuredRow row in group.Rows)
                {
                    y += pitch;
                    y = DrawRow(content, row, y, rollTop);
                    lastBaseline = y;
                }
            }

            Paper.SetHeight(content, Mathf.Max(rollHeight, lastBaseline + 24f - rollTop));
        }

        private static MeasuredRow MeasureRow(TalkOption option)
        {
            bool hasIcon = !string.IsNullOrEmpty(option.ItemTypeId);
            float verbX = hasIcon ? ItemVerbX : Left;
            float room = Right - verbX;
            string left = option.Label ?? string.Empty;
            string right = option.Note ?? string.Empty;
            bool interactive = option.Enabled && !option.IsActive;

            MeasuredRow row = new MeasuredRow
            {
                Option = option,
                HasIcon = hasIcon,
                VerbX = verbX
            };

            if (right.Length == 0)
            {
                float size = Array.Find(BodySteps, step => Writing.WidthOf(left, step) <= room);
                if (size > 0f)
                {
                    row.Size = size;
                    row.LeftLines.Add(left);
                    return row;
                }
            }
            else
            {
                foreach (float step in BodySteps)
                {
                    if (Writing.WidthOf(left, step) + ColGap + Writing.WidthOf(right, step) <= room)
                    {
                        row.Size = step;
                        row.RightSize = step;
                        row.LeftLines.Add(left);
                        row.RightLines.Add(right);
                        return row;
                    }
                }
            }

            // Stack right value below left label, wrapping either side if still wider than room.
            row.Stacked = right.Length > 0;
            float leftSize = Array.Find(BodySteps, step => Writing.WidthOf(left, step) <= room);
            if (leftSize > 0f)
            {
                row.Size = leftSize;
                row.LeftLines.Add(left);
            }
            else
            {
                row.Size = Paper.Body;
                row.LeftLines.AddRange(WrapText(left, Paper.Body, room));
            }

            float extra = (row.LeftLines.Count - 1) * WrapStep;
            if (right.Length > 0)
            {
                float rightSize = Array.Find(BodySteps, step => Writing.WidthOf(right, step) <= room);
                if (rightSize > 0f)
                {
                    row.RightSize = rightSize;
                    row.RightLines.Add(right);
                }
                else
                {
                    row.RightSize = Paper.Body;
                    row.RightLines.AddRange(WrapText(right, Paper.Body, room));
                }
                extra += (interactive ? FocusWrapStep : WrapStep) + (row.RightLines.Count - 1) * WrapStep;
            }

            row.ExtraHeight = extra;
            return row;
        }

        private float DrawRow(RectTransform content, MeasuredRow row, float firstY, float rollTop)
        {
            TalkOption option = row.Option;
            bool interactive = option.Enabled && !option.IsActive;
            Color leftColor = option.IsActive ? Paper.Ink : !option.Enabled ? Paper.Grey : option.IsChoice ? Paper.Ink : Paper.Red;
            Color rightColor = option.IsActive || option.Enabled ? Paper.Ink : Paper.Grey;

            if (row.HasIcon)
                Paper.Item(content, option.ItemTypeId, ItemCenterX - RollX, firstY - 12f - rollTop, ItemRoom);

            float y = firstY;
            float localX = row.VerbX - RollX;

            if (interactive)
            {
                string buttonName = OptionPrefix + option.Id;
                if (_firstOptionName.Length == 0)
                    _firstOptionName = buttonName;
                _enabledOrder.Add(buttonName);

                float maxW = 0f;
                for (int i = 0; i < row.LeftLines.Count; i++)
                    maxW = Mathf.Max(maxW, Writing.WidthOf(row.LeftLines[i], row.Size));
                float lastLineY = firstY + (row.LeftLines.Count - 1) * WrapStep;
                float lastLineW = Writing.WidthOf(row.LeftLines[row.LeftLines.Count - 1], row.Size);
                float totalH = 44f + (row.LeftLines.Count - 1) * WrapStep;

                InkButton zone = Paper.Zone(
                    content, buttonName,
                    localX - 10f, firstY - rollTop - 33f, maxW + 20f, totalH,
                    localX, lastLineY - rollTop + 11f, lastLineW,
                    () => Choose(option));

                for (int i = 0; i < row.LeftLines.Count; i++)
                {
                    float ly = firstY + i * WrapStep;
                    float lw = Writing.WidthOf(row.LeftLines[i], row.Size);
                    Paper.Underline(zone.transform, 10f, 40f + i * WrapStep, lw, leftColor);
                    Paper.Write(content, localX, ly - rollTop, row.LeftLines[i], row.Size, leftColor, Side.Left);
                }

                y = lastLineY;
            }
            else
            {
                for (int i = 0; i < row.LeftLines.Count; i++)
                {
                    float ly = firstY + i * WrapStep;
                    Paper.Write(content, localX, ly - rollTop, row.LeftLines[i], row.Size, leftColor, Side.Left);
                }
                y = firstY + (row.LeftLines.Count - 1) * WrapStep;
            }

            if (row.RightLines.Count > 0)
            {
                if (!row.Stacked)
                {
                    Paper.Write(content, Right - RollX, firstY - rollTop, row.RightLines[0], row.RightSize, rightColor, Side.Right);
                }
                else
                {
                    y += interactive ? FocusWrapStep : WrapStep;
                    for (int i = 0; i < row.RightLines.Count; i++)
                    {
                        if (i > 0)
                            y += WrapStep;
                        Paper.Write(content, Right - RollX, y - rollTop, row.RightLines[i], row.RightSize, rightColor, Side.Right);
                    }
                }
            }

            return y;
        }

        private static List<string> WrapText(string text, float size, float maxWidth)
        {
            List<string> lines = Paper.Wrap(text, size, maxWidth);
            List<string> safe = new List<string>();
            foreach (string line in lines)
            {
                if (Writing.WidthOf(line, size) <= maxWidth)
                {
                    safe.Add(line);
                    continue;
                }
                // Break unbroken long tokens at glyph boundaries without dropping characters.
                string chunk = string.Empty;
                foreach (char ch in line)
                {
                    string next = chunk + ch;
                    if (chunk.Length > 0 && Writing.WidthOf(next, size) > maxWidth)
                    {
                        safe.Add(chunk);
                        chunk = ch.ToString();
                    }
                    else
                    {
                        chunk = next;
                    }
                }
                if (chunk.Length > 0)
                    safe.Add(chunk);
            }
            return safe.Count > 0 ? safe : new List<string> { text ?? string.Empty };
        }

        // ---- Action handling ----

        private void Choose(TalkOption option)
        {
            if (_who == null || Director == null || !Director.CanTalk(_who))
            {
                _onClose();
                return;
            }

            if (option.Opens.HasValue)
            {
                _page = option.Opens.Value;
                SetStatus(string.Empty, true);
                Redraw();
                if (EventSystem.current != null && UiInput.ControllerMode)
                    EventSystem.current.SetSelectedGameObject(FirstSelected);
                return;
            }

            string clickedName = OptionPrefix + option.Id;
            int priorIndex = _enabledOrder.IndexOf(clickedName);
            List<string> priorOrder = new List<string>(_enabledOrder);

            string feedback = option.Run != null ? option.Run() : string.Empty;
            if (option.Closes || _who == null || !Director.CanTalk(_who))
            {
                _onClose();
                return;
            }

            bool ok = !IsFailureStatus(feedback);
            SetStatus(feedback, ok);
            Redraw();

            // Preserve focus if the clicked option is still enabled; otherwise step to the next enabled option, preceding, or close.
            EventSystem events = EventSystem.current;
            if (events != null && (UiInput.ControllerMode || events.currentSelectedGameObject != null))
            {
                InkButton target = Find(clickedName);
                if (target == null && priorIndex >= 0)
                {
                    for (int i = priorIndex + 1; i < priorOrder.Count && target == null; i++)
                        target = Find(priorOrder[i]);
                    for (int i = priorIndex - 1; i >= 0 && target == null; i--)
                        target = Find(priorOrder[i]);
                }
                events.SetSelectedGameObject(target != null ? target.gameObject : FirstSelected);
            }
        }

        private static bool IsFailureStatus(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;
            return text.StartsWith("NEEDS ", StringComparison.Ordinal)
                || text.StartsWith("NO ", StringComparison.Ordinal)
                || text.StartsWith("REP ", StringComparison.Ordinal)
                || text.StartsWith("1 PER ", StringComparison.Ordinal)
                || text.StartsWith("RIVAL", StringComparison.Ordinal)
                || text.StartsWith("REFUSED", StringComparison.Ordinal)
                || text == "SOLD"
                || text == "FAILED"
                || text == "NOTHING NEW";
        }
    }
}
