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

using PureSharpCompress.Common;
using PureSharpCompress.Readers;
using System;
using System.Text;
using UtfUnknown;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

internal class ChardetReaderOptions : ReaderOptions
{
    public ChardetReaderOptions()
    {
        ArchiveEncoding = new ArchiveEncoding
        {
            CustomDecoder = Chardet
        };
    }

    public string Chardet(byte[] bytes, int index, int count)
    {
        var buffer = new byte[count];

        Array.Copy(bytes, index, buffer, 0, count);

        var detected = CharsetDetector.DetectFromBytes(buffer).Detected;

        // A file name is often too short for a reliable guess. Old archives use the ANSI code page of
        // the system that created them, so prefer the one of this system over an unsure result
        if (detected == null || (detected.Confidence < 0.7f && detected.Encoding?.CodePage != Encoding.UTF8.CodePage))
        {
            try
            {
                return Encoding.GetEncoding(Encoding.Default.CodePage,
                    EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(buffer);
            }
            catch (DecoderFallbackException)
            {
                // Not in the ANSI code page
            }
        }

        return (detected?.Encoding ?? Encoding.Default).GetString(buffer);
    }
}
