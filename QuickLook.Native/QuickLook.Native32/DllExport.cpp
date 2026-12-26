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

#include "stdafx.h"

#include "Shell32.h"
#include "WoW64HookHelper.h"
#include "DOpus.h"
#include "MultiCommander.h"
#include "IDMan.h"
#include "DeskBox.h"

#define EXPORT extern "C" __declspec(dllexport)

EXPORT void Init()
{
#ifdef WIN64
    WoW64HookHelper::Launch();
#endif
    DOpus::PrepareMessageWindow();
    MultiCommander::PrepareMessageWindow();
}

EXPORT Shell32::FocusedWindowType GetFocusedWindowType()
{
    return Shell32::GetFocusedWindowType();
}

EXPORT int GetSelectionCount(Shell32::FocusedWindowType type, HWND hwnd)
{
    return Shell32::GetSelectionCount(type, hwnd);
}

EXPORT void GetCurrentSelection(PWCHAR buffer)
{
    Shell32::GetCurrentSelection(buffer);
}
