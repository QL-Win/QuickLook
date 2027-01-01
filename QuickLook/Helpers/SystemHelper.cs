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

using QuickLook.Common.Helpers;
using System.Linq;

namespace QuickLook.Helpers;

internal class SystemHelper
{
    public static bool IsGPUInBlacklist()
    {
        // The first WMI query costs 100-500 ms at startup. The answer depends on
        // the installed GPU, so cache it in the settings after the first run.
        var cached = SettingHelper.Get("IsGPUInBlacklist", -1, "QuickLook");
        if (cached >= 0)
            return cached == 1;

        // https://github.com/QL-Win/QuickLook/issues/442
        var result = NativeMethods.WMI.GetGPUNames().Any(g => g.StartsWith("Intel(R) HD Graphics 4"));
        SettingHelper.Set("IsGPUInBlacklist", result ? 1 : 0, "QuickLook");
        return result;
    }
}
