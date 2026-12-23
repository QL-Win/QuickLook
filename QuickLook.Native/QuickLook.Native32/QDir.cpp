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
#include "QDir.h"
#include <oleacc.h>
#include <memory>
#include <string>

#pragma comment(lib, "Oleacc.lib")

namespace
{
    bool HasClass(HWND hwnd, PCWSTR name)
    {
        WCHAR actual[64];
        return GetClassNameW(hwnd, actual, _countof(actual)) && wcscmp(actual, name) == 0;
    }

    HWND FocusedShellList(HWND frame)
    {
        GUITHREADINFO info = { sizeof info };
        DWORD thread = GetWindowThreadProcessId(frame, nullptr);
        if (!thread || !GetGUIThreadInfo(thread, &info) || !IsChild(frame, info.hwndFocus) ||
            !HasClass(info.hwndFocus, L"SysListView32") || !IsWindowVisible(info.hwndFocus) ||
            !HasClass(GetParent(info.hwndFocus), L"SHELLDLL_DefView"))
            return nullptr;

        return info.hwndFocus;
    }

    BOOL CALLBACK FindAddress(HWND hwnd, LPARAM param)
    {
        if (!HasClass(hwnd, L"Edit") || !IsWindowVisible(hwnd) ||
            !HasClass(GetParent(hwnd), L"ComboBox") || !HasClass(GetParent(GetParent(hwnd)), L"ComboBoxEx32"))
            return TRUE;

        auto& address = *reinterpret_cast<HWND*>(param);
        if (address) // Ambiguous address bars
        {
            address = nullptr;
            return FALSE;
        }
        address = hwnd;
        return TRUE;
    }

    std::wstring ReadFolder(HWND address)
    {
        constexpr UINT flags = SMTO_ABORTIFHUNG | SMTO_BLOCK;
        DWORD_PTR result;
        WCHAR text[MAX_PATH_EX];
        // An uncommitted edit can survive a click back into the file list.
        if (!SendMessageTimeoutW(address, EM_GETMODIFY, 0, 0, flags, 100, &result) || result ||
            !SendMessageTimeoutW(address, WM_GETTEXT, _countof(text), reinterpret_cast<LPARAM>(text),
                                 flags, 100, &result) || result < 3 || result >= _countof(text) - 1)
            return {};

        if (!(iswalpha(text[0]) && text[1] == L':' && text[2] == L'\\') &&
            !(text[0] == L'\\' && text[1] == L'\\' && text[2] != L'.' && text[2] != L'?'))
            return {};

        std::wstring folder(text);
        if (folder.back() != L'\\')
            folder += L'\\';
        return folder;
    }

    std::wstring SelectedName(IAccessible* items)
    {
        CComVariant child;
        CComBSTR name;
        if (items->get_accSelection(&child) != S_OK || child.vt != VT_I4 || child.lVal <= 0 ||
            items->get_accName(child, &name) != S_OK || !name.Length())
            return {};

        return std::wstring(name, name.Length());
    }

    std::wstring ResolveItem(const std::wstring& folder, const std::wstring& name)
    {
        if (name.empty() || name == L"." || name == L".." || name.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos)
            return {};

        // Windows matches both the exact name and files with a hidden extension.
        // Only accept a unique match for the display name seen in the list.
        WIN32_FIND_DATAW data;
        HANDLE search = FindFirstFileExW((folder + name + L".*").c_str(), FindExInfoBasic, &data,
                                         FindExSearchNameMatch, nullptr, 0);
        if (search == INVALID_HANDLE_VALUE)
            return {};

        std::unique_ptr<void, decltype(&FindClose)> handle(search, FindClose);
        std::wstring match;
        do
        {
            const auto path = folder + data.cFileName;
            CComPtr<IShellItem> item;
            CComHeapPtr<WCHAR> display;
            if (FAILED(SHCreateItemFromParsingName(path.c_str(), nullptr, IID_PPV_ARGS(&item))) ||
                FAILED(item->GetDisplayName(SIGDN_NORMALDISPLAY, &display)) || !display)
                return {};
            if (wcscmp(name.c_str(), display) != 0)
                continue;
            if (!match.empty())
                return {};
            match = path;
        } while (FindNextFileW(handle.get(), &data));

        return GetLastError() == ERROR_NO_MORE_FILES ? match : std::wstring();
    }
}

HWND QDir::GetFocusedList(HWND hwnd)
{
    const auto list = FocusedShellList(hwnd);
    if (!list)
        return nullptr;

    DWORD pid;
    if (!GetWindowThreadProcessId(hwnd, &pid))
        return nullptr;
    CHandle process(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid));
    WCHAR path[MAX_PATH];
    DWORD length = _countof(path);
    if (!process || !QueryFullProcessImageNameW(process, 0, path, &length))
        return nullptr;

    auto file = wcsrchr(path, L'\\');
    if (!file || (_wcsicmp(file + 1, L"Q-Dir.exe") && _wcsicmp(file + 1, L"Q-Dir_x64.exe")))
        return nullptr;

    return list;
}

void QDir::GetSelected(PWCHAR buffer)
{
    const auto frame = GetForegroundWindow();
    const auto list = GetFocusedList(frame);
    if (!list)
        return;

    // Other panes keep their selection. Only use the focused list's own pane.
    auto pane = GetParent(list);
    while (pane && pane != frame && !HasClass(pane, L"#32770"))
        pane = GetParent(pane);
    if (!pane || pane == frame)
        return;

    HWND address = nullptr;
    EnumChildWindows(pane, FindAddress, reinterpret_cast<LPARAM>(&address));
    if (!address)
        return;

    auto folder = ReadFolder(address);
    CComPtr<IAccessible> items;
    if (folder.empty() || FAILED(AccessibleObjectFromWindow(list, OBJID_CLIENT, IID_PPV_ARGS(&items))))
        return;

    auto name = SelectedName(items);
    auto path = ResolveItem(folder, name);
    if (!path.empty() && path.size() < MAX_PATH_EX && name == SelectedName(items) &&
        folder == ReadFolder(address) && GetForegroundWindow() == frame && FocusedShellList(frame) == list)
        wcscpy_s(buffer, MAX_PATH_EX, path.c_str());
}
