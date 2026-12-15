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

using QuickLook.Common.ExtensionMethods;
using QuickLook.Common.Helpers;
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace QuickLook.Plugin.TorrentViewer;

public partial class TorrentInfoPanel : UserControl
{
    readonly string _translationFile;
    string _magnet = string.Empty;

    public TorrentInfoPanel()
    {
        InitializeComponent();
        _translationFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty, "Translations.config");
    }

    public void Load(string path)
    {
        try
        {
            var info = TorrentReader.Read(path);
            if (string.IsNullOrWhiteSpace(info.Name))
                info.Name = Path.GetFileNameWithoutExtension(path);

            treeTitle.Text = info.Name;
            treeTitle.ToolTip = info.Name;
            totalCount.Text = string.Format(T("TOTAL_COUNT"), info.Files.Count);
            totalSize.Text = string.Format(T("TOTAL_SIZE"), info.TotalSize.ToPrettySize(2));

            _magnet = info.Magnet ?? string.Empty;
            copyButton.ToolTip = _magnet;
            copyButton.Visibility = _magnet.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            fileList.Visibility = Visibility.Visible;
            errorText.Visibility = Visibility.Collapsed;
            foreach (var file in info.Files)
                file.SizeText = file.Size.ToPrettySize(2);
            fileList.ItemsSource = info.Files;
        }
        catch (Exception ex)
        {
            treeTitle.Text = Path.GetFileName(path);
            copyButton.Visibility = Visibility.Collapsed;
            fileList.Visibility = Visibility.Collapsed;
            fileList.ItemsSource = null;
            totalCount.Text = string.Empty;
            totalSize.Text = string.Empty;
            errorText.Visibility = Visibility.Visible;
            errorText.Text = T("PARSE_ERROR") + Environment.NewLine + ex.Message;
        }
    }

    public void Dispose()
    {
        FileIcons.Clear();
    }

    void CopyMagnet_Click(object sender, RoutedEventArgs e)
    {
        if (_magnet.Length == 0)
            return;

        try
        {
            Clipboard.SetText(_magnet);
        }
        catch (Exception)
        {
        }
    }

    string T(string id) => TranslationHelper.Get(id, _translationFile);
}
