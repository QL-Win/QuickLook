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
using System.IO;
using QuickLook.Plugin.HtmlViewer;
using Xunit;

namespace QuickLook.Plugin.HtmlViewer.Tests;

public sealed class InternetShortcutTests
{
    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("https://example.com/search?q=quicklook")]
    [InlineData("https://example.com/search?q=quicklook&lang=en")]
    [InlineData("https://example.com/download?token=abc==")]
    [InlineData("https://example.com/a=b#section=c")]
    public void PreservesTheCompleteShortcutUrl(string target)
    {
        WithShortcut("[InternetShortcut]\r\nURL=" + target + "\r\n", path =>
            Assert.Equal(target, Helper.GetUrlPath(path)));
    }

    [Fact]
    public void KeepsTheFilePathWhenNoUrlEntryExists()
    {
        WithShortcut("[InternetShortcut]\r\nIconIndex=0\r\n", path =>
            Assert.Equal(path, Helper.GetUrlPath(path)));
    }

    private static void WithShortcut(string content, Action<string> check)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".url");
        try
        {
            File.WriteAllText(path, content);
            check(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
