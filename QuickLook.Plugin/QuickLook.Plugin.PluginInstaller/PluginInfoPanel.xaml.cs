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

using PureSharpCompress.Archives;
using PureSharpCompress.Archives.Zip;
using PureSharpCompress.Common;
using PureSharpCompress.Readers;
using QuickLook.Common.ExtensionMethods;
using QuickLook.Common.Plugin;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Xml;

namespace QuickLook.Plugin.PluginInstaller;

public partial class PluginInfoPanel : UserControl
{
    private readonly ContextObject _context;
    private readonly string _path;
    private string _namespace;

    public PluginInfoPanel(string path, ContextObject context)
    {
        InitializeComponent();

        _path = path;
        _context = context;
        ReadInfo();

        btnInstall.Click += BtnInstall_Click;
        btnRestart.Click += BtnRestartNow_Click;
    }

    private void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        btnInstall.Content = "Installing ...";
        btnInstall.IsEnabled = false;

        var t = DoInstall();
        t.ContinueWith(_ =>
            Dispatcher.BeginInvoke(() =>
            {
                btnInstall.Content = "Done! Please restart QuickLook.";
                btnRestart.Visibility = Visibility.Visible;
            }));
        t.Start();
    }

    private void BtnRestartNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo()
                {
                    FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AppDomain.CurrentDomain.FriendlyName),
                    WorkingDirectory = Environment.CurrentDirectory,
                    UseShellExecute = true,
                },
            };
            process.Start();
        }
        catch (Win32Exception)
        {
            return;
        }
        Process.GetCurrentProcess().Kill();
        Environment.Exit('r' + 'e' + 's' + 't' + 'a' + 'r' + 't');
    }

    private Task DoInstall()
    {
        var targetFolder = Path.Combine(App.UserPluginPath, _namespace);
        return new Task(() =>
        {
            CleanUp();

            try
            {
                using var archive = ZipArchive.Open(_path, new ReaderOptions());
                archive.WriteToDirectory(targetFolder, new ExtractionOptions
                {
                    ExtractFullPath = true,
                    Overwrite = true,
                });
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() => description.Text = ex.Message));
                Dispatcher.BeginInvoke(new Action(() => btnInstall.Content = "Installation failed."));
                CleanUp();
            }
        });

        void CleanUp()
        {
            if (!Directory.Exists(targetFolder))
            {
                Directory.CreateDirectory(targetFolder);
                return;
            }

            try
            {
                Directory.GetFiles(targetFolder, "*", SearchOption.AllDirectories)
                    .ForEach(file => File.Move(file,
                        Path.Combine(Path.GetDirectoryName(file), Guid.NewGuid() + ".to_be_deleted")));
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() => description.Text = ex.Message));
                Dispatcher.BeginInvoke(new Action(() => btnInstall.Content = "Installation failed."));
            }
        }
    }

    private void ReadInfo()
    {
        filename.Text = Path.GetFileNameWithoutExtension(_path);

        var xml = LoadXml(GetFileFromZip(_path, "QuickLook.Plugin.Metadata.config"));

        _namespace = GetString(xml, @"/Metadata/Namespace");

        var okay = _namespace != null && _namespace.StartsWith("QuickLook.Plugin.");

        filename.Text = okay ? _namespace : "Invalid plugin.";
        version.Text = "Version " + GetString(xml, @"/Metadata/Version", "not defined");
        description.Text = GetString(xml, @"/Metadata/Description", string.Empty);

        btnInstall.Visibility = okay ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string GetString(XmlNode xml, string xpath, string def = null)
    {
        var n = xml?.SelectSingleNode(xpath);

        return n?.InnerText ?? def;
    }

    private static XmlDocument LoadXml(Stream data)
    {
        var doc = new XmlDocument();
        try
        {
            doc.Load(data);
            return doc;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static MemoryStream GetFileFromZip(string archive, string entry)
    {
        var ms = new MemoryStream();

        try
        {
            using (var zip = ZipArchive.Open(archive, new ReaderOptions()))
            {
                var normalizedEntry = entry.Replace('\\', '/');
                var zipEntry = zip.Entries.FirstOrDefault(e =>
                    !e.IsDirectory &&
                    string.Equals(e.Key?.Replace('\\', '/'), normalizedEntry, StringComparison.OrdinalIgnoreCase));
                using (var s = zipEntry?.OpenEntryStream())
                {
                    s?.CopyTo(ms);
                }
            }
        }
        catch (Exception)
        {
            return ms;
        }

        ms.Position = 0;
        return ms;
    }
}
