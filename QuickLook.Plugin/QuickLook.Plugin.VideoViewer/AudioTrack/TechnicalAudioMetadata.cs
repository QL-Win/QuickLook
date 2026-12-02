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

// Path-UP Audio Metadata 1.2.0 for QuickLook 4.6.0
// Author/contact: Frantisek Zustin, Path-UP s.r.o.
// Usage: open an audio file in Explorer and press Space.
// Build: Windows, Visual Studio MSBuild, .NET Framework 4.6.2 targeting pack.
using QuickLook.MediaInfo;
using QuickLook.MediaInfo.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace QuickLook.Plugin.VideoViewer.AudioTrack;

internal static class TechnicalAudioMetadata
{
    // ################ Read ################
    // Input: file path and already-open MediaInfo instance; output: display text.
    internal static string Read(string path, MediaInfoNative info)
    {
        var rows = new List<string>();
        var format = Get(info, "Format");
        var profile = Get(info, "Format_Profile");
        var compression = Get(info, "Compression_Mode");
        var codec = format;
        if (!string.IsNullOrWhiteSpace(profile)) codec += " / " + profile;
        if (!string.IsNullOrWhiteSpace(compression)) codec += " · " + compression;
        if (!string.IsNullOrWhiteSpace(codec)) rows.Add(codec.Trim());

        var quality = new List<string>();
        AddNumber(quality, Get(info, "SamplingRate"), 1000, " kHz");
        // Report source precision only, never the decoder output precision.
        if (!string.Equals(compression, "Lossy", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "MPEG Audio", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "AAC", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "Opus", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "Vorbis", StringComparison.OrdinalIgnoreCase))
            AddNumber(quality, Get(info, "BitDepth"), 1, " bit");
        if (quality.Count > 0) rows.Add(string.Join(" · ", quality));

        var stream = new List<string>();
        AddNumber(stream, Get(info, "BitRate"), 1000, " kbps", "#,0.#");
        var bitrateMode = Get(info, "BitRate_Mode");
        if (string.Equals(bitrateMode, "CBR", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(bitrateMode, "VBR", StringComparison.OrdinalIgnoreCase))
            stream.Add(bitrateMode.ToUpperInvariant());
        if (int.TryParse(Get(info, "Channel(s)"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var channels) && channels > 0)
            stream.Add(channels == 1 ? "Mono (1 ch)" : channels == 2 ? "Stereo (2 ch)" : channels + " ch");
        if (stream.Count > 0) rows.Add(string.Join(" · ", stream));
        try
        {
            var bytes = new FileInfo(path).Length;
            rows.Add((bytes / 1048576d).ToString("0.##", CultureInfo.CurrentCulture) + " MiB");
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        return string.Join(Environment.NewLine, rows);
    }

    // ################ Get ################
    // Input: MediaInfo instance and audio field; output: field or empty string.
    private static string Get(MediaInfoNative info, string field)
    {
        try
        {
            var value = info?.Get(StreamKind.Audio, 0, field)?.Trim();
            return value == "Unable to load MediaInfo library" ? string.Empty : value ?? string.Empty;
        }
        catch (Exception ex) { Debug.WriteLine(ex); return string.Empty; }
    }

    // ################ AddNumber ################
    // Input: destination list, raw numeric field, divisor, unit; output: list entry if valid.
    private static void AddNumber(List<string> destination, string raw, double divisor, string unit, string format = "#,0.##")
    {
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && value > 0 && !double.IsInfinity(value) && !double.IsNaN(value))
            destination.Add((value / divisor).ToString(format, CultureInfo.CurrentCulture) + unit);
    }
}
