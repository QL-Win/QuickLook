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
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickLook.Plugin.AppViewer.Controls;

/// <summary>
/// Read-only text that looks like a <see cref="TextBlock"/> and can be highlighted and copied.
/// Ported from Wpf.Ui.Violeta <c>SelectableTextBlock</c>.
/// </summary>
public class SelectableTextBlock : TextBox
{
    static SelectableTextBlock()
    {
        IsReadOnlyProperty.OverrideMetadata(
            typeof(SelectableTextBlock),
            new FrameworkPropertyMetadata(true));

        IsTabStopProperty.OverrideMetadata(
            typeof(SelectableTextBlock),
            new FrameworkPropertyMetadata(false));

        CursorProperty.OverrideMetadata(
            typeof(SelectableTextBlock),
            new FrameworkPropertyMetadata(Cursors.IBeam));
    }

    public SelectableTextBlock()
    {
        SpellCheck.IsEnabled = false;
        IsUndoEnabled = false;
        ContextMenu = CreateContextMenu();
    }

    private static ContextMenu CreateContextMenu()
    {
        string domain = Assembly.GetExecutingAssembly().GetName().Name;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem
        {
            Header = TranslationHelper.Get("COPY", domain: domain),
            Command = ApplicationCommands.Copy,
        });
        menu.Items.Add(new MenuItem
        {
            Header = TranslationHelper.Get("SELECT_ALL", domain: domain),
            Command = ApplicationCommands.SelectAll,
        });
        return menu;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // This control does not scroll. Leave the wheel for the parent viewer.
    }
}
