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

using System.Linq;
using System.Text;
using UtfUnknown;

namespace QuickLook.Plugin.MarkdownViewer;

internal static class MarkdownEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string Decode(byte[] bytes)
    {
        var result = CharsetDetector.DetectFromBytes(bytes);
        var encoding = result.Detected?.Encoding ?? Encoding.Default;

        // Like TextViewer, prefer UTF-8 even when a legacy code page ranks higher.
        // A candidate can be based on a sample, so check the entire file first.
        if (encoding != Encoding.UTF8 && result.Details?.Any(d => d.Encoding == Encoding.UTF8) == true)
        {
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Keep the original detection for invalid UTF-8.
            }
        }

        return encoding.GetString(bytes);
    }
}
