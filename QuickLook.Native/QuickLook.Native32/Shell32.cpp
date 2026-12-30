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
#include "HelperMethods.h"
#include "DialogHook.h"
#include "Everything.h"
#include "DOpus.h"
#include "MultiCommander.h"
#include "IDMan.h"
#include "MisterDownloadManager.h"
#include "FilePilot.h"
#include "DeskBox.h"
#include "QDir.h"

using namespace std;

Shell32::FocusedWindowType Shell32::GetFocusedWindowType()
{
    auto hwndfg = GetForegroundWindow();

    if (HelperMethods::IsCursorActivated(hwndfg))
        return INVALID;

    WCHAR classBuffer[MAX_PATH] = { '\0' };
    if (FAILED(GetClassName(hwndfg, classBuffer, MAX_PATH)))
        return INVALID;

    if (wcscmp(classBuffer, MULTICMD_CLASS) == 0)
    {
        return MULTICOMMANDER;
    }
    if (wcscmp(classBuffer, L"dopus.lister") == 0)
    {
        return DOPUS;
    }
     if (Everything::MatchClass(classBuffer))
    {
        return EVERYTHING;
    }
    if (wcsncmp(classBuffer, L"ATL:", 4) == 0 && QDir::GetFocusedList(hwndfg))
        return QDIR;
    if (wcscmp(classBuffer, L"Window Class") == 0 && MisterDownloadManager::MatchWindow(hwndfg))
        return MDM;
    if (FilePilot::MatchWindow(hwndfg))
    {
        return FILEPILOT;
    }
    if (wcscmp(classBuffer, L"WorkerW") == 0 || wcscmp(classBuffer, L"Progman") == 0)
    {
        if (FindWindowEx(hwndfg, nullptr, L"SHELLDLL_DefView", nullptr) != nullptr)
        {
            return DESKTOP;
        }
    }
    if (wcscmp(classBuffer, L"ExploreWClass") == 0 || wcscmp(classBuffer, L"CabinetWClass") == 0)
    {
        if (!HelperMethods::IsExplorerSearchBoxFocused())
        {
            return EXPLORER;
        }
    }
    if (wcscmp(classBuffer, L"#32770") == 0)
    {
        WCHAR titleBuffer[512] = { L'\0' };
        GetWindowText(hwndfg, titleBuffer, 512);
        if (wcsncmp(titleBuffer, L"Internet Download Manager", 25) == 0)
        {
            return IDM;
        }

        if (FindWindowEx(hwndfg, nullptr, L"DUIViewWndClassName", nullptr) != nullptr)
        {
            if (!HelperMethods::IsExplorerSearchBoxFocused())
            {
                return DIALOG;
            }
        }
    }
    if (DeskBox::MatchWindow(hwndfg))
    {
        return DESKBOX;
    }

    return INVALID;
}

namespace
{
    struct ScopedComInit
    {
        HRESULT hr;
        ScopedComInit() : hr(CoInitialize(nullptr)) {}
        ~ScopedComInit() { if (SUCCEEDED(hr)) CoUninitialize(); }
    };
}

// Only a successful count of zero means that Space should just select an item.
int Shell32::GetSelectionCount(FocusedWindowType type, HWND hwnd)
{
    ScopedComInit com;
    if (FAILED(com.hr) || !hwnd || hwnd != GetForegroundWindow() || (type != DESKTOP && type != EXPLORER))
        return -1;

    auto browser = type == DESKTOP ? getDesktopBrowser() : getExplorerBrowser(hwnd);
    CComPtr<IShellView> view;
    if (!browser || FAILED(browser->QueryActiveShellView(&view)) || !view)
        return -1;

    CComQIPtr<IFolderView> folder(view);
    int count = -1;
    if (!folder || folder->ItemCount(SVGIO_SELECTION, &count) != S_OK || hwnd != GetForegroundWindow())
        return -1;

    return count;
}

void Shell32::GetCurrentSelection(PWCHAR buffer)
{
    ScopedComInit com;

    const auto type = GetFocusedWindowType();
    switch (type)
    {
    case DESKTOP:
    case EXPLORER:
    {
        auto browser = type == DESKTOP ? getDesktopBrowser() : getExplorerBrowser(GetForegroundWindow());
        if (browser)
            HelperMethods::GetSelectedInternal(browser, buffer);
        break;
    }
    case DIALOG:
        DialogHook::GetSelected(buffer);
        break;
    case EVERYTHING:
        Everything::GetSelected(buffer);
        break;
    case DOPUS:
        DOpus::GetSelected(buffer);
        break;
    case MULTICOMMANDER:
        MultiCommander::GetSelected(buffer);
        break;
    case IDM:
        IDMan::GetSelected(buffer);
        break;
    case MDM:
        MisterDownloadManager::GetSelected(buffer);
        break;
    case FILEPILOT:
        FilePilot::GetSelected(buffer);
        break;
    case QDIR:
        QDir::GetSelected(buffer);
        break;
    case DESKBOX:
        DeskBox::GetSelected(buffer);
        break;
    default:
        break;
    }
}

CComPtr<IShellBrowser> Shell32::getExplorerBrowser(HWND hwndfgw)
{
    CComPtr<IShellWindows> psw;
    if (FAILED(psw.CoCreateInstance(CLSID_ShellWindows)))
        return nullptr;

    // Background tabs can also be visible. Explorer keeps the active tab first
    // in Z order, which can differ from the IShellWindows enumeration order.
    auto tab = FindWindowEx(hwndfgw, nullptr, L"ShellTabWindowClass", nullptr);
    while (tab && !IsWindowVisible(tab))
        tab = FindWindowEx(hwndfgw, tab, L"ShellTabWindowClass", nullptr);
    const auto target = tab ? tab : hwndfgw;

    auto count = 0L;
    psw->get_Count(&count);

    for (auto i = 0; i < count; i++)
    {
        VARIANT vi;
        VariantInit(&vi);
        V_VT(&vi) = VT_I4;
        V_I4(&vi) = i;

        CComPtr<IDispatch> pdisp;
        if (S_OK != psw->Item(vi, &pdisp) || !pdisp)
            continue;

        CComPtr<IServiceProvider> psp;
        if (FAILED(pdisp->QueryInterface(IID_IServiceProvider, reinterpret_cast<void**>(&psp))))
            continue;

        CComPtr<IShellBrowser> psb;
        if (FAILED(psp->QueryService(IID_IShellBrowser, IID_IShellBrowser, reinterpret_cast<LPVOID*>(&psb))))
            continue;

        HWND phwnd;
        if (FAILED(psb->GetWindow(&phwnd)) || phwnd != target)
            continue;

        if (HelperMethods::IsCursorActivated(0))
            continue;

        return psb;
    }
    return nullptr;
}

CComPtr<IShellBrowser> Shell32::getDesktopBrowser()
{
    CComPtr<IShellWindows> psw;
    CComPtr<IWebBrowserApp> pwba;

    if (FAILED(psw.CoCreateInstance(CLSID_ShellWindows)))
        return nullptr;

    VARIANT pvarLoc;
    VariantInit(&pvarLoc);
    long phwnd;
    if (psw->FindWindowSW(&pvarLoc, &pvarLoc, SWC_DESKTOP, &phwnd, SWFO_NEEDDISPATCH, reinterpret_cast<IDispatch**>(
        &pwba)) != S_OK || !pwba)
        return nullptr;

    if (HelperMethods::IsCursorActivated(reinterpret_cast<HWND>(LongToHandle(phwnd))))
        return nullptr;

    CComPtr<IServiceProvider> psp;
    if (FAILED(pwba->QueryInterface(IID_IServiceProvider, reinterpret_cast<void**>(&psp))))
        return nullptr;

    CComPtr<IShellBrowser> psb;
    if (FAILED(psp->QueryService(IID_IShellBrowser, IID_IShellBrowser, reinterpret_cast<LPVOID*>(&psb))))
        return nullptr;

    return psb;
}
