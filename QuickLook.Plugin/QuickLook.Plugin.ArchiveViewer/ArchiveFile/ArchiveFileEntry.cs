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
using System.Collections.Generic;
using System.Linq;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

public class ArchiveFileEntry : IComparable<ArchiveFileEntry>
{
    private readonly ArchiveFileEntry _parent;
    private int _cachedDepth = -1;
    private int _cachedLevel = -1;

    public ArchiveFileEntry(string name, bool isFolder, ArchiveFileEntry parent = null)
    {
        Name = name;
        IsFolder = isFolder;

        _parent = parent;

        if (_parent == null)
            return;

        // Archives can contain duplicate paths, or names that compare equal in the current culture.
        // SortedList would throw on such a duplicate, so give the later sibling a unique display name
        // instead of failing the whole preview.
        var baseName = name ?? string.Empty;
        var suffix = 2;
        Name = baseName;

        while (_parent.Children.ContainsKey(this))
            Name = AppendSuffix(baseName, suffix++);

        _parent.Children.Add(this, false);
    }

    private static string AppendSuffix(string name, int suffix)
    {
        // Keep the extension last: the Type column and the icon lookup derive the file type from it.
        var extension = Extensions.GetFileExtension(name);

        if (extension.Length == 0)
            return $"{name} ({suffix})";

        var stemLength = name.Length - extension.Length - 1;
        return $"{name.Substring(0, stemLength)} ({suffix}).{extension}";
    }

    /// <summary>
    ///     Expansion state of the tree node. Bound to <c>TreeViewItem.IsExpanded</c> so the state survives
    ///     container virtualization / recycling.
    /// </summary>
    public bool IsExpanded { get; set; }

    public SortedList<ArchiveFileEntry, bool> Children { get; set; } = [];

    public string Name { get; set; }
    public bool Encrypted { get; set; }
    public bool IsFolder { get; set; }
    public ulong Size { get; set; }
    public DateTime ModifiedDate { get; set; }

    /// <summary>
    /// Returns the maximum depth of all siblings
    /// </summary>
    public int Level
    {
        get
        {
            if (_cachedLevel != -1)
                return _cachedLevel;

            if (_parent == null)
                _cachedLevel = GetDepth();
            else
                _cachedLevel = _parent.Level - 1;

            return _cachedLevel;
        }
    }

    public int CompareTo(ArchiveFileEntry other)
    {
        if (IsFolder == other.IsFolder)
            return string.Compare(Name, other.Name, StringComparison.CurrentCulture);

        if (IsFolder)
            return -1;

        return 1;
    }

    /// <summary>
    /// Returns the number of nodes in the longest path to a leaf
    /// </summary>
    private int GetDepth()
    {
        if (_cachedDepth != -1)
            return _cachedDepth;

        var max = Children.Keys.Count == 0 ? 0 : Children.Keys.Max(r => r.GetDepth());
        _cachedDepth = max + 1;
        return _cachedDepth;
    }

    public override string ToString()
    {
        if (IsFolder)
            return $"{Name}";

        var en = Encrypted ? "*" : string.Empty;
        return $"{Name}{en},{IsFolder},{Size},{ModifiedDate}";
    }
}
