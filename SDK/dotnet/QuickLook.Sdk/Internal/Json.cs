// SPDX-License-Identifier: 0BSD

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace QuickLook.Sdk.Internal;

/// <summary>
/// Just enough JSON for the protocol: objects become dictionaries, arrays lists, numbers doubles.
/// </summary>
internal static class Json
{
    public static Dictionary<string, object?>? ParseObject(string text)
    {
        try
        {
            var position = 0;
            var value = ParseValue(text, ref position, 0);
            SkipWhitespace(text, ref position);
            return position == text.Length ? value as Dictionary<string, object?> : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(c);
                    break;
            }
        }
        builder.Append('"');
    }

    public static string? GetString(this Dictionary<string, object?> o, string key)
    {
        return o.TryGetValue(key, out var v) ? v as string : null;
    }

    public static bool GetBoolean(this Dictionary<string, object?> o, string key)
    {
        return o.TryGetValue(key, out var v) && v is true;
    }

    public static long? GetInteger(this Dictionary<string, object?> o, string key)
    {
        return o.TryGetValue(key, out var v) && v is double d ? (long)d : null;
    }

    public static Dictionary<string, object?>? GetObject(this Dictionary<string, object?> o, string key)
    {
        return o.TryGetValue(key, out var v) ? v as Dictionary<string, object?> : null;
    }

    private static object? ParseValue(string s, ref int i, int depth)
    {
        if (depth > 32)
            throw new FormatException();

        SkipWhitespace(s, ref i);
        if (i >= s.Length)
            throw new FormatException();

        switch (s[i])
        {
            case '{':
                {
                    var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                    i++;
                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == '}')
                    {
                        i++;
                        return result;
                    }
                    while (true)
                    {
                        SkipWhitespace(s, ref i);
                        if (i >= s.Length || s[i] != '"')
                            throw new FormatException();
                        var key = ParseString(s, ref i);
                        SkipWhitespace(s, ref i);
                        if (i >= s.Length || s[i] != ':')
                            throw new FormatException();
                        i++;
                        result[key] = ParseValue(s, ref i, depth + 1);
                        if (EndOfContainer(s, ref i, '}'))
                            return result;
                    }
                }

            case '[':
                {
                    var result = new List<object?>();
                    i++;
                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == ']')
                    {
                        i++;
                        return result;
                    }
                    while (true)
                    {
                        result.Add(ParseValue(s, ref i, depth + 1));
                        if (EndOfContainer(s, ref i, ']'))
                            return result;
                    }
                }

            case '"':
                return ParseString(s, ref i);

            default:
                {
                    var start = i;
                    while (i < s.Length && ",]} \t\r\n".IndexOf(s[i]) < 0)
                        i++;
                    var token = s.Substring(start, i - start);
                    switch (token)
                    {
                        case "true": return true;
                        case "false": return false;
                        case "null": return null;
                    }
                    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        return number;
                    throw new FormatException();
                }
        }
    }

    private static bool EndOfContainer(string s, ref int i, char close)
    {
        SkipWhitespace(s, ref i);
        if (i >= s.Length)
            throw new FormatException();
        if (s[i] == ',')
        {
            i++;
            return false;
        }
        if (s[i] == close)
        {
            i++;
            return true;
        }
        throw new FormatException();
    }

    private static string ParseString(string s, ref int i)
    {
        var builder = new StringBuilder();
        i++;
        while (i < s.Length)
        {
            var c = s[i++];
            if (c == '"')
                return builder.ToString();
            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }
            if (i >= s.Length)
                break;
            switch (s[i++])
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    if (i + 4 > s.Length
                        || !int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        throw new FormatException();
                    builder.Append((char)code);
                    i += 4;
                    break;
                default:
                    throw new FormatException();
            }
        }
        throw new FormatException();
    }

    private static void SkipWhitespace(string s, ref int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n')
            i++;
    }
}
