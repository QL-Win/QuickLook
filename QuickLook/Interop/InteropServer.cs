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
using Newtonsoft.Json.Linq;
using QuickLook.Common.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace QuickLook.Interop;

/// <summary>
/// Serves the interop protocol v2 described in sdk/protocol/PROTOCOL.md.
/// The v1 pipe of <see cref="PipeServerManager"/> keeps running next to it.
/// </summary>
internal sealed class InteropServer : IDisposable
{
    public const int ProtocolVersion = 2;

    private const int MaxSessions = 64;

    private static readonly string PipeName = "QuickLook.App.Pipe.v2." + WindowsIdentity.GetCurrent().User?.Value;
    private static readonly string ServerVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    private static InteropServer _instance;

    private readonly List<InteropSession> _sessions = [];
    private NamedPipeServerStream _listeningPipe;
    private bool _disposed;

    // Accessed on the UI thread only
    private InteropSession _owner;
    private InteropSession _dispatchingSession;

    private InteropServer()
    {
        var manager = ViewWindowManager.GetInstance();
        manager.PreviewInvoked += OnPreviewInvoked;
        manager.PreviewClosed += () => ReleaseOwnership("closed");
        manager.PreviewDetached += () => ReleaseOwnership("detached");

        PublishDiscoveryInfo();

        _ = AcceptConnectionsAsync();
    }

    public void Dispose()
    {
        InteropSession[] sessions;
        lock (_sessions)
        {
            if (_disposed)
                return;

            _disposed = true;
            sessions = [.. _sessions];
            _sessions.Clear();
        }

        _listeningPipe?.Dispose();

        foreach (var session in sessions)
            session.Dispose();
    }

    public static InteropServer GetInstance()
    {
        return _instance ??= new InteropServer();
    }

    internal void OnSessionClosed(InteropSession session)
    {
        lock (_sessions)
            _sessions.Remove(session);

        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_owner == session)
                _owner = null;
        });

        Debug.WriteLine($"Interop: {session.ClientName} (pid {session.ClientProcessId}) disconnected");
    }

    internal async Task<JObject> HandleRequestAsync(InteropSession session, InteropRequest request)
    {
        JObject response;
        try
        {
            if (request.Error != null)
                throw request.Error;

            var result = await DispatchAsync(session, request).ConfigureAwait(false);

            response = new JObject
            {
                ["id"] = request.Id,
                ["ok"] = true,
            };
            response.Merge(result);
        }
        catch (InteropException e)
        {
            response = CreateError(request.Id, e);
        }
        catch (Exception e)
        {
            ProcessHelper.WriteLog(e.ToString());
            response = CreateError(request.Id, new InteropException(InteropException.Internal, e.Message));
        }

        return request.ExpectsResponse ? response : null;
    }

    internal static JObject CreateError(JToken id, InteropException e)
    {
        return new JObject
        {
            ["id"] = id,
            ["ok"] = false,
            ["error"] = new JObject
            {
                ["code"] = e.Code,
                ["message"] = e.Message,
            },
        };
    }

    private async Task<JObject> DispatchAsync(InteropSession session, InteropRequest request)
    {
        var message = request.Message;

        switch (request.Op)
        {
            case "hello":
                return Hello(session, message);

            case "ping":
                return Result("pong");

            case "state.get":
                return await OnUiThread(() => GetState(session)).ConfigureAwait(false);

            case "preview.toggle":
                {
                    var path = GetPath(message);
                    var topmost = GetBoolean(message, "topmost");
                    var pin = GetBoolean(message, "pin");
                    return await OnUiThread(() => Toggle(session, path, topmost, pin)).ConfigureAwait(false);
                }

            case "preview.open":
                {
                    var path = GetPath(message);
                    var topmost = GetBoolean(message, "topmost");
                    var pin = GetBoolean(message, "pin");
                    if (session.HasQueuedShowRequest())
                        return Result("superseded");
                    return await OnUiThread(() => Show(session, path, topmost, pin)).ConfigureAwait(false);
                }

            case "preview.switch":
                {
                    var path = GetPath(message);
                    if (session.HasQueuedShowRequest())
                        return Result("superseded");
                    return await OnUiThread(() => ViewWindowManager.GetInstance().IsPreviewVisible
                        ? Show(session, path, false, false)
                        : Result("ignored")).ConfigureAwait(false);
                }

            case "preview.close":
                return await OnUiThread(() => WhenVisible(m => m.ClosePreview(), "closed")).ConfigureAwait(false);

            case "preview.reload":
                return await OnUiThread(() => WhenVisible(m => m.ReloadPreview(), "done")).ConfigureAwait(false);

            case "preview.fullscreen":
                return await OnUiThread(() => WhenVisible(m => m.ToggleFullscreen(), "done")).ConfigureAwait(false);

            case "preview.pin":
                return await OnUiThread(() => WhenVisible(m => m.ForgetCurrentWindow(), "done")).ConfigureAwait(false);

            default:
                throw new InteropException(InteropException.UnknownOp, $"Unknown op '{request.Op}'");
        }
    }

    private static JObject Hello(InteropSession session, JObject message)
    {
        if (session.HelloReceived)
            throw new InteropException(InteropException.InvalidRequest, "'hello' was already sent on this connection");

        var protocol = message["protocol"];
        if (protocol?.Type != JTokenType.Integer)
            throw new InteropException(InteropException.InvalidArg, "'protocol' is required and must be an integer");
        if ((long)protocol < ProtocolVersion)
            throw new InteropException(InteropException.InvalidArg, $"Protocol {protocol} is not supported, this server speaks {ProtocolVersion}");

        var keyboard = GetString(message, "keyboard") ?? "quicklook";
        if (keyboard is not ("quicklook" or "host"))
            throw new InteropException(InteropException.InvalidArg, "'keyboard' must be \"quicklook\" or \"host\"");

        var events = GetBoolean(message, "events");

        if (message["client"] is JObject client)
            session.ClientName = GetString(client, "name") ?? string.Empty;

        session.HelloReceived = true;
        session.WantsEvents = events;

        if (keyboard == "host")
            session.RegisterKeyboardHost();

        Debug.WriteLine($"Interop: {session.ClientName} (pid {session.ClientProcessId}) connected, keyboard={keyboard}, events={events}");

        return new JObject
        {
            ["protocol"] = ProtocolVersion,
            ["server"] = new JObject
            {
                ["name"] = "QuickLook",
                ["version"] = ServerVersion,
                ["pid"] = Process.GetCurrentProcess().Id,
            },
            ["capabilities"] = new JArray("preview", "state", "events", "keyboard.host"),
        };
    }

    private JObject GetState(InteropSession session)
    {
        var manager = ViewWindowManager.GetInstance();
        var visible = manager.IsPreviewVisible;

        return new JObject
        {
            ["visible"] = visible,
            ["path"] = visible ? manager.InvokedPath : null,
            ["owned"] = visible && _owner == session,
        };
    }

    private JObject Toggle(InteropSession session, string path, bool topmost, bool pin)
    {
        var manager = ViewWindowManager.GetInstance();

        if (manager.IsPreviewVisible && path == manager.InvokedPath)
        {
            manager.ClosePreview();
            return Result("closed");
        }

        return Show(session, path, topmost, pin);
    }

    private JObject Show(InteropSession session, string path, bool topmost, bool pin)
    {
        var manager = ViewWindowManager.GetInstance();

        PreviewResult result;
        _dispatchingSession = session;
        try
        {
            result = manager.InvokePreview(path);

            if (result is PreviewResult.Opened or PreviewResult.Unchanged)
                manager.ApplyPreviewOptions(topmost, pin);
        }
        finally
        {
            _dispatchingSession = null;
        }

        switch (result)
        {
            case PreviewResult.NotFound:
                throw new InteropException(InteropException.NotFound, "Path does not exist");

            case PreviewResult.Filtered:
                throw new InteropException(InteropException.Filtered, "File type is excluded by the extension filter");
        }

        // An unchanged preview raises no PreviewInvoked, and a pinned one is no longer managed
        if (manager.IsPreviewVisible)
            TransferOwnership(session);

        return Result(result == PreviewResult.Opened ? "opened" : "unchanged");
    }

    private static JObject WhenVisible(Action<ViewWindowManager> action, string result)
    {
        var manager = ViewWindowManager.GetInstance();
        if (!manager.IsPreviewVisible)
            return Result("ignored");

        action(manager);
        return Result(result);
    }

    private void OnPreviewInvoked()
    {
        if (_dispatchingSession != null)
            TransferOwnership(_dispatchingSession);
        else
            ReleaseOwnership("replaced");
    }

    private void TransferOwnership(InteropSession session)
    {
        if (_owner == session)
            return;

        var previous = _owner;
        _owner = session;
        previous?.SendEvent("preview.closed", "replaced");
    }

    private void ReleaseOwnership(string reason)
    {
        var previous = _owner;
        _owner = null;
        previous?.SendEvent("preview.closed", reason);
    }

    private static async Task<JObject> OnUiThread(Func<JObject> func)
    {
        var dispatcher = Application.Current?.Dispatcher
            ?? throw new InteropException(InteropException.Internal, "QuickLook is shutting down");

        // Input priority keeps requests behind the plugin loading that BeginShow queues at the same priority
        return await dispatcher.InvokeAsync(func, DispatcherPriority.Input).Task.ConfigureAwait(false);
    }

    private static JObject Result(string result)
    {
        return new JObject { ["result"] = result };
    }

    private static string GetPath(JObject message)
    {
        var path = GetString(message, "path");
        if (string.IsNullOrEmpty(path))
            throw new InteropException(InteropException.InvalidArg, "'path' is required");

        if (path.StartsWith("::"))
            return path;

        var isDrivePath = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] is '\\' or '/');
        var isUncPath = path.StartsWith(@"\\") || path.StartsWith("//");
        if (!isDrivePath && !isUncPath)
            throw new InteropException(InteropException.InvalidArg, "'path' must be absolute");

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            throw new InteropException(InteropException.InvalidArg, $"'path' is not valid: {e.Message}");
        }
    }

    private static string GetString(JObject message, string name)
    {
        var token = message[name];
        if (token == null || token.Type == JTokenType.Null)
            return null;
        if (token.Type != JTokenType.String)
            throw new InteropException(InteropException.InvalidArg, $"'{name}' must be a string");

        return (string)token;
    }

    private static bool GetBoolean(JObject message, string name)
    {
        var token = message[name];
        if (token == null || token.Type == JTokenType.Null)
            return false;
        if (token.Type != JTokenType.Boolean)
            throw new InteropException(InteropException.InvalidArg, $"'{name}' must be a boolean");

        return (bool)token;
    }

    private async Task AcceptConnectionsAsync()
    {
        while (true)
        {
            NamedPipeServerStream pipe;
            try
            {
                lock (_sessions)
                {
                    if (_disposed)
                        return;

                    pipe = _listeningPipe = CreatePipe();
                }
            }
            catch (Exception e)
            {
                // e.g. another process already owns the pipe name
                ProcessHelper.WriteLog(e.ToString());
                return;
            }

            try
            {
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                pipe.Dispose();

                lock (_sessions)
                {
                    if (_disposed)
                        return;
                }

                // A client that connects and leaves at once fails the wait; keep accepting
                Debug.WriteLine($"Interop: {e.Message}");
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }

            var session = new InteropSession(this, pipe);
            lock (_sessions)
            {
                if (_disposed || _sessions.Count >= MaxSessions)
                {
                    pipe.Dispose();
                    continue;
                }

                _sessions.Add(session);
            }

            _ = session.RunAsync();
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
            PipeAccessRights.FullControl, AccessControlType.Allow));

        return new NamedPipeServerStream(PipeName, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096, security);
    }

    private static void PublishDiscoveryInfo()
    {
        // Registry writes of packaged apps are virtualized and invisible to other applications
        if (App.IsUWP)
            return;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\QuickLook", true);
            key?.SetValue("ExePath", App.AppFullPath, RegistryValueKind.String);
            key?.SetValue("Version", ServerVersion, RegistryValueKind.String);
            key?.SetValue("ProtocolVersion", ProtocolVersion, RegistryValueKind.DWord);
        }
        catch (Exception e)
        {
            ProcessHelper.WriteLog(e.ToString());
        }
    }
}
