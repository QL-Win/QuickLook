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

using QuickLook.Common.Commands;
using QuickLook.Common.Controls;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin.MoreMenu;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;

namespace QuickLook.Plugin.VideoViewer;

public sealed partial class Plugin : IMoreMenu
{
    public IEnumerable<IMenuItem> MenuItems => GetMenuItems();

    private IEnumerable<IMenuItem> GetMenuItems()
    {
        if (_yuv != null)
            yield break;

        var translationFile = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty,
            "Translations.config");

        yield return new MoreMenuItem
        {
            Icon = FontSymbols.OpenInNewWindow,
            Header = TranslationHelper.Get("MW_ShowMediaInfoStandalone", translationFile, failsafe: "Show Media Info in Standalone Window"),
            Command = new RelayCommand(ShowMediaInfoStandalone),
        };
    }

    private void ShowMediaInfoStandalone()
    {
        if (string.IsNullOrEmpty(_path))
            return;

        var method = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "QuickLook.Plugin.MediaInfoViewer", StringComparison.Ordinal))
            ?.GetType("QuickLook.Plugin.MediaInfoViewer.Plugin")
            ?.GetMethod("ShowStandalone", BindingFlags.Public | BindingFlags.Static, null, [typeof(string), typeof(Window)], null);

        method?.Invoke(null, [_path, _context?.Source as Window]);
    }
}
