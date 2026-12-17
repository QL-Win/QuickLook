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

using Microsoft.Win32;
using QuickLook.Common.Helpers;
using QuickLook.Helpers;
using QuickLook.Interop;
using QuickLook.NativeMethods;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Violeta.Appearance;
using Wpf.Ui.Violeta.Win32;

namespace QuickLook;

public partial class App : Application
{
    public static readonly string LocalDataPath = SettingHelper.LocalDataPath;
    public static readonly string UserPluginPath = Path.Combine(SettingHelper.LocalDataPath, @"QuickLook.Plugin\");
    public static readonly string AppFullPath = Assembly.GetExecutingAssembly().Location;
    public static readonly string AppPath = Path.GetDirectoryName(AppFullPath);
    public static readonly bool Is64Bit = Environment.Is64BitProcess;
    public static readonly bool IsArm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    public static readonly bool IsUWP = ProcessHelper.IsRunningAsUWP();
    public static readonly bool IsWin11 = Environment.OSVersion.Version >= new Version(10, 0, 21996);
    public static readonly bool IsWin10 = !IsWin11 && Environment.OSVersion.Version >= new Version(10, 0);
    public static readonly bool IsGPUInBlacklist = SystemHelper.IsGPUInBlacklist();
    public static readonly bool IsPortable = SettingHelper.IsPortableVersion();

    private bool _cleanExit = true;
    private bool _sessionCleanupDone;
    private Mutex _isRunning;
    private ExplorerTooltipSuppressor _tooltipSuppressor;

    static App()
    {
        // Compile what the previous run used at startup on spare cores, in parallel with the startup itself
        try
        {
            System.Runtime.ProfileOptimization.SetProfileRoot(SettingHelper.LocalDataPath);
            System.Runtime.ProfileOptimization.StartProfile("QuickLook.Startup.jitprofile");
        }
        catch
        {
            // data folder not writable yet: EnsureFolderWritable reports it
        }

        // Set the process render mode based on the user setting
        var processRenderMode = SettingHelper.Get("ProcessRenderMode", failsafe: (int)RenderMode.Default, "QuickLook");
        if (processRenderMode == (int)RenderMode.SoftwareOnly)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }

        // Support for System Media Transport Controls (SMTC)
        if (!IsUWP)
        {
            try
            {
                // Register an AppUserModelID before any window is created so the media flyout identifies QuickLook.
                AppUserModel.SetProcessAppUserModelId("QuickLook");
            }
            catch (Exception e)
            {
                ProcessHelper.WriteLog(e.ToString());
            }
        }

#if DEBUG
        // Debug DPI awareness for the process
        if (SHCore.GetProcessDpiAwareness(0, out SHCore.PROCESS_DPI_AWARENESS awareness) == 0)
            Debug.WriteLine($"Process DPI awareness: {awareness} ({(int)awareness})");
        else
            Debug.WriteLine("GetProcessDpiAwareness failed");

        if (User32.GetProcessDpiAwarenessContext(out User32.DPI_AWARENESS_CONTEXT dpiContext))
            Debug.WriteLine($"Process DPI awareness context: {dpiContext} ({(int)dpiContext})");
        else
            Debug.WriteLine("GetProcessDpiAwarenessContext failed");
#endif

        // Occurs when the resolution of an assembly fails
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            // Ignore the resource fails
            // e.g. "QuickLook.resources, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"
            if (e.Name.Contains(".resources,"))
            {
                return null;
            }

            try
            {
                // Manually resolve the assembly fails
                // https://github.com/QL-Win/QuickLook/issues/1618
                // e.g. "System.Memory, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"
                if (e.Name.Split(',').FirstOrDefault() is string assemblyName)
                {
                    foreach (var libPath in FetchFiles(AppDomain.CurrentDomain.BaseDirectory, assemblyName + ".dll"))
                    {
                        return Assembly.LoadFrom(libPath);
                    }
                }
            }
            catch
            {
                // There is no way to resolve it
            }

            return null;

            static IEnumerable<string> FetchFiles(string rootPath, string targetFileName)
            {
                foreach (var file in Directory.GetFiles(rootPath, "*" + Path.GetExtension(targetFileName), SearchOption.AllDirectories))
                {
                    if (string.Equals(Path.GetFileName(file), targetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        yield return file;
                    }
                }
            }
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!EnsureOSVersion()
         || !EnsureContextMenuRegistration(e.Args)
         || !EnsureFirstInstance(e.Args)
         || !EnsureFolderWritable(SettingHelper.LocalDataPath))
        {
            _cleanExit = false;
            Shutdown();
            return;
        }

        EnsureAppUserModelShortcut();

        RunListener(e);

        // First instance: run and preview this file
        if (e.Args.Any())
        {
            try
            {
                var path = Path.GetFullPath(e.Args.First());
                if (Directory.Exists(path) || File.Exists(path))
                    PipeServerManager.PostMessage(PipeMessages.Toggle, path);
            }
            catch
            {
                // Invalid path, ignore
            }
        }

        // Exception handling events which are not caught in the Task thread
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ProcessHelper.WriteLog(e.Exception.ToString());
            e.SetObserved();
        };

        // Exception handling events which are not caught in UI thread
        DispatcherUnhandledException += (_, e) =>
        {
            // https://learn.microsoft.com/en-us/troubleshoot/developer/dotnet/framework/general/wpf-render-thread-failures
            if (e.Exception.Message.StartsWith("UCEERR_RENDERTHREADFAILURE")
             && e.Exception.Message.Contains("0x88980406"))
            {
                ProcessHelper.WriteLog(e.Exception.ToString());

                // Under this exception, WPF rendering has crashed
                // and the user must be notified using native MessageBox
                var result = User32.MessageBoxW(
                    new WindowInteropHelper(Current.MainWindow).Handle,
                    $"""
                    {e.Exception.Message} was most often due to a lack of graphics resources or hardware/driver constraints when attempting to allocate large textures.

                    Although not usually recommended, would you prefer to use software rendering exclusively?
                    """,
                    "Fatal",
                    User32.MessageBoxType.YesNo | User32.MessageBoxType.IconError | User32.MessageBoxType.DefButton2
                );

                if (result == User32.MessageBoxResult.IDYES)
                {
                    SettingHelper.Set("ProcessRenderMode", (int)RenderMode.SoftwareOnly, "QuickLook");
                }

                TrayIconManager.GetInstance().Restart(forced: true);
                e.Handled = true;
                return;
            }

            try
            {
                ProcessHelper.WriteLog(e.Exception.ToString());
                Current?.Dispatcher?.BeginInvoke(() =>
                {
                    Wpf.Ui.Violeta.Controls.ExceptionReport.Show(e.Exception);
                });
            }
            catch (Exception ex)
            {
                ProcessHelper.WriteLog(ex.ToString());
            }
            finally
            {
                e.Handled = true;
            }
        };

        // Exception handling events which are not caught in Non-UI thread
        // Such as a child thread created by ourself
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                if (e.ExceptionObject is Exception ex)
                {
                    ProcessHelper.WriteLog(ex.ToString());
                    Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        Wpf.Ui.Violeta.Controls.ExceptionReport.Show(ex);
                    });
                }
            }
            catch (Exception ex)
            {
                ProcessHelper.WriteLog(ex.ToString());
            }
            finally
            {
                // Ignore
            }
        };

        // We should improve the performance of the CLI application
        // Therefore, the time-consuming initialization code can't be placed before `OnStartup`
        base.OnStartup(e);

        // Set initial theme based on system or user settings
        SetTheme(AppThemeHelper.GetSavedThemeMode());

        // Tear down SystemEvents before Windows kills the process on shutdown.
        // https://github.com/QL-Win/QuickLook/issues/1782
        // https://github.com/QL-Win/QuickLook/issues/2079
        SessionEnding += OnSessionEnding;

        // Initialize MessageBox patching
        MessageBoxPatcher.Initialize();

        CheckUpdate();

        CheckAndRegisterPluginIcon();
        ContextMenuRegistration.EnsureRegistered();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        ReleaseSystemEventHooks();

        // Leave the message loop before Windows tears COM down and DefWindowProc
        // throws 0xC0020001 from SystemEvents.WindowProc.
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSystemEventHooks();

        base.OnExit(e);

        if (!_cleanExit)
            return;

        _isRunning.ReleaseMutex();

        PipeServerManager.GetInstance().Dispose();
        InteropServer.GetInstance().Dispose();
        TrayIconManager.GetInstance().Dispose();
        KeystrokeDispatcher.GetInstance().Dispose();
        _tooltipSuppressor?.Dispose();
        ViewWindowManager.GetInstance().Dispose();
        ShellItemHelper.FlushPendingCleanup();
    }

    /// <summary>
    /// Drop <see cref="SystemEvents"/> subscriptions and destroy its broadcast window
    /// while COM is still alive. Safe to call more than once.
    /// </summary>
    private void ReleaseSystemEventHooks()
    {
        if (_sessionCleanupDone)
            return;

        _sessionCleanupDone = true;

        try
        {
            UxTheme.ApplyPreferredAppMode(isTracked: false);
        }
        catch (Exception ex)
        {
            ProcessHelper.WriteLog(ex.ToString());
        }

        try
        {
            ThemeManager.TrackSystemThemeChanges(false);
        }
        catch (Exception ex)
        {
            ProcessHelper.WriteLog(ex.ToString());
        }

        try
        {
            typeof(SystemEvents)
                .GetMethod("Shutdown", BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null)
                ?.Invoke(null, null);
        }
        catch (Exception ex)
        {
            ProcessHelper.WriteLog(ex.ToString());
        }
    }

    private bool EnsureOSVersion()
    {
        if (!ProcessHelper.IsOnWindows10S())
            return true;

        MessageBox.Show("This application does not run on Windows 10 S.");

        return false;
    }

    private bool EnsureContextMenuRegistration(string[] args)
    {
        if (!args.Any(arg => string.Equals(arg, "/register-context-menu", StringComparison.OrdinalIgnoreCase)))
            return true;

        try
        {
            ContextMenuRegistration.RegisterSynchronously();
        }
        catch (Exception ex)
        {
            ProcessHelper.WriteLog(ex.ToString());
        }

        return false;
    }

    private bool EnsureFolderWritable(string folder)
    {
        try
        {
            var path = FileHelper.CreateTempFile(folder);
            File.Delete(path);
        }
        catch
        {
            MessageBox.Show(string.Format(TranslationHelper.Get("APP_PATH_NOT_WRITABLE"), folder), "QuickLook",
                MessageBoxButton.OK, MessageBoxImage.Error);

            return false;
        }

        return true;
    }

    private bool EnsureFirstInstance(string[] args)
    {
        _isRunning = new Mutex(true, "QuickLook.App.Mutex", out bool isFirst);

        if (isFirst)
            return true;

        // Second instance: preview this file
        if (args.Any())
        {
            try
            {
                var path = Path.GetFullPath(args.First());
                if (Directory.Exists(path) || File.Exists(path))
                {
                    PipeServerManager.PostMessage(PipeMessages.Toggle, path, [.. args.Skip(1)]);
                    return false;
                }
            }
            catch
            {
                // Invalid path, continue to show duplicate message
            }
        }

        // Second instance: duplicate. Theme only this dialog so the preview CLI path stays fast.
        TaskDialog.SetTheme(AppThemeHelper.GetSavedThemeMode() switch
        {
            AppThemeMode.Dark => TaskDialogTheme.Dark,
            AppThemeMode.Light => TaskDialogTheme.Light,
            _ => TaskDialogTheme.System,
        });

        TaskDialogMessageBox.Show(
            TranslationHelper.Get("APP_SECOND_TEXT"),
            TranslationHelper.Get("APP_SECOND"),
            NativeMessageBoxButton.OK,
            NativeMessageBoxImage.Information);

        return false;
    }

    private void CheckUpdate()
    {
        if (SettingHelper.Get("DisableAutoUpdateCheck", false))
            return;

        if (DateTime.Now.Ticks - SettingHelper.Get<long>("LastUpdateTicks") < TimeSpan.FromDays(30).Ticks)
            return;

        _ = Task.Delay(120 * 1000).ContinueWith(_ => Updater.CheckForUpdates(true));
        SettingHelper.Set("LastUpdateTicks", DateTime.Now.Ticks);
    }

    private void CheckAndRegisterPluginIcon()
    {
        // TODO: only /register-plugin-icon command to register plugin icon immediately, and can be removed
        _ = Task.Delay(3000).ContinueWith(_ => PluginIconRegistrationHelper.CheckAndRegisterPluginIcon());
    }

    private static void EnsureAppUserModelShortcut()
    {
        // Portable builds never create a Start menu shortcut.
        // Installed builds create it at most once; if the user deletes it, do not recreate it.
        if (IsUWP || IsPortable)
            return;

        try
        {
            if (SettingHelper.Get("AppUserModelShortcutProvisioned", false))
                return;

            if (AppUserModel.EnsureShortcut("QuickLook", "QuickLook"))
                SettingHelper.Set("AppUserModelShortcutProvisioned", true);
        }
        catch (Exception e)
        {
            ProcessHelper.WriteLog(e.ToString());
        }
    }

    private void RunListener(StartupEventArgs e)
    {
        TrayIconManager.Start();
        if (!e.Args.Contains("/autorun") && !IsUWP)
            TrayIconManager.ShowNotification(string.Empty, TranslationHelper.Get("APP_START"));
        if (e.Args.Contains("/first"))
            AutoStartupHelper.CreateAutorunShortcut();

        NativeMethods.QuickLook.Init();

        PluginManager.GetInstance();
        ViewWindowManager.GetInstance();
        KeystrokeDispatcher.GetInstance();
        _tooltipSuppressor = new ExplorerTooltipSuppressor();
        PipeServerManager.GetInstance();
        InteropServer.GetInstance();

        PluginManager.GetInstance().WarmUp();
    }

    public static void SetTheme(AppThemeMode theme)
    {
        ThemeManager.Apply(AppThemeHelper.IsDarkMode(theme) ? ApplicationTheme.Dark : ApplicationTheme.Light);
    }
}
