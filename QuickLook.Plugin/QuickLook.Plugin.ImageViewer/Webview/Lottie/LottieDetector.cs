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

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QuickLook.Plugin.ImageViewer.Webview.Lottie;

internal static class LottieDetector
{
    private static readonly string[] RequiredKeys = ["v", "fr", "ip", "op", "layers"];

    public static bool IsVaildFile(string path)
    {
        try
        {
            using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fileStream);
            return HasRequiredKeys(reader);
        }
        catch
        {
            // If any exception occurs, assume it's not a valid Lottie file
        }

        return false;
    }

    public static bool IsVaildContent(string jsonString)
    {
        using var reader = new StringReader(jsonString);
        return HasRequiredKeys(reader);
    }

    /// <summary>
    /// Looks for the required keys in the top-level object.
    /// Any JSON file ends up here, so the values are skipped instead of being parsed.
    /// </summary>
    private static bool HasRequiredKeys(TextReader reader)
    {
        var missingKeys = new HashSet<string>(RequiredKeys);
        var maxKeyLength = RequiredKeys.Max(key => key.Length);
        var buffer = new char[16 * 1024];
        var lastString = new StringBuilder();
        var depth = 0;
        var inString = false;
        var isEscaped = false;
        int count;

        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < count; i++)
            {
                var c = buffer[i];

                if (inString)
                {
                    if (isEscaped)
                        isEscaped = false;
                    else if (c == '\\')
                        isEscaped = true;
                    else if (c == '"')
                        inString = false;

                    // One more character is enough to tell a longer string from a key
                    if (inString && depth == 1 && lastString.Length <= maxKeyLength)
                        lastString.Append(c);
                    continue;
                }

                switch (c)
                {
                    case '"':
                        inString = true;
                        lastString.Clear();
                        break;

                    case '{':
                    case '[':
                        // Only an object has keys
                        if (depth == 0 && c == '[')
                            return false;
                        depth++;
                        break;

                    case '}':
                    case ']':
                        if (--depth <= 0)
                            return false;
                        break;

                    case ':':
                        if (depth == 1 && missingKeys.Remove(lastString.ToString()) && missingKeys.Count == 0)
                            return true;
                        break;

                    default:
                        // Not a JSON object
                        if (depth == 0 && !char.IsWhiteSpace(c))
                            return false;
                        break;
                }
            }
        }

        return false;
    }
}
