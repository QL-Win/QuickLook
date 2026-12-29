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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Xml;

namespace QuickLook.Plugin.ImageViewer.Webview.SolidWorks;

internal sealed partial class Drawing
{
    private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    // All file-supplied strings go through this path, including font and sheet names.
    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsSurrogatePair(value, i))
                text.Append(c).Append(value[++i]);
            else if (XmlConvert.IsXmlChar(c))
                text.Append(c);
        }
        return text.ToString().Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    public static string ToSvg(Sheet sheet, CancellationToken cancellation)
    {
        var bounds = Rect.Empty;
        foreach (var element in sheet.Elements)
            bounds.Union(element.Bounds);
        foreach (var view in sheet.Views)
            foreach (var edge in view.Edges)
                foreach (var point in edge.Points)
                    bounds.Union(point);
        if (!bounds.IsEmpty)
            bounds.Inflate(5, 5);
        bounds.Union(new Rect(0, 0, sheet.Width, sheet.Height));

        string Y(double y) => F(sheet.Height - y);
        var svg = new StringBuilder();
        void CheckSize()
        {
            cancellation.ThrowIfCancellationRequested();
            if (svg.Length > 64 * 1024 * 1024)
                throw new InvalidDataException();
        }

        void AppendPoint(Point p) => svg.Append(F(p.X)).Append(',').Append(Y(p.Y));
        string box = $"{F(bounds.X)} {Y(bounds.Bottom)} {F(bounds.Width)} {F(bounds.Height)}";
        svg.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{box}\" width=\"{F(bounds.Width)}mm\" height=\"{F(bounds.Height)}mm\" data-feuille=\"{Escape(sheet.Name)}\" font-family=\"Century Gothic, sans-serif\">");
        svg.AppendLine($"<rect class=\"papier\" x=\"0\" y=\"0\" width=\"{F(sheet.Width)}\" height=\"{F(sheet.Height)}\" fill=\"#fff\"/>");

        foreach (var image in sheet.Elements.OfType<Picture>())
        {
            var r = image.Bounds;
            if (image.Length > 32 * 1024 * 1024)
                throw new InvalidDataException();
            svg.Append($"<image data-nom=\"O{image.Offset}\" x=\"{F(r.X)}\" y=\"{Y(r.Bottom)}\" width=\"{F(r.Width)}\" height=\"{F(r.Height)}\" preserveAspectRatio=\"none\" href=\"data:image/png;base64,");
            svg.Append(Convert.ToBase64String(image.Png, 0, image.Length)).AppendLine("\"/>");
            CheckSize();
        }

        for (int i = 0; i < sheet.Views.Count; i++)
        {
            var view = sheet.Views[i];
            if (view.Triangles.Count == 0)
                continue;
            string clip = "";
            if (view.Clip is { } circle)
            {
                svg.AppendLine($"<clipPath id=\"detail{i}\"><circle cx=\"{F(circle.Center.X)}\" cy=\"{Y(circle.Center.Y)}\" r=\"{F(circle.Radius)}\"/></clipPath>");
                clip = $" clip-path=\"url(#detail{i})\"";
            }
            svg.AppendLine($"<g class=\"ombre\" data-vue=\"{Escape(view.Name)}\"{clip}>");
            foreach (var triangle in view.Triangles.OrderBy(t => t.Depth))
            {
                CheckSize();
                string color = $"#{triangle.Color:x6}";
                svg.Append($"<polygon fill=\"{color}\" stroke=\"{color}\" stroke-width=\"0.05\" points=\"");
                AppendPoint(view.Project(triangle.A));
                svg.Append(' ');
                AppendPoint(view.Project(triangle.B));
                svg.Append(' ');
                AppendPoint(view.Project(triangle.C));
                svg.AppendLine("\"/>");
            }
            svg.AppendLine("</g>");
        }

        svg.AppendLine("<g class=\"trait\" fill=\"none\" stroke=\"#000\" stroke-width=\"0.25\" stroke-linecap=\"round\" stroke-linejoin=\"round\">");
        foreach (var item in sheet.Elements)
        {
            CheckSize();
            string dash = item switch { Line l => l.Dash, Arc a => a.Dash, _ => null };
            string attrs = $"data-nom=\"E{item.Offset}\"";
            if (item.Color != null)
                attrs += $" stroke=\"{item.Color}\"";
            if (dash != null)
                attrs += $" stroke-dasharray=\"{dash}\"";
            switch (item)
            {
                case Line line:
                    svg.AppendLine($"<line {attrs} x1=\"{F(line.A.X)}\" y1=\"{Y(line.A.Y)}\" x2=\"{F(line.B.X)}\" y2=\"{Y(line.B.Y)}\"/>");
                    break;
                case Arc arc when arc.Full:
                    svg.AppendLine($"<circle {attrs} cx=\"{F(arc.Center.X)}\" cy=\"{Y(arc.Center.Y)}\" r=\"{F(arc.Radius)}\"/>");
                    break;
                case Arc arc:
                    string At(double angle) => F(arc.Center.X + arc.Radius * Math.Cos(angle)) + " " +
                        Y(arc.Center.Y + arc.Radius * Math.Sin(angle));
                    int large = arc.End - arc.Start > Math.PI ? 1 : 0;
                    svg.AppendLine($"<path {attrs} d=\"M{At(arc.Start)} A{F(arc.Radius)} {F(arc.Radius)} 0 {large} 0 {At(arc.End)}\"/>");
                    break;
                case Polygon polygon:
                    svg.Append($"<polygon {attrs} class=\"plein\" fill=\"{item.Color ?? "#000"}\" points=\"");
                    for (int i = 0; i < polygon.Points.Length; i++)
                    {
                        if (i != 0)
                            svg.Append(' ');
                        AppendPoint(polygon.Points[i]);
                    }
                    svg.AppendLine("\"/>");
                    break;
            }
        }
        foreach (var view in sheet.Views)
        {
            svg.AppendLine($"<g class=\"vue\" data-vue=\"{Escape(view.Name)}\">");
            if (view.ShowEdges)
            {
                foreach (var edge in view.Edges)
                {
                    CheckSize();
                    svg.Append($"<polyline data-nom=\"A{edge.Offset}\" data-corps=\"{edge.Body}\" points=\"");
                    for (int i = 0; i < edge.Points.Count; i++)
                    {
                        if (i != 0)
                            svg.Append(' ');
                        AppendPoint(edge.Points[i]);
                    }
                    svg.AppendLine("\"/>");
                }
            }
            svg.AppendLine("</g>");
        }
        svg.AppendLine("</g>");

        foreach (var label in sheet.Elements.OfType<Label>())
        {
            CheckSize();
            svg.Append($"<text data-nom=\"E{label.Offset}\"");
            if (label.Color != null)
                svg.Append($" fill=\"{label.Color}\"");
            if (!string.IsNullOrEmpty(label.Font))
                svg.Append($" font-family=\"{Escape(label.Font)}, sans-serif\"");
            if ((label.Style & 8) != 0)
                svg.Append(" font-weight=\"bold\"");
            if ((label.Style & 1) != 0)
                svg.Append(" font-style=\"italic\"");
            string x = F(label.Origin.X), y = Y(label.Origin.Y);
            svg.Append($" x=\"{x}\" y=\"{y}\" font-size=\"{F(label.Height)}\"");
            if (Math.Abs(label.Angle) > 1e-9)
                svg.Append($" transform=\"rotate({F(-label.Angle * 180 / Math.PI)} {x} {y})\"");
            svg.AppendLine($" dominant-baseline=\"text-after-edge\">{Escape(label.Text)}</text>");
        }
        return svg.Append("</svg>").ToString();
    }
}
