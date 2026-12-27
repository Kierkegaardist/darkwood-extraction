using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>What the builder draws on the ground: the grid, and what the current stroke would change.</summary>
    internal sealed class BuilderOverlay
    {
        private static readonly Color GridInk = new Color(1f, 1f, 1f, 0.10f);
        private static readonly Color EdgeInk = new Color(0.8f, 0.64f, 0.42f, 0.55f);
        private static readonly Color Good = new Color(0.45f, 1f, 0.45f, 0.34f);
        private static readonly Color GoodLine = new Color(0.55f, 1f, 0.5f, 0.92f);
        private static readonly Color Bad = new Color(1f, 0.25f, 0.2f, 0.34f);
        private static readonly Color BadLine = new Color(1f, 0.3f, 0.25f, 0.92f);
        private static readonly Color OpeningInk = new Color(1f, 0.85f, 0.35f, 0.95f);
        private static readonly Color DirtFill = new Color(0.85f, 0.5f, 0.15f, 0.20f);
        private static readonly Color DirtLine = new Color(0.95f, 0.6f, 0.2f, 0.75f);
        private static readonly Color IdleLine = new Color(1f, 1f, 1f, 0.55f);
        private static readonly Color ReachFill = new Color(0.45f, 0.8f, 1f, 0.10f);
        private static readonly Color ReachLine = new Color(0.55f, 0.85f, 1f, 0.75f);
        private static readonly Color AllFill = new Color(0.55f, 0.85f, 1f, 0.15f);
        private static readonly Color AllLine = new Color(0.65f, 0.9f, 1f, 0.8f);
        private const float GridY = 0.5f;
        private const float StrokeY = 24f;

        private Material _material;
        private GameObject _grid;
        private GameObject _stroke;
        private GameObject _dirt;
        private GameObject _reach;
        private GameObject _stations;
        private GameObject _defense;
        private GameObject _compliance;
        private HideoutOpeningReport _complianceReport;
        private string _complianceKey;
        private int _dirtCount;
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly List<Color> _colors = new List<Color>();

        internal void ShowGrid(bool visible)
        {
            if (visible && _grid == null)
            {
                Begin();
                var limit = Mathf.Min(PluginServices.Catalog?.Furniture?.Structure?.MaxLine ?? 26, HideoutPlanGrid.HardLimit);
                float from = HideoutPlanGrid.ToWorld(-limit), to = HideoutPlanGrid.ToWorld(limit);
                for (var line = -limit; line <= limit; line++)
                {
                    var at = HideoutPlanGrid.ToWorld(line);
                    var edge = Math.Abs(line) == limit;
                    Quad(at - 1f, from, at + 1f, to, edge ? EdgeInk : GridInk);
                    Quad(from, at - 1f, to, at + 1f, edge ? EdgeInk : GridInk);
                }
                _grid = End("DWX_BuildGrid", GridY);
            }
            if (_grid != null && _grid.activeSelf != visible)
                _grid.SetActive(visible);
        }

        /// <summary>Hatches every spot that has to be cleaned before anything can be built there.</summary>
        internal void ShowDirt(List<HideoutMessRecord> mess)
        {
            if (_dirt != null && _dirtCount == mess.Count)
                return;
            if (_dirt != null)
                Destroy(_dirt);
            _dirt = null;
            _dirtCount = mess.Count;
            if (mess.Count == 0)
                return;
            Begin();
            const float reach = HideoutMessPolicy.Reach;
            foreach (var spot in mess)
            {
                Quad(spot.X - reach, spot.Z - reach, spot.X + reach, spot.Z + reach, DirtFill);
                Frame(Rect.MinMaxRect(spot.X - reach, spot.Z - reach, spot.X + reach, spot.Z + reach), 1.5f, DirtLine);
            }
            _dirt = End("DWX_BuildDirt", GridY);
        }

        /// <summary>Marks what makes the house invalid, or nothing.</summary>
        internal void ShowCompliance(HideoutOpeningReport report)
        {
            // The same report comes every frame until the campaign changes.
            if (_complianceKey != null && ReferenceEquals(report, _complianceReport))
                return;
            _complianceReport = report;
            var key = ComplianceKey(report);
            if (key == _complianceKey)
                return;
            _complianceKey = key;
            if (_compliance != null)
                Destroy(_compliance);
            _compliance = null;
            if (report == null || report.IsCompliant)
                return;
            Begin();
            foreach (var e in report.SolidWallSpans.SelectMany(s => s.Edges).Concat(report.FreestandingWalls))
                Wall(e.Vertical, e.Line, e.At, 1, 10f, BadLine);
            foreach (var choke in report.ChokeRooms)
            {
                foreach (var c in choke.Cells)
                    Cell(c, Bad);
                foreach (var o in choke.ChokeOpenings)
                    Wall(o.Vertical, o.Line, o.Start, HideoutPlanGrid.OpeningEdges, 14f, BadLine);
            }
            foreach (var s in report.ShieldedOpenings)
                Wall(s.Vertical, s.Line, s.Start, HideoutPlanGrid.OpeningEdges, 14f, BadLine);
            if (_vertices.Count > 0)
                _compliance = End("DWX_BuildCompliance", StrokeY - 1.5f);
        }

        /// <summary>Changes with every place that is marked. The order counts, so that opposite moves do not cancel out.</summary>
        private static string ComplianceKey(HideoutOpeningReport report)
        {
            if (report == null || report.IsCompliant)
                return "ok";
            var hash = 17L;
            void Add(int value) => hash = unchecked(hash * 1000003L + value);
            void AddEdge(bool vertical, int line, int at)
            {
                Add(vertical ? 1 : 0);
                Add(line);
                Add(at);
            }
            foreach (var span in report.SolidWallSpans)
            {
                Add(span.Edges.Count);
                foreach (var e in span.Edges)
                    AddEdge(e.Vertical, e.Line, e.At);
            }
            foreach (var e in report.FreestandingWalls)
                AddEdge(e.Vertical, e.Line, e.At);
            foreach (var choke in report.ChokeRooms)
            {
                Add(choke.Cells.Count);
                foreach (var c in choke.Cells)
                {
                    Add(c[0]);
                    Add(c[1]);
                }
                foreach (var o in choke.ChokeOpenings)
                    AddEdge(o.Vertical, o.Line, o.Start);
            }
            foreach (var o in report.ShieldedOpenings.Concat(report.Openings))
                AddEdge(o.Vertical, o.Line, o.Start);
            return report.Summary + "|" + report.SolidWallSpans.Count + "|" + report.ChokeRooms.Count + "|" + report.ShieldedOpenings.Count + "|" + report.FreestandingWalls.Count
                + "|" + report.Openings.Count + "|" + report.MainPerimeterEdges + "|" + hash;
        }

        internal void ClearStroke()
        {
            if (_stroke != null)
                Destroy(_stroke);
            _stroke = null;
            ClearReach();
        }

        private void ClearReach()
        {
            if (_reach != null)
                Destroy(_reach);
            _reach = null;
        }

        /// <summary>The area that devices work in, and lines to what they work on.</summary>
        internal void ShowReach(List<DeviceReach> devices)
        {
            ClearReach();
            if (devices.Count == 0)
                return;
            Begin();
            foreach (var device in devices)
                Reach(device, ReachFill, ReachLine, 1.5f, true);
            _reach = End("DWX_BuildReach", StrokeY - 1f);
        }

        private void Reach(DeviceReach device, Color fill, Color line, float half, bool withTargets)
        {
            var center = device.Center;
            for (var i = 0; i + 1 < device.Edge.Count; i++)
            {
                Vector3 a = device.Edge[i], b = device.Edge[i + 1];
                Corner(center, fill);
                Corner(a, fill);
                Corner(b, fill);
                Corner(b, fill);
                Line(a, b, half, line);
            }
            if (device.Edge.Count > 0 && !device.IsRound)
            {
                Line(center, device.Edge[0], half, line);
                Line(center, device.Edge[device.Edge.Count - 1], half, line);
            }
            foreach (var target in withTargets ? device.Targets : new List<Vector3>())
            {
                Line(center, target, 2f, OpeningInk);
                Frame(new Rect(target.x - 26f, target.z - 26f, 52f, 52f), 2f, OpeningInk);
            }
        }

        /// <summary>The whole defense at once, or nothing without openings. Red is open, yellow damaged or only a door, green boarded up.</summary>
        internal void ShowDefense(List<DefenseOpening> openings, List<DeviceReach> reaches, List<HideoutTrapRecord> traps)
        {
            if (_defense != null)
                Destroy(_defense);
            _defense = null;
            if (openings == null)
                return;
            Begin();
            foreach (var reach in reaches)
                Reach(reach, AllFill, AllLine, 3f, false);
            foreach (var trap in traps.Where(t => t != null))
                Ring(new Vector3(trap.WorldX, 0f, trap.WorldZ), 26f, trap.Triggered ? BadLine : OpeningInk);
            const float along = HideoutPlanGrid.OpeningEdges * HideoutPlanGrid.CellSize / 2f;
            foreach (var o in openings)
            {
                var color = o.IsOpen ? BadLine : o.IsDamaged || !o.Record.Barricaded ? OpeningInk : GoodLine;
                float x = o.Vertical ? 7f : along, z = o.Vertical ? along : 7f;
                Quad(o.X - x, o.Z - z, o.X + x, o.Z + z, color);
                if (!o.IsOpen || o.IsInside)
                    continue;
                // An arrow from outside.
                var tip = new Vector3(o.X + o.OutX * 16f, 0f, o.Z + o.OutZ * 16f);
                var back = new Vector3(o.OutX, 0f, o.OutZ);
                Line(tip, tip + back * 70f, 4f, color);
                Line(tip, tip + Quaternion.Euler(0f, 38f, 0f) * back * 32f, 4f, color);
                Line(tip, tip + Quaternion.Euler(0f, -38f, 0f) * back * 32f, 4f, color);
            }
            if (_vertices.Count > 0)
                _defense = End("DWX_BuildDefense", StrokeY - 2f);
        }

        private void Ring(Vector3 center, float radius, Color color)
        {
            const int sides = 20;
            for (var i = 0; i < sides; i++)
                Line(center + Quaternion.Euler(0f, i * 360f / sides, 0f) * Vector3.forward * radius, center + Quaternion.Euler(0f, (i + 1) * 360f / sides, 0f) * Vector3.forward * radius, 2f, color);
        }

        internal void Destroy()
        {
            ClearStroke();
            ShowStations(new List<KeyValuePair<Vector2, float>>());
            ShowDefense(null, null, null);
            if (_grid != null)
                Destroy(_grid);
            _grid = null;
            if (_dirt != null)
                Destroy(_dirt);
            _dirt = null;
            if (_compliance != null)
                Destroy(_compliance);
            _compliance = null;
            _complianceReport = null;
            _complianceKey = null;
        }

        /// <param name="outline">World rectangle that is being drawn, or an empty one.</param>
        internal void ShowStroke(HideoutPlanChange change, bool isPossible, Rect outline, bool isIdle = false)
        {
            ClearStroke();
            Begin();
            if (outline.width > 0f && outline.height > 0f)
                Frame(outline, 2.5f, isIdle ? IdleLine : isPossible ? GoodLine : BadLine);
            if (change?.Before != null && change.After != null)
                Compare(new HideoutPlanGrid(change.Before), new HideoutPlanGrid(change.After), isPossible);
            if (_vertices.Count > 0)
                _stroke = End("DWX_BuildStroke", StrokeY);
        }

        /// <summary>Marks floor, for example that of a whole room.</summary>
        internal void ShowCells(List<int[]> cells)
        {
            ClearStroke();
            if (cells.Count == 0)
                return;
            Begin();
            var known = new HashSet<string>(cells.Select(c => c[0] + "," + c[1]));
            foreach (var c in cells)
            {
                Cell(c, Good);
                for (var side = 0; side < 2; side++)
                {
                    if (!known.Contains(c[0] - 1 + 2 * side + "," + c[1]))
                        Wall(true, c[0] + side, c[1], 1, 4f, GoodLine);
                    if (!known.Contains(c[0] + "," + (c[1] - 1 + 2 * side)))
                        Wall(false, c[1] + side, c[0], 1, 4f, GoodLine);
                }
            }
            _stroke = End("DWX_BuildStroke", StrokeY);
        }

        /// <summary>Marks a thing the pointer is on.</summary>
        internal void ShowMark(Rect area, bool good)
        {
            ClearStroke();
            Begin();
            Quad(area.xMin, area.yMin, area.xMax, area.yMax, new Color(1f, 1f, 1f, 0.10f));
            Frame(area, 2.5f, good ? GoodLine : BadLine);
            _stroke = End("DWX_BuildStroke", StrokeY);
        }

        /// <summary>Where a man stands, and which way he looks.</summary>
        internal void ShowStation(Vector2 at, float yaw, bool good)
        {
            ClearStroke();
            Begin();
            Station(at, yaw, good ? Good : Bad, good ? GoodLine : BadLine);
            _stroke = End("DWX_BuildStroke", StrokeY);
        }

        /// <summary>The posts of all men, for as long as they are asked for.</summary>
        internal void ShowStations(List<KeyValuePair<Vector2, float>> stations)
        {
            if (_stations != null)
                Destroy(_stations);
            _stations = null;
            if (stations.Count == 0)
                return;
            Begin();
            foreach (var station in stations)
                Station(station.Key, station.Value, AllFill, AllLine);
            _stations = End("DWX_BuildStations", StrokeY - 1f);
        }

        private void Station(Vector2 at, float yaw, Color fill, Color line)
        {
            const int sides = 20;
            const float radius = 26f;
            var center = new Vector3(at.x, 0f, at.y);
            Vector3 Around(float angle, float far) => center + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * far;
            for (var i = 0; i < sides; i++)
            {
                Vector3 a = Around(i * 360f / sides, radius), b = Around((i + 1) * 360f / sides, radius);
                Corner(center, fill);
                Corner(a, fill);
                Corner(b, fill);
                Corner(b, fill);
                Line(a, b, 1.8f, line);
            }
            var tip = Around(yaw, radius + 34f);
            Line(Around(yaw, radius), tip, 2.5f, line);
            Line(tip, tip + Quaternion.Euler(0f, yaw + 145f, 0f) * Vector3.forward * 18f, 2.5f, line);
            Line(tip, tip + Quaternion.Euler(0f, yaw - 145f, 0f) * Vector3.forward * 18f, 2.5f, line);
        }

        /// <summary>The selected pieces, the one under the pointer, and the box that is being drawn. Empty boxes are left out.</summary>
        internal void ShowPicked(IEnumerable<Rect> picked, Rect hovered, Rect box)
        {
            ClearStroke();
            Begin();
            foreach (var area in picked)
            {
                Quad(area.xMin, area.yMin, area.xMax, area.yMax, Good);
                Frame(area, 2.5f, GoodLine);
            }
            if (hovered.width > 0f)
                Frame(hovered, 2.5f, IdleLine);
            if (box.width > 0f && box.height > 0f)
                Frame(box, 2.5f, IdleLine);
            if (_vertices.Count > 0)
                _stroke = End("DWX_BuildStroke", StrokeY);
        }

        private void Compare(HideoutPlanGrid before, HideoutPlanGrid after, bool isPossible)
        {
            foreach (var c in after.Cells().Where(c => !before.HasFloor(c[0], c[1]) || before.StyleAt(c[0], c[1]) != c[2]
                || before.FinishAt(c[0], c[1]) != after.FinishAt(c[0], c[1])))
                Cell(c, isPossible ? Good : Bad);
            foreach (var c in before.Cells().Where(c => !after.HasFloor(c[0], c[1])))
                Cell(c, Bad);
            foreach (var vertical in new[] { false, true })
            {
                foreach (var e in after.Edges(vertical).Where(e => !before.HasWall(vertical, e[0], e[1])))
                    Wall(vertical, e[0], e[1], 1, 7f, isPossible ? GoodLine : BadLine);
                foreach (var e in before.Edges(vertical).Where(e => !after.HasWall(vertical, e[0], e[1])))
                    Wall(vertical, e[0], e[1], 1, 7f, BadLine);
            }
            var had = new HashSet<string>(before.Openings.Select(HideoutPlanGeometry.FixtureId));
            var has = new HashSet<string>(after.Openings.Select(HideoutPlanGeometry.FixtureId));
            foreach (var o in after.Openings.Where(o => !had.Contains(HideoutPlanGeometry.FixtureId(o))))
                Wall(o.Vertical, o.Line, o.Start, HideoutPlanGrid.OpeningEdges, 13f, isPossible ? OpeningInk : BadLine);
            foreach (var o in before.Openings.Where(o => !has.Contains(HideoutPlanGeometry.FixtureId(o))))
                Wall(o.Vertical, o.Line, o.Start, HideoutPlanGrid.OpeningEdges, 13f, BadLine);
        }

        private void Cell(int[] cell, Color color)
        {
            float x = HideoutPlanGrid.ToWorld(cell[0]), z = HideoutPlanGrid.ToWorld(cell[1]);
            Quad(x + 1f, z + 1f, x + HideoutPlanGrid.CellSize - 1f, z + HideoutPlanGrid.CellSize - 1f, color);
        }

        private void Wall(bool vertical, int line, int at, int length, float half, Color color)
        {
            float across = HideoutPlanGrid.ToWorld(line), from = HideoutPlanGrid.ToWorld(at), to = HideoutPlanGrid.ToWorld(at + length);
            if (vertical)
                Quad(across - half, from, across + half, to, color);
            else
                Quad(from, across - half, to, across + half, color);
        }

        private void Frame(Rect r, float half, Color color)
        {
            Quad(r.xMin - half, r.yMin - half, r.xMax + half, r.yMin + half, color);
            Quad(r.xMin - half, r.yMax - half, r.xMax + half, r.yMax + half, color);
            Quad(r.xMin - half, r.yMin + half, r.xMin + half, r.yMax - half, color);
            Quad(r.xMax - half, r.yMin + half, r.xMax + half, r.yMax - half, color);
        }

        // ---- mesh ------------------------------------------------------------------------

        private void Begin()
        {
            _vertices.Clear();
            _colors.Clear();
        }

        private void Quad(float x0, float z0, float x1, float z1, Color color)
        {
            _vertices.Add(new Vector3(x0, 0f, z0));
            _vertices.Add(new Vector3(x1, 0f, z0));
            _vertices.Add(new Vector3(x0, 0f, z1));
            _vertices.Add(new Vector3(x1, 0f, z1));
            for (var i = 0; i < 4; i++)
                _colors.Add(color);
        }

        private void Corner(Vector3 at, Color color)
        {
            _vertices.Add(new Vector3(at.x, 0f, at.z));
            _colors.Add(color);
        }

        private void Line(Vector3 from, Vector3 to, float half, Color color)
        {
            var side = Vector3.Cross(Vector3.up, to - from).normalized * half;
            Corner(from - side, color);
            Corner(from + side, color);
            Corner(to - side, color);
            Corner(to + side, color);
        }

        private GameObject End(string name, float y)
        {
            if (_material == null)
            {
                var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (shader == null)
                    throw new InvalidOperationException("no shader for the builder");
                _material = new Material(shader) { renderQueue = 4000, mainTexture = Texture2D.whiteTexture };
            }
            var triangles = new int[_vertices.Count / 4 * 6];
            for (int i = 0, first = 0; first < _vertices.Count; first += 4)
            {
                triangles[i++] = first;
                triangles[i++] = first + 2;
                triangles[i++] = first + 1;
                triangles[i++] = first + 1;
                triangles[i++] = first + 2;
                triangles[i++] = first + 3;
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(_vertices);
            mesh.SetColors(_colors);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            var go = new GameObject(name);
            go.transform.position = new Vector3(0f, y, 0f);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private static void Destroy(GameObject go)
        {
            var filter = go.GetComponent<MeshFilter>();
            if (filter != null)
                UObject.Destroy(filter.sharedMesh);
            go.SetActive(false);
            UObject.Destroy(go);
        }
    }
}
