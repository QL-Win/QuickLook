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

namespace QuickLook.Common.Helpers;

public enum AppThemeMode
{
    Auto = 0,
    Light = 1,
    Dark = 2
}

/// <summary>
/// The theme chosen for QuickLook from the tray menu.
/// Plugins should use it instead of <see cref="OSThemeHelper"/> so that they follow QuickLook rather than Windows.
/// </summary>
public static class AppThemeHelper
{
    public static AppThemeMode GetSavedThemeMode()
    {
        var stored = SettingHelper.Get(SettingHelper.KeyAppTheme, (int)AppThemeMode.Auto, "QuickLook");
        return Enum.IsDefined(typeof(AppThemeMode), stored)
            ? (AppThemeMode)stored
            : AppThemeMode.Auto;
    }

    public static bool IsDarkMode(AppThemeMode theme)
    {
        switch (theme)
        {
            case AppThemeMode.Light:
                return false;
            case AppThemeMode.Dark:
                return true;
            default:
                return OSThemeHelper.AppsUseDarkTheme();
        }
    }

    public static bool IsDarkMode()
    {
        return IsDarkMode(GetSavedThemeMode());
    }
}
