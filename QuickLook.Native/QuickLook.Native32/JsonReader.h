// Copyright © 2017-2027 QL-Win Contributors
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

#pragma once

#include <string>
#include <utility>

// A forward-only reader over UTF-16 text. Each visitor consumes one JSON value.
class JsonReader
{
public:
    explicit JsonReader(std::wstring input) : text(std::move(input))
    {
        if (text[0] == 0xFEFF)
            ++pos;
    }

    bool AtEnd()
    {
        SkipWhitespace();
        return pos == text.size();
    }

    template<typename Visitor>
    bool ReadObject(Visitor visit)
    {
        if (!Take(L'{'))
            return false;
        if (Take(L'}'))
            return true;

        std::wstring key;
        do
        {
            if (!ReadString(key) || !Take(L':') || !visit(key))
                return false;
        } while (Take(L','));
        return Take(L'}');
    }

    template<typename Visitor>
    bool ReadArray(Visitor visit)
    {
        if (!Take(L'['))
            return false;
        if (Take(L']'))
            return true;

        do
        {
            if (!visit())
                return false;
        } while (Take(L','));
        return Take(L']');
    }

    bool ReadString(std::wstring& value)
    {
        value.clear();
        return ParseString(&value);
    }

    bool SkipValue(unsigned depth = 0)
    {
        if (depth >= 64)
            return false;

        SkipWhitespace();
        switch (text[pos])
        {
        case L'{': return ReadObject([&](const std::wstring&) { return SkipValue(depth + 1); });
        case L'[': return ReadArray([&] { return SkipValue(depth + 1); });
        case L'"': return ParseString(nullptr);
        case L't': return Literal(L"true");
        case L'f': return Literal(L"false");
        case L'n': return Literal(L"null");
        default: return Number();
        }
    }

private:
    const std::wstring text;
    size_t pos = 0;

    void SkipWhitespace()
    {
        while (text[pos] == L' ' || text[pos] == L'\t' || text[pos] == L'\r' || text[pos] == L'\n')
            ++pos;
    }

    bool Take(wchar_t ch)
    {
        SkipWhitespace();
        if (text[pos] != ch)
            return false;
        ++pos;
        return true;
    }

    bool Literal(const wchar_t* word)
    {
        while (*word)
        {
            if (text[pos] != *word++)
                return false;
            ++pos;
        }
        return true;
    }

    bool Digits()
    {
        const auto start = pos;
        while (text[pos] >= L'0' && text[pos] <= L'9')
            ++pos;
        return pos != start;
    }

    bool Number()
    {
        if (text[pos] == L'-')
            ++pos;
        if (text[pos] == L'0')
            ++pos;
        else if (!Digits())
            return false;

        if (text[pos] == L'.')
        {
            ++pos;
            if (!Digits())
                return false;
        }
        if (text[pos] == L'e' || text[pos] == L'E')
        {
            ++pos;
            if (text[pos] == L'+' || text[pos] == L'-')
                ++pos;
            return Digits();
        }
        return true;
    }

    bool ReadHex(wchar_t& code)
    {
        unsigned value = 0;
        for (int i = 0; i < 4; ++i)
        {
            const auto ch = text[pos];
            value *= 16;
            if (ch >= L'0' && ch <= L'9') value += ch - L'0';
            else if (ch >= L'a' && ch <= L'f') value += ch - L'a' + 10;
            else if (ch >= L'A' && ch <= L'F') value += ch - L'A' + 10;
            else return false;
            ++pos;
        }
        code = static_cast<wchar_t>(value);
        return true;
    }

    bool ParseString(std::wstring* value)
    {
        if (!Take(L'"'))
            return false;

        while (pos < text.size())
        {
            auto ch = text[pos++];
            if (ch == L'"')
                return true;
            if (ch < 0x20)
                return false;
            if (ch == L'\\')
            {
                if (pos == text.size())
                    return false;
                ch = text[pos++];
                switch (ch)
                {
                case L'"': case L'\\': case L'/': break;
                case L'b': ch = L'\b'; break;
                case L'f': ch = L'\f'; break;
                case L'n': ch = L'\n'; break;
                case L'r': ch = L'\r'; break;
                case L't': ch = L'\t'; break;
                case L'u':
                    if (!ReadHex(ch) || (ch >= 0xDC00 && ch <= 0xDFFF))
                        return false;
                    if (ch >= 0xD800 && ch <= 0xDBFF)
                    {
                        if (value)
                            *value += ch;
                        if (!Literal(L"\\u") || !ReadHex(ch) || ch < 0xDC00 || ch > 0xDFFF)
                            return false;
                    }
                    break;
                default: return false;
                }
            }
            if (value)
                *value += ch;
        }
        return false;
    }
};
