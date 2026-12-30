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

#include "stdafx.h"
#include "MisterDownloadManager.h"
#include "JsonReader.h"
#include <UIAutomation.h>
#include <mutex>
#include <string>
#include <vector>

#pragma comment(lib, "UIAutomationCore.lib")

namespace
{
    bool GetExecutable(HWND hwnd, WCHAR (&path)[MAX_PATH_EX])
    {
        DWORD pid;
        if (!GetWindowThreadProcessId(hwnd, &pid))
            return false;

        CHandle process(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid));
        DWORD length = _countof(path);
        if (!process || !QueryFullProcessImageNameW(process, 0, path, &length))
            return false;

        const auto name = wcsrchr(path, L'\\');
        return name && _wcsicmp(name + 1, L"misterdownloadmanager.exe") == 0;
    }

    CComPtr<IUIAutomationElement> GetSelectedRow(HWND hwnd)
    {
        CComPtr<IUIAutomation> automation;
        if (FAILED(automation.CoCreateInstance(CLSID_CUIAutomation8)) &&
            FAILED(automation.CoCreateInstance(CLSID_CUIAutomation)))
            return nullptr;

        CComPtr<IUIAutomationElement> root, list;
        CComPtr<IUIAutomationCondition> condition;
        CComPtr<IUIAutomationSelectionPattern> selection;
        CComPtr<IUIAutomationElementArray> rows;
        int count = 0;
        if (FAILED(automation->ElementFromHandle(hwnd, &root)) || !root ||
            FAILED(automation->CreatePropertyCondition(UIA_AutomationIdPropertyId, CComVariant(L"downloads"), &condition)) ||
            FAILED(root->FindFirst(TreeScope_Descendants, condition, &list)) || !list ||
            FAILED(list->GetCurrentPatternAs(UIA_SelectionPatternId, IID_PPV_ARGS(&selection))) || !selection ||
            FAILED(selection->GetCurrentSelection(&rows)) || !rows ||
            FAILED(rows->get_Length(&count)) || count != 1)
            return nullptr;

        CComPtr<IUIAutomationElement> row;
        rows->GetElement(0, &row);
        return row;
    }

    std::wstring GetListPath(PCWSTR executable)
    {
        WCHAR directory[MAX_PATH_EX];
        const auto length = GetEnvironmentVariableW(L"MDM_DATA_DIR", directory, _countof(directory));
        if (length >= _countof(directory))
            return {};
        if (length)
            return std::wstring(directory) + L"\\downloads.json";

        // A portable installation keeps its history beside the executable.
        std::wstring portable(executable, wcsrchr(executable, L'\\') + 1);
        portable += L"data";
        const auto attributes = GetFileAttributesW(portable.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY))
            return portable + L"\\downloads.json";

        CComHeapPtr<WCHAR> roaming;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &roaming)))
            return {};
        return std::wstring(roaming) + L"\\misterdownloadmanager\\downloads.json";
    }

    struct Download
    {
        std::wstring prefix;
        std::wstring destination;
    };

    bool ReadDownload(JsonReader& reader, std::vector<Download>& downloads)
    {
        std::wstring name, status, destination;
        const bool valid = reader.ReadObject([&](const std::wstring& key)
        {
            if (key == L"file_name")
                return name.empty() && reader.ReadString(name);
            if (key == L"dest")
                return destination.empty() && reader.ReadString(destination);
            if (key == L"status")
                return status.empty() && reader.ReadString(status);
            return reader.SkipValue();
        });
        if (!valid || name.empty() || status.empty())
            return false;

        // MDM joins the filename, localized status and size with ", ". A filename
        // can contain the delimiter, so match the entire saved name.
        name += L", ";
        if (status != L"Complete")
            destination.clear();
        downloads.push_back({ std::move(name), std::move(destination) });
        return true;
    }

    std::wstring ReadUtf8(HANDLE file, DWORD size)
    {
        std::string bytes(size, '\0');
        DWORD read;
        if (!size || !ReadFile(file, &bytes[0], size, &read, nullptr) || read != size)
            return {};

        std::wstring text(size, L'\0');
        text.resize(MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes.data(), size, &text[0], size));
        return text;
    }

    bool ReadList(HANDLE file, DWORD size, std::vector<Download>& downloads)
    {
        JsonReader reader(ReadUtf8(file, size));
        bool found = false;
        const bool valid = reader.ReadObject([&](const std::wstring& key)
        {
            if (key != L"items")
                return reader.SkipValue();
            if (found)
                return false;
            found = true;
            return reader.ReadArray([&] { return ReadDownload(reader, downloads); });
        });
        return valid && found && reader.AtEnd();
    }

    std::wstring ResolvePath(const std::wstring& path, const std::wstring& label)
    {
        HANDLE handle = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                    nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (handle == INVALID_HANDLE_VALUE)
            return {};
        CHandle file(handle);
        BY_HANDLE_FILE_INFORMATION info;
        if (!GetFileInformationByHandle(file, &info) || info.nFileSizeHigh || info.nFileSizeLow > INT_MAX)
            return {};

        // FocusMonitor polls twice a second. Cache only the fields needed for matching.
        static std::mutex mutex;
        static std::wstring cachedPath;
        static BY_HANDLE_FILE_INFORMATION cachedInfo = {};
        static std::vector<Download> downloads;
        std::lock_guard<std::mutex> lock(mutex);
        if (path != cachedPath || info.nFileSizeLow != cachedInfo.nFileSizeLow ||
            info.nFileIndexHigh != cachedInfo.nFileIndexHigh || info.nFileIndexLow != cachedInfo.nFileIndexLow ||
            CompareFileTime(&info.ftLastWriteTime, &cachedInfo.ftLastWriteTime) != 0)
        {
            std::vector<Download> updated;
            if (!ReadList(file, info.nFileSizeLow, updated))
                return {};
            cachedPath = path;
            cachedInfo = info;
            downloads.swap(updated);
        }

        // An incomplete download with the same name also makes the selection ambiguous.
        const Download* match = nullptr;
        for (const auto& download : downloads)
        {
            if (label.compare(0, download.prefix.size(), download.prefix) != 0)
                continue;
            if (match)
                return {};
            match = &download;
        }
        return match ? match->destination : std::wstring();
    }

    bool IsExistingFile(const std::wstring& path)
    {
        if (path.empty() || path.size() >= MAX_PATH_EX || path.find(L'\0') != std::wstring::npos)
            return false;

        WCHAR full[MAX_PATH_EX];
        if (GetFullPathNameW(path.c_str(), _countof(full), full, nullptr) != path.size() || path != full)
            return false;
        const auto attributes = GetFileAttributesW(full);
        return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
    }
}

bool MisterDownloadManager::MatchWindow(HWND hwnd)
{
    constexpr WCHAR prefix[] = L"Mister Download Manager ";
    WCHAR title[64], executable[MAX_PATH_EX];
    return GetWindowTextW(hwnd, title, _countof(title)) &&
           wcsncmp(title, prefix, _countof(prefix) - 1) == 0 && GetExecutable(hwnd, executable);
}

void MisterDownloadManager::GetSelected(PWCHAR buffer)
{
    const auto hwnd = GetForegroundWindow();
    WCHAR executable[MAX_PATH_EX];
    if (!GetExecutable(hwnd, executable))
        return;

    try
    {
        const auto row = GetSelectedRow(hwnd);
        BOOL focused = FALSE;
        CComBSTR label;
        if (!row || FAILED(row->get_CurrentHasKeyboardFocus(&focused)) || !focused ||
            FAILED(row->get_CurrentName(&label)) || !label.Length())
            return;

        const auto path = ResolvePath(GetListPath(executable), std::wstring(label, label.Length()));
        if (IsExistingFile(path) && GetForegroundWindow() == hwnd)
            wcscpy_s(buffer, MAX_PATH_EX, path.c_str());
    }
    catch (...)
    {
        // An unreadable or invalid download list must not escape the native DLL.
    }
}
