// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Media3D;
using static System.BitConverter;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed partial class Drawing
{
    private sealed class Edge(int offset, uint body, int kind, int count)
    {
        public readonly int Offset = offset, Kind = kind, Count = count;
        public readonly uint Body = body;
    }

    private sealed class Group(int offset, string name)
    {
        public readonly int Offset = offset;
        public readonly string Name = name;
        public readonly List<Edge> Edges = [];
    }

    private void ReadGeometry(List<View> views, byte[] definition, byte[] vb)
    {
        if (views.Count == 0 || vb.Length == 0)
            return;
        var groups = new List<Group>();
        var parts = new Dictionary<string, string>();
        var paths = new List<(int Offset, string Part)>();
        foreach (int i in Find(vb, CStringPrefix))
        {
            string name = CString(vb, i, out _);
            if (string.IsNullOrEmpty(name))
                continue;
            if (name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                int first = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/')) + 1;
                paths.Add((i, name.Substring(first, name.Length - first - 7)));
            }
            if (!name.Contains("@") || name.Any(char.IsControl))
                continue;
            groups.Add(new Group(i, name));
            var match = Regex.Match(name, @"^(.*)-\d+@(Drawing View\d+)$");
            if (match.Success && !parts.ContainsKey(match.Groups[2].Value))
                parts.Add(match.Groups[2].Value, match.Groups[1].Value);
        }

        if (!CollectEdges(vb, groups, false))
            CollectEdges(vb, groups, true);
        BindDetails(views, definition);
        var edges = GroupEdges(groups, views);
        bool broken = definition.AsSpan().IndexOf("moBreakLine_c"u8) >= 0 ||
                      definition.AsSpan().IndexOf("moDetailCircle_c"u8) >= 0;
        var meshes = new Dictionary<string, List<Face>>(StringComparer.OrdinalIgnoreCase);
        if (views.Any(v => v.Shaded || v.Mode == 2))
            ReadMeshes(vb, paths, meshes);

        foreach (var view in views)
        {
            token.ThrowIfCancellationRequested();
            if (!edges.TryGetValue(view.Name, out var packet) || packet.Count == 0)
                packet = view.Parent != null && edges.TryGetValue(view.Parent.Name, out var parent) ? parent : [];

            var mesh = new List<Triangle>();
            if ((view.Shaded || view.Mode == 2) &&
                (parts.TryGetValue(view.Name, out var part) ||
                 view.Parent != null && parts.TryGetValue(view.Parent.Name, out part)) &&
                meshes.TryGetValue(part, out var faces))
            {
                mesh = ProjectMesh(vb, faces, view);
                if (view.Shaded)
                    view.Triangles.AddRange(mesh);
            }

            bool flat = broken && packet.All(e => IsFlat(vb, e));
            bool hide = !flat && view.Clip == null && mesh.Count > 0 &&
                (view.Mode == 2 || packet.Any(e => e.Kind == 0));
            var depth = hide ? new DepthGrid(mesh, token) : null;
            int contourEnd = 0;
            for (int i = 0; i < packet.Count; i++)
            {
                if ((i & 255) == 0)
                    token.ThrowIfCancellationRequested();
                var edge = packet[i];
                if (view.Shaded && edge.Kind is not (0x321 or 0x331 or 0))
                {
                    // A run of 0x311 edges is an outline only when followed by a silhouette.
                    if (edge.Kind != 0x311)
                        continue;
                    if (i >= contourEnd)
                    {
                        contourEnd = i + 1;
                        while (contourEnd < packet.Count && packet[contourEnd].Kind == 0x311)
                            contourEnd++;
                    }
                    if (contourEnd == packet.Count || packet[contourEnd].Kind != 0x331)
                        continue;
                }
                ProjectEdge(vb, edge, view, flat, view.Mode == 2 || edge.Kind == 0 ? depth : null);
            }
        }
    }

    // Each group of tessellated edges precedes the corresponding component name.
    // Only fall back to kind 0 when there are no modern edges anywhere.
    private bool CollectEdges(byte[] vb, List<Group> groups, bool legacy)
    {
        bool found = false;
        int group = 0;
        for (int i = 0; i < vb.Length - 12; i++)
        {
            if ((i & 65535) == 0)
                token.ThrowIfCancellationRequested();
            int kind = ToInt32(vb, i + 4);
            if (legacy ? kind != 0 : kind is not (0x321 or 0x331 or 0x301 or 0x311 or 0x323))
                continue;
            uint body = ToUInt32(vb, i);
            if ((body >= 4096 && body != uint.MaxValue) || (legacy && body == 0))
                continue;
            int n = ToInt32(vb, i + 8);
            if (n is <= 0 or >= 500000 || !Valid(vb, i + 12, 3 * n))
                continue;
            found = true;
            while (group < groups.Count && groups[group].Offset <= i)
                group++;
            if (group < groups.Count)
                groups[group].Edges.Add(new Edge(i, body, kind, n));
            i += 11 + 24 * n;
        }
        return found;
    }

    private static Dictionary<string, List<Edge>> GroupEdges(List<Group> groups, List<View> views)
    {
        var result = new Dictionary<string, List<Edge>>();
        string previous = null, section = null;
        void Attach(string raw, List<Edge> edges)
        {
            var match = Regex.Match(raw, @"@(Drawing View\d+)$");
            string name = match.Success ? match.Groups[1].Value : null;
            if (name == null && edges.Count == 0)
                return;
            var prefix = Regex.Match(raw, @"^.*?-SectionAssembly-\d+/");
            if (name == null && prefix.Success && prefix.Value == section)
                name = previous;
            section = prefix.Success ? prefix.Value : null;
            if (name == null)
            {
                int index = previous == null ? 0 : views.FindIndex(v => v.Name == previous) + 1;
                if ((previous != null && index == 0) || index >= views.Count)
                    return;
                name = views[index].Name;
            }
            if (!result.TryGetValue(name, out var packet))
                result.Add(name, packet = []);
            packet.AddRange(edges);
            previous = name;
        }

        foreach (var group in groups)
        {
            var edges = group.Edges;
            int split = edges.FindIndex(e => e.Body == 0 && e.Kind != 0);
            if (split < 0)
                Attach(group.Name, edges);
            else
            {
                Attach(group.Name, edges.GetRange(0, split));
                Attach("", edges.GetRange(split + 1, edges.Count - split - 1));
            }
        }
        return result;
    }

    private static bool IsFlat(byte[] vb, Edge edge)
    {
        for (int i = 0; i < edge.Count; i++)
            if (ToDouble(vb, edge.Offset + 28 + 24 * i) != 0)
                return false;
        return true;
    }

    // Detail views may reuse the same source edges many times. Bound the
    // projected data independently of the size of the compressed file.
    private int _pointBudget = 8000000;

    private void ProjectEdge(byte[] vb, Edge edge, View view, bool flat, DepthGrid depth)
    {
        _pointBudget -= edge.Count;
        if (_pointBudget < 0)
            throw new InvalidDataException();
        var points = new List<Point>(edge.Count);
        var screen = depth != null ? new Vector3D[edge.Count] : null;
        for (int k = 0; k < edge.Count; k++)
        {
            var p = XYZ(vb, edge.Offset + 12 + k * 24);
            var q = view.Rotation.Transform(p);
            var xy = flat ? new Point(1000 * (view.Position.X + p.X), 1000 * (view.Position.Y + p.Y)) : view.Project(q);
            if (view.Clip == null && (xy.X < -1 || xy.X > view.Sheet.Width + 1 || xy.Y < -1 || xy.Y > view.Sheet.Height + 1))
                return;
            points.Add(xy);
            if (screen != null)
                screen[k] = q;
        }
        if (depth == null && view.Clip == null)
        {
            view.Edges.Add((edge.Offset, edge.Body, points));
            return;
        }

        // Split an edge at hidden segments or intersections with a detail circle.
        List<Point> run = null;
        for (int k = 1; k < points.Count; k++)
        {
            if ((k & 1023) == 0)
                token.ThrowIfCancellationRequested();
            var a = points[k - 1];
            var b = points[k];
            if (depth != null && depth.Hidden((screen[k - 1] + screen[k]) * .5) ||
                view.Clip is { } clip && !ClipSegment(ref a, ref b, clip.Center, clip.Radius))
            {
                run = null;
                continue;
            }
            if (run == null || (run.Last() - a).LengthSquared > 1e-18)
            {
                run = [a];
                view.Edges.Add((edge.Offset, edge.Body, run));
            }
            run.Add(b);
        }
    }

    private static bool ClipSegment(ref Point a, ref Point b, Point center, double radius)
    {
        Vector v = b - a, f = a - center;
        double length = v.LengthSquared;
        if (length == 0)
            return f.Length <= radius;
        double dot = v * f;
        double discriminant = dot * dot - length * (f.LengthSquared - radius * radius);
        if (discriminant <= 0)
            return false;
        double root = Math.Sqrt(discriminant);
        double t0 = Math.Max(0, (-dot - root) / length), t1 = Math.Min(1, (-dot + root) / length);
        if (t0 >= t1)
            return false;
        b = a + t1 * v;
        a += t0 * v;
        return true;
    }

    private void BindDetails(List<View> views, byte[] definition)
    {
        var circles = views.Select(v => v.Sheet).Distinct()
            .SelectMany(s => s.Elements.OfType<Arc>().Where(a => a.Full).Select(a => (Sheet: s, Arc: a))).ToList();
        if (circles.Count == 0)
            return;
        foreach (int at in Find(definition, Unicode.GetBytes("Detail Circle")))
        {
            token.ThrowIfCancellationRequested();
            if (at + 193 > definition.Length || definition[at + 26] is < 48 or > 57 || definition[at + 27] != 0)
                continue;
            var letter = XY(definition, at + 177);
            if (!(letter.X is > .001 and < 10000 && letter.Y is > .001 and < 10000))
                continue;
            var (sheet, arc) = circles.OrderBy(c => (c.Arc.Center - letter).LengthSquared).First();
            if ((arc.Center - letter).Length > arc.Radius + 15)
                continue;
            var parent = sheet.Views.Where(v => v.Parent == null)
                .OrderBy(v => (new Point(v.Position.X * 1000, v.Position.Y * 1000) - arc.Center).LengthSquared).FirstOrDefault();
            if (parent == null)
                continue;
            var detail = views.FirstOrDefault(v => v != parent && v.Parent == null &&
                Math.Abs(v.Scale - parent.Scale) > 1e-12 && SameRotation(v.Rotation, parent.Rotation) &&
                !views.Any(other => other.Parent == v));
            if (detail == null)
                continue;
            double scale = detail.Scale / parent.Scale;
            detail.Parent = parent;
            detail.Clip = (detail.Project(default) + (arc.Center - parent.Project(default)) * scale, arc.Radius * scale);
        }
    }

    private static bool SameRotation(Matrix3D a, Matrix3D b) =>
        Math.Abs(a.M11 - b.M11) < 1e-9 && Math.Abs(a.M12 - b.M12) < 1e-9 && Math.Abs(a.M13 - b.M13) < 1e-9 &&
        Math.Abs(a.M21 - b.M21) < 1e-9 && Math.Abs(a.M22 - b.M22) < 1e-9 && Math.Abs(a.M23 - b.M23) < 1e-9 &&
        Math.Abs(a.M31 - b.M31) < 1e-9 && Math.Abs(a.M32 - b.M32) < 1e-9 && Math.Abs(a.M33 - b.M33) < 1e-9;
}
