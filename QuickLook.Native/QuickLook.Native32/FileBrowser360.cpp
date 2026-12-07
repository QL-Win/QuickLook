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
#include "FileBrowser360.h"
#include "HelperMethods.h"
#include "WoW64HookHelper.h"

#include <mutex>

#pragma comment(linker, "/SECTION:.shared,RWS")
#pragma data_seg(".shared")
static HHOOK ghHook360 = nullptr;
#pragma data_seg()

namespace
{
    constexpr PCWSTR FILEBROWSER360_WND_CLASS = L"360FileBrowserWndClass";
    constexpr PCWSTR EXPLORER360_FRAME_CLASS = L"360ExplorerFrame";
    constexpr PCWSTR EXPLORER360_VIEW_CLASS = L"360ExplorerView";
    constexpr PCWSTR SHARED_MEM_NAME = L"QUICKLOOK_FILEBROWSER360_MEM";
    constexpr PCWSTR WOW64_SHARED_MEM_NAME = L"QUICKLOOK_WOW64HOOKHELPER_MEM";
    constexpr PCWSTR HOOK_NOTIFY_MSG_NAME = L"WM_QUICKLOOK_FILEBROWSER360_HOOK_MSG";
    constexpr PCWSTR WOW64_HOOK_NOTIFY_MSG_NAME = L"WM_QUICKLOOK_HOOK_NOTIFY_MSG";
    constexpr int MAX_CLASS_NAME_LEN = 256;
    constexpr int MAX_PARENT_WALK_DEPTH = 16;
    constexpr UINT HOOK_SEND_TIMEOUT_MS = 1000;

    std::mutex g_hookMutex;

    UINT GetHookNotifyMessage()
    {
        static UINT msg = RegisterWindowMessageW(HOOK_NOTIFY_MSG_NAME);
        return msg;
    }

    bool StartsWithInsensitive(PCWSTR value, PCWSTR prefix)
    {
        if (value == nullptr || prefix == nullptr)
            return false;

        return _wcsnicmp(value, prefix, wcslen(prefix)) == 0;
    }

    bool IsTextInputClass(PCWSTR className)
    {
        if (className == nullptr || className[0] == L'\0')
            return false;

        return StartsWithInsensitive(className, L"Edit") ||
               StartsWithInsensitive(className, L"RichEdit") ||
               StartsWithInsensitive(className, L"Windows.UI.Core.CoreWindow");
    }

    bool IsFileBrowser360Process(HWND hwnd)
    {
        DWORD processId = 0;
        GetWindowThreadProcessId(hwnd, &processId);
        if (processId == 0)
            return true;

        auto process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId);
        if (process == nullptr)
            return true;

        WCHAR processPath[MAX_PATH_EX] = { L'\0' };
        DWORD processPathLength = MAX_PATH_EX;
        const auto success = QueryFullProcessImageNameW(process, 0, processPath, &processPathLength);
        CloseHandle(process);

        if (!success)
            return true;

        auto processName = wcsrchr(processPath, L'\\');
        processName = processName == nullptr ? processPath : processName + 1;

        return StartsWithInsensitive(processName, L"360FileBrowser");
    }

    bool IsFileBrowser360WindowClass(PCWSTR className)
    {
        if (className == nullptr || className[0] == L'\0')
            return false;

        return wcscmp(className, FILEBROWSER360_WND_CLASS) == 0 ||
               wcscmp(className, EXPLORER360_FRAME_CLASS) == 0 ||
               wcscmp(className, EXPLORER360_VIEW_CLASS) == 0;
    }

    bool IsDefViewWindow(HWND hwnd)
    {
        if (hwnd == nullptr || !IsWindow(hwnd))
            return false;

        WCHAR className[MAX_CLASS_NAME_LEN] = { L'\0' };
        if (GetClassNameW(hwnd, className, MAX_CLASS_NAME_LEN) == 0)
            return false;

        return wcscmp(className, L"SHELLDLL_DefView") == 0;
    }

    BOOL CALLBACK FindVisibleDefViewProc(HWND hwnd, LPARAM lParam)
    {
        if (IsWindowVisible(hwnd) && IsDefViewWindow(hwnd))
        {
            *reinterpret_cast<HWND*>(lParam) = hwnd;
            return FALSE;
        }
        return TRUE;
    }
    struct OwnedSearchCtx
    {
        HWND owner;
        HWND found;
    };

    BOOL CALLBACK FindOwnedFrameDefViewProc(HWND hwnd, LPARAM lParam)
    {
        auto* ctx = reinterpret_cast<OwnedSearchCtx*>(lParam);
        if (!IsWindowVisible(hwnd))
            return TRUE;

        if (GetWindow(hwnd, GW_OWNER) != ctx->owner)
            return TRUE;

        WCHAR className[MAX_CLASS_NAME_LEN] = { L'\0' };
        if (GetClassNameW(hwnd, className, MAX_CLASS_NAME_LEN) == 0)
            return TRUE;

        if (wcscmp(className, EXPLORER360_FRAME_CLASS) == 0 ||
            wcscmp(className, EXPLORER360_VIEW_CLASS) == 0)
        {
            EnumChildWindows(hwnd, FindVisibleDefViewProc, reinterpret_cast<LPARAM>(&ctx->found));
            if (ctx->found != nullptr)
                return FALSE;
        }
        return TRUE;
    }
}

bool FileBrowser360::MatchWindow(HWND hwnd)
{
    if (hwnd == nullptr || !IsWindow(hwnd))
        return false;

    WCHAR className[MAX_CLASS_NAME_LEN] = { L'\0' };
    if (GetClassNameW(hwnd, className, MAX_CLASS_NAME_LEN) == 0)
        return false;

    if (!IsFileBrowser360WindowClass(className))
        return false;

    if (!IsFileBrowser360Process(hwnd))
        return false;

    const auto tid = GetWindowThreadProcessId(hwnd, nullptr);
    GUITHREADINFO gti = { sizeof(gti) };
    if (GetGUIThreadInfo(tid, &gti) && gti.hwndFocus != nullptr)
    {
        WCHAR focusClass[MAX_CLASS_NAME_LEN] = { L'\0' };
        if (GetClassNameW(gti.hwndFocus, focusClass, MAX_CLASS_NAME_LEN) > 0 &&
            IsTextInputClass(focusClass))
        {
            return false;
        }
    }

    return FindActiveDefView(hwnd) != nullptr;
}

HWND FileBrowser360::FindActiveDefView(HWND hwndRoot)
{
    if (hwndRoot == nullptr)
        return nullptr;

    const auto tid = GetWindowThreadProcessId(hwndRoot, nullptr);
    GUITHREADINFO gti = { sizeof(gti) };
    if (GetGUIThreadInfo(tid, &gti) && gti.hwndFocus != nullptr)
    {
        auto cur = gti.hwndFocus;
        for (int depth = 0; depth < MAX_PARENT_WALK_DEPTH && cur != nullptr; depth++)
        {
            if (IsWindowVisible(cur) && IsDefViewWindow(cur))
            {
                const auto root = GetAncestor(cur, GA_ROOT);
                if (IsChild(hwndRoot, cur) || root == hwndRoot || GetWindow(root, GW_OWNER) == hwndRoot)
                    return cur;
            }

            if (cur == hwndRoot)
                break;

            cur = GetParent(cur);
        }
    }

    HWND found = nullptr;
    EnumChildWindows(hwndRoot, FindVisibleDefViewProc, reinterpret_cast<LPARAM>(&found));
    if (found != nullptr)
        return found;

    OwnedSearchCtx ctx = { hwndRoot, nullptr };
    EnumWindows(FindOwnedFrameDefViewProc, reinterpret_cast<LPARAM>(&ctx));
    return ctx.found;
}

void FileBrowser360::GetSelected(PWCHAR buffer)
{
    GetSelectedForWindow(GetForegroundWindow(), buffer);
}

void FileBrowser360::GetSelectedForWindow(HWND hwndfg, PWCHAR buffer)
{
    if (buffer == nullptr || HelperMethods::IsUWP())
        return;

    if (!MatchWindow(hwndfg))
        return;

    auto hwndDefView = FindActiveDefView(hwndfg);
    if (hwndDefView == nullptr)
        return;

    DWORD pid = 0;
    const auto tid = GetWindowThreadProcessId(hwndDefView, &pid);
    if (pid == 0 || tid == 0)
        return;

    auto hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (hProc == nullptr)
        return;

    BOOL isTargetWoW64 = FALSE;
    const auto gotTargetWow64 = IsWow64Process(hProc, &isTargetWoW64);
    CloseHandle(hProc);
    if (!gotTargetWow64)
        return;

    BOOL isSelfWoW64 = FALSE;
    if (!IsWow64Process(GetCurrentProcess(), &isSelfWoW64))
        return;

    if (isTargetWoW64 && !isSelfWoW64)
    {
        GetSelectedFromWoW64HookHelper(buffer);
        return;
    }

    const auto msgId = GetHookNotifyMessage();
    if (msgId == 0)
        return;

    std::lock_guard<std::mutex> lock(g_hookMutex);

    auto hMapFile = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                       MAX_PATH_EX * sizeof(WCHAR), SHARED_MEM_NAME);
    if (hMapFile == nullptr)
        return;

    auto sharedBuffer = static_cast<PWCHAR>(MapViewOfFile(hMapFile, FILE_MAP_ALL_ACCESS, 0, 0,
                                                          MAX_PATH_EX * sizeof(WCHAR)));
    if (sharedBuffer == nullptr)
    {
        CloseHandle(hMapFile);
        return;
    }

    sharedBuffer[0] = L'\0';

    if (ghHook360 != nullptr)
    {
        UnhookWindowsHookEx(ghHook360);
        ghHook360 = nullptr;
    }

    ghHook360 = SetWindowsHookExW(WH_CALLWNDPROC, MsgHookProc, ModuleFromAddress(MsgHookProc), tid);
    if (ghHook360 != nullptr)
    {
        SendMessageTimeoutW(hwndDefView, msgId, 0, 0, SMTO_ABORTIFHUNG | SMTO_BLOCK, HOOK_SEND_TIMEOUT_MS, nullptr);

        if (ghHook360 != nullptr)
        {
            UnhookWindowsHookEx(ghHook360);
            ghHook360 = nullptr;
        }
    }

    if (sharedBuffer[0] != L'\0')
        wcsncpy_s(buffer, MAX_PATH_EX, sharedBuffer, _TRUNCATE);

    UnmapViewOfFile(sharedBuffer);
    CloseHandle(hMapFile);
}

void FileBrowser360::GetSelectedFromWoW64HookHelper(PWCHAR buffer)
{
    if (!WoW64HookHelper::CheckStatus())
    {
        if (!WoW64HookHelper::Launch())
            return;
    }

    auto hHelperWnd = FindWindowExW(HWND_MESSAGE, nullptr, WoW64HookHelper::GetMsgWindowClassName(), nullptr);
    if (hHelperWnd == nullptr)
        return;

    auto hMapFile = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                       MAX_PATH_EX * sizeof(WCHAR), WOW64_SHARED_MEM_NAME);
    if (hMapFile == nullptr)
        return;

    auto sharedBuffer = static_cast<PWCHAR>(MapViewOfFile(hMapFile, FILE_MAP_ALL_ACCESS, 0, 0,
                                                          MAX_PATH_EX * sizeof(WCHAR)));
    if (sharedBuffer == nullptr)
    {
        CloseHandle(hMapFile);
        return;
    }

    sharedBuffer[0] = L'\0';

    const auto wow64Msg = RegisterWindowMessageW(WOW64_HOOK_NOTIFY_MSG_NAME);
    if (wow64Msg != 0)
        SendMessageTimeoutW(hHelperWnd, wow64Msg, 0, 0, SMTO_ABORTIFHUNG | SMTO_BLOCK, HOOK_SEND_TIMEOUT_MS, nullptr);

    if (sharedBuffer[0] != L'\0')
        wcsncpy_s(buffer, MAX_PATH_EX, sharedBuffer, _TRUNCATE);

    UnmapViewOfFile(sharedBuffer);
    CloseHandle(hMapFile);
}

HMODULE FileBrowser360::ModuleFromAddress(PVOID pv)
{
    MEMORY_BASIC_INFORMATION mbi = {};
    return VirtualQuery(pv, &mbi, sizeof(mbi)) != 0 ? static_cast<HMODULE>(mbi.AllocationBase) : nullptr;
}

LRESULT CALLBACK FileBrowser360::MsgHookProc(int nCode, WPARAM wParam, LPARAM lParam)
{
    if (nCode < 0)
        return CallNextHookEx(ghHook360, nCode, wParam, lParam);

    auto pMSG = reinterpret_cast<CWPSTRUCT*>(lParam);
    if (pMSG == nullptr || pMSG->message != GetHookNotifyMessage())
        return CallNextHookEx(ghHook360, nCode, wParam, lParam);

    if (ghHook360 != nullptr)
    {
        UnhookWindowsHookEx(ghHook360);
        ghHook360 = nullptr;
    }

    if (IsDefViewWindow(pMSG->hwnd))
    {
        auto* pUnk = reinterpret_cast<IUnknown*>(GetWindowLongPtrW(pMSG->hwnd, 0));
        if (pUnk != nullptr)
        {
            CComPtr<IShellView> psv;
            if (SUCCEEDED(pUnk->QueryInterface(IID_PPV_ARGS(&psv))))
            {
                CComPtr<IDataObject> dao;
                if (SUCCEEDED(psv->GetItemObject(SVGIO_SELECTION, IID_IDataObject, reinterpret_cast<void**>(&dao))))
                {
                    auto hMapFile = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, SHARED_MEM_NAME);
                    if (hMapFile != nullptr)
                    {
                        auto sharedBuffer = static_cast<PWCHAR>(MapViewOfFile(hMapFile, FILE_MAP_ALL_ACCESS, 0, 0,
                                                                              MAX_PATH_EX * sizeof(WCHAR)));
                        if (sharedBuffer != nullptr)
                        {
                            sharedBuffer[0] = L'\0';
                            HelperMethods::ObtainFirstItem(dao, sharedBuffer);
                            UnmapViewOfFile(sharedBuffer);
                        }
                        CloseHandle(hMapFile);
                    }
                }
            }
        }
    }

    return 0;
}
