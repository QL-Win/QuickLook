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
using System.Collections;
using System.Windows.Controls;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

public partial class ArchiveFileListView : UserControl, IDisposable
{
    public ArchiveFileListView()
    {
        InitializeComponent();

        typeHeader.Text = ArchiveTranslation.Get("Archive_Type", "Type");
        sizeHeader.Text = ArchiveTranslation.Get("Archive_OriginalSize", "Original size");
        dateHeader.Text = ArchiveTranslation.Get("Archive_ModifiedDate", "Modified date");
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        IconManager.ClearCache();
    }

    public void SetDataContext(object context)
    {
        treeGrid.DataContext = context;

        // Archives usually have a single top-level folder. Expand it on the model so the state is kept
        // when the virtualized container is recreated while scrolling.
        if (context is not IEnumerable items)
            return;

        ArchiveFileEntry only = null;
        var count = 0;

        foreach (var item in items)
        {
            if (item is not ArchiveFileEntry entry)
                continue;

            only = entry;

            if (++count > 1)
                return;
        }

        if (count == 1 && only != null)
            only.IsExpanded = true;
    }
}
