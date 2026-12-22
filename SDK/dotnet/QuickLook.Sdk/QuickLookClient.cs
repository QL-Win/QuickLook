// SPDX-License-Identifier: 0BSD

using QuickLook.Sdk.Internal;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuickLook.Sdk;

/// <summary>
/// Drives the QuickLook preview window, see sdk/protocol/PROTOCOL.md. Thread-safe.
/// QuickLook does not have to be running: the client connects on the first request and reconnects after QuickLook restarts.
/// </summary>
/// <remarks>
/// Events are raised on a thread-pool thread. Marshal to your UI thread, and do not block in the handlers.
/// </remarks>
public sealed class QuickLookClient : IDisposable
#if NET
    , IAsyncDisposable
#endif
{
    private const int ProtocolVersion = 2;
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(2);
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly Lazy<string?> UserSid = new(() => NativeMethods.IsWindows ? NativeMethods.GetUserSid() : null);

    private readonly string? _appName;
    private readonly string? _appVersion;
    private readonly bool _keyboardHost;
    private readonly bool _v1Fallback;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<long, Pending> _pending = new();
    private readonly Timer? _reconnectTimer;

    private Connection? _connection;
    private long _nextId;
    private int _reconnecting;
    private int _disposed;

    /// <summary>Creates a client. Never connects or throws here.</summary>
    public QuickLookClient(QuickLookClientOptions? options = null)
    {
        options ??= new QuickLookClientOptions();
        _appName = options.AppName;
        _appVersion = options.AppVersion;
        _keyboardHost = options.KeyboardHost;
        _v1Fallback = options.V1Fallback;
        _timeout = options.Timeout > TimeSpan.Zero ? options.Timeout : TimeSpan.FromSeconds(3);

        // QuickLook only ignores its hotkeys for processes with an open connection
        if (_keyboardHost && NativeMethods.IsWindows)
            _reconnectTimer = new Timer(_ => _ = ReconnectAsync(), null, TimeSpan.Zero, ReconnectInterval);
    }

    /// <summary>This client no longer owns the preview.</summary>
    public event EventHandler<PreviewClosedEventArgs>? PreviewClosed;

    /// <summary>Connected to QuickLook.</summary>
    public event EventHandler? Connected;

    /// <summary>The connection was lost, for example because QuickLook exited. Any preview is gone.</summary>
    public event EventHandler? Disconnected;

    /// <summary>Whether QuickLook is running, any version.</summary>
    public static bool IsRunning
    {
        get
        {
            if (!NativeMethods.IsWindows || UserSid.Value is not { } sid)
                return false;
            return NativeMethods.PipeExists(FullPipeName(V2PipeName(sid))) || NativeMethods.PipeExists(FullPipeName(V1PipeName(sid)));
        }
    }

    /// <summary>Closes the preview if it is showing <paramref name="path"/>, otherwise opens it. Bind it to Space.</summary>
    public Task<PreviewResult> ToggleAsync(string path, PreviewOptions? options = null, CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.toggle", RequirePath(path), options, cancellationToken);
    }

    /// <summary>Shows <paramref name="path"/>, opening the window if needed.</summary>
    public Task<PreviewResult> OpenAsync(string path, PreviewOptions? options = null, CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.open", RequirePath(path), options, cancellationToken);
    }

    /// <summary>Shows <paramref name="path"/> if a preview is open. Call it whenever the selection changes.</summary>
    public Task<PreviewResult> SwitchAsync(string path, CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.switch", RequirePath(path), null, cancellationToken);
    }

    /// <summary>Closes the preview window.</summary>
    public Task<PreviewResult> CloseAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.close", null, null, cancellationToken);
    }

    /// <summary>Reloads the previewed file.</summary>
    public Task<PreviewResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.reload", null, null, cancellationToken);
    }

    /// <summary>Switches fullscreen on or off.</summary>
    public Task<PreviewResult> FullscreenAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.fullscreen", null, null, cancellationToken);
    }

    /// <summary>Detaches the preview window, which then stays open on its own.</summary>
    public Task<PreviewResult> PinAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync("preview.pin", null, null, cancellationToken);
    }

    /// <summary>Reads the state of the preview window. Throws <see cref="QuickLookError.Unsupported"/> with an older QuickLook.</summary>
    public async Task<QuickLookState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        var connection = await ConnectOrFallbackAsync(cancellationToken).ConfigureAwait(false);
        if (connection == null)
        {
            throw V1PipeExists()
                ? new QuickLookException(QuickLookError.Unsupported, "This QuickLook version does not report its state")
                : NotRunning();
        }

        var response = await RequestAsync(connection, "state.get", null, cancellationToken).ConfigureAwait(false);
        return new QuickLookState(response.GetBoolean("visible"), response.GetBoolean("owned"), response.GetString("path"));
    }

    /// <summary>Describes the running QuickLook.</summary>
    public async Task<QuickLookServerInfo> GetServerInfoAsync(CancellationToken cancellationToken = default)
    {
        var connection = await ConnectOrFallbackAsync(cancellationToken).ConfigureAwait(false);
        if (connection != null)
            return connection.Server;
        if (V1PipeExists())
            return new QuickLookServerInfo(1, 0, string.Empty);
        throw NotRunning();
    }

    /// <summary>
    /// Connects now instead of on the first request.
    /// Throws <see cref="QuickLookError.Unsupported"/> if only an older QuickLook is running; previews still work then.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (await ConnectOrFallbackAsync(cancellationToken).ConfigureAwait(false) != null)
            return;
        throw V1PipeExists()
            ? new QuickLookException(QuickLookError.Unsupported, "Only an older QuickLook is running")
            : NotRunning();
    }

    /// <summary>
    /// Starts QuickLook and previews <paramref name="path"/>. Only call this when the user asked for it.
    /// </summary>
    /// <exception cref="QuickLookException"><see cref="QuickLookError.NotInstalled"/> if no QuickLook.exe is registered.</exception>
    public static void Launch(string path)
    {
        RequirePath(path);
        if (!NativeMethods.IsWindows)
            throw new QuickLookException(QuickLookError.Unsupported, "QuickLook only runs on Windows");

        var exe = NativeMethods.GetRegisteredExePath();
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            throw new QuickLookException(QuickLookError.NotInstalled, "QuickLook is not installed");

        using var _ = Process.Start(new ProcessStartInfo(exe!, QuoteArgument(path) + " /autorun") { UseShellExecute = false });
    }

    /// <summary>Toggles the preview of <paramref name="path"/> without a client and without waiting for the result.</summary>
    public static async Task ToggleOnceAsync(string path, CancellationToken cancellationToken = default)
    {
        RequirePath(path);
        var sid = RequireSid();

        if (NativeMethods.PipeExists(FullPipeName(V2PipeName(sid))))
        {
            var line = new StringBuilder("{\"op\":\"preview.toggle\",\"path\":");
            Json.WriteString(line, path);
            line.Append("}\n");

            using var pipe = new NamedPipeClientStream(".", V2PipeName(sid), PipeDirection.Out);
            await ConnectPipeAsync(pipe, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            var bytes = Utf8.GetBytes(line.ToString());
            await pipe.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (NativeMethods.PipeExists(FullPipeName(V1PipeName(sid))))
        {
            await SendV1Async(V1PipeName(sid), "Toggle", path, string.Empty, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            return;
        }

        throw NotRunning();
    }

    /// <summary>Closes the connection.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _reconnectTimer?.Dispose();
        Volatile.Read(ref _connection)?.Dispose();
    }

#if NET
    /// <summary>Closes the connection.</summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
#endif

    private async Task<PreviewResult> SendAsync(string op, string? path, PreviewOptions? options, CancellationToken cancellationToken)
    {
        var connection = await ConnectOrFallbackAsync(cancellationToken).ConfigureAwait(false);
        if (connection == null)
            return await SendFallbackAsync(op, path, options, cancellationToken).ConfigureAwait(false);

        var response = await RequestAsync(connection, op, body =>
        {
            if (path != null)
            {
                body.Append(",\"path\":");
                Json.WriteString(body, path);
            }
            if (options?.Topmost == true)
                body.Append(",\"topmost\":true");
            if (options?.Pin == true)
                body.Append(",\"pin\":true");
        }, cancellationToken).ConfigureAwait(false);

        return response.GetString("result") switch
        {
            "opened" => PreviewResult.Opened,
            "closed" => PreviewResult.Closed,
            "unchanged" => PreviewResult.Unchanged,
            "ignored" => PreviewResult.Ignored,
            "superseded" => PreviewResult.Superseded,
            _ => PreviewResult.Done,
        };
    }

    /// <summary>Used while the v2 pipe does not exist.</summary>
    private async Task<PreviewResult> SendFallbackAsync(string op, string? path, PreviewOptions? options, CancellationToken cancellationToken)
    {
        if (!V1PipeExists())
        {
            // No preview can be open
            if (op is not ("preview.toggle" or "preview.open"))
                return PreviewResult.Ignored;
            throw NotRunning();
        }

        var message = op switch
        {
            "preview.toggle" => "Toggle",
            "preview.open" => "Invoke",
            "preview.switch" => "Switch",
            "preview.close" => "Close",
            "preview.reload" => "Reload",
            "preview.fullscreen" => "Fullscreen",
            _ => "Forget",
        };

        var v1Options = string.Empty;
        if (options is { Topmost: true } or { Pin: true })
        {
            // v1 Toggle with options always opens
            message = "Toggle";
            v1Options = options.Topmost && options.Pin ? "/top,/pin" : options.Topmost ? "/top" : "/pin";
        }

        await SendV1Async(V1PipeName(RequireSid()), message, path ?? string.Empty, v1Options, _timeout, cancellationToken).ConfigureAwait(false);
        return PreviewResult.Sent;
    }

    private bool V1PipeExists()
    {
        return _v1Fallback && NativeMethods.IsWindows && UserSid.Value is { } sid && NativeMethods.PipeExists(FullPipeName(V1PipeName(sid)));
    }

    /// <summary>The current connection, a new one, or null if the v2 pipe does not exist.</summary>
    private async Task<Connection?> ConnectOrFallbackAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(QuickLookClient));
        if (!NativeMethods.IsWindows)
            throw new QuickLookException(QuickLookError.Unsupported, "QuickLook only runs on Windows");

        var current = Volatile.Read(ref _connection);
        if (current is { IsBroken: false })
            return current;

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            current = _connection;
            if (current is { IsBroken: false })
                return current;

            current?.Dispose();
            _connection = null;

            var sid = RequireSid();
            if (!NativeMethods.PipeExists(FullPipeName(V2PipeName(sid))))
                return null;

            var pipe = new NamedPipeClientStream(".", V2PipeName(sid), PipeDirection.InOut, PipeOptions.Asynchronous);
            var connection = new Connection(pipe);
            try
            {
                await ConnectPipeAsync(pipe, _timeout, cancellationToken).ConfigureAwait(false);
                connection.Server = await HelloAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            Volatile.Write(ref _connection, connection);
            _ = Task.Run(() => ReadLoopAsync(connection));
            return connection;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task<QuickLookServerInfo> HelloAsync(Connection connection, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var hello = new StringBuilder();
        hello.Append("{\"id\":").Append(id).Append(",\"op\":\"hello\",\"protocol\":").Append(ProtocolVersion).Append(",\"client\":{\"name\":");
        Json.WriteString(hello, _appName ?? string.Empty);
        hello.Append(",\"version\":");
        Json.WriteString(hello, _appVersion ?? string.Empty);
        hello.Append("},\"keyboard\":").Append(_keyboardHost ? "\"host\"" : "\"quicklook\"").Append(",\"events\":true}");
        await WriteLineAsync(connection, hello.ToString(), cancellationToken).ConfigureAwait(false);

        // The read loop has not started yet, so the response is read here
        while (true)
        {
            var read = connection.Reader.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(_timeout, cancellationToken)).ConfigureAwait(false) != read)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new QuickLookException(QuickLookError.Timeout, "QuickLook did not answer hello");
            }

            var line = await read.ConfigureAwait(false)
                ?? throw new QuickLookException(QuickLookError.Disconnected, "QuickLook closed the connection");

            var message = Json.ParseObject(line);
            if (message?.GetInteger("id") != id)
                continue;

            ThrowIfError(message);
            var server = message.GetObject("server");
            return new QuickLookServerInfo(
                (int)(message.GetInteger("protocol") ?? ProtocolVersion),
                (int)(server?.GetInteger("pid") ?? 0),
                server?.GetString("version") ?? string.Empty);
        }
    }

    private async Task<Dictionary<string, object?>> RequestAsync(Connection connection, string op, Action<StringBuilder>? fill, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var request = new StringBuilder();
        request.Append("{\"id\":").Append(id).Append(",\"op\":");
        Json.WriteString(request, op);
        fill?.Invoke(request);
        request.Append('}');

        var pending = new Pending(connection);
        lock (_pending)
            _pending[id] = pending;

        try
        {
            await WriteLineAsync(connection, request.ToString(), cancellationToken).ConfigureAwait(false);

            if (await Task.WhenAny(pending.Completion.Task, Task.Delay(_timeout, cancellationToken)).ConfigureAwait(false) != pending.Completion.Task)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new QuickLookException(QuickLookError.Timeout, $"QuickLook did not answer {op}");
            }

            var response = await pending.Completion.Task.ConfigureAwait(false);
            ThrowIfError(response);
            return response;
        }
        finally
        {
            lock (_pending)
                _pending.Remove(id);
        }
    }

    private async Task WriteLineAsync(Connection connection, string line, CancellationToken cancellationToken)
    {
        var bytes = Utf8.GetBytes(line + "\n");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await connection.Pipe.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Wakes the read loop, which marks the connection broken
            connection.Dispose();
            throw new QuickLookException(QuickLookError.Disconnected, "QuickLook closed the connection", e);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(Connection connection)
    {
        Raise(Connected, EventArgs.Empty);
        try
        {
            while (await connection.Reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                HandleLine(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Connection lost
        }
        finally
        {
            connection.IsBroken = true;
            connection.Dispose();

            lock (_pending)
            {
                foreach (var pending in _pending.Values)
                {
                    if (pending.Connection == connection)
                        pending.Completion.TrySetException(new QuickLookException(QuickLookError.Disconnected, "QuickLook closed the connection"));
                }
            }

            if (Volatile.Read(ref _disposed) == 0)
                Raise(Disconnected, EventArgs.Empty);
        }
    }

    private void HandleLine(string line)
    {
        var message = Json.ParseObject(line);
        if (message == null)
            return;

        if (message.GetString("event") is { } name)
        {
            if (name == "preview.closed")
            {
                var reason = message.GetString("reason") switch
                {
                    "replaced" => CloseReason.Replaced,
                    "detached" => CloseReason.Detached,
                    _ => CloseReason.Closed,
                };
                Raise(PreviewClosed, new PreviewClosedEventArgs(reason));
            }
            return;
        }

        if (message.GetInteger("id") is not { } id)
            return;

        Pending? match;
        lock (_pending)
            _pending.TryGetValue(id, out match);
        match?.Completion.TrySetResult(message);
    }

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception e)
        {
            // A failing handler must not end the read loop
            Debug.WriteLine(e);
        }
    }

    private void Raise(EventHandler? handler, EventArgs args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    private async Task ReconnectAsync()
    {
        if (Interlocked.Exchange(ref _reconnecting, 1) != 0)
            return;
        try
        {
            if (Volatile.Read(ref _disposed) == 0)
                await ConnectOrFallbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is QuickLookException or IOException or TimeoutException or ObjectDisposedException)
        {
            // Retried on the next tick
        }
        finally
        {
            Volatile.Write(ref _reconnecting, 0);
        }
    }

    private static void ThrowIfError(Dictionary<string, object?> response)
    {
        if (response.GetBoolean("ok"))
            return;

        var error = response.GetObject("error");
        var message = error?.GetString("message") ?? "QuickLook reported an error";
        var code = error?.GetString("code") switch
        {
            "invalid_request" => QuickLookError.InvalidRequest,
            "unknown_op" => QuickLookError.UnknownOp,
            "invalid_arg" => QuickLookError.InvalidArgument,
            "not_found" => QuickLookError.NotFound,
            "filtered" => QuickLookError.Filtered,
            null when error == null => QuickLookError.Protocol,
            _ => QuickLookError.Internal,
        };
        throw new QuickLookException(code, message);
    }

    private static async Task ConnectPipeAsync(NamedPipeClientStream pipe, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await pipe.ConnectAsync((int)timeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new QuickLookException(QuickLookError.Busy, "QuickLook stayed busy", e);
        }
    }

    private static async Task SendV1Async(string pipeName, string message, string path, string options, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // Built before connecting: an older QuickLook stops listening if a client connects without writing a line
        var bytes = Utf8.GetBytes($"QuickLook.App.PipeMessages.{message}|{path}|{options}\n");

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        await ConnectPipeAsync(pipe, timeout, cancellationToken).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
    }

    private static string RequirePath(string path)
    {
        if (string.IsNullOrEmpty(path))
            throw new ArgumentException("A path is required", nameof(path));
        return path;
    }

    private static string RequireSid()
    {
        if (!NativeMethods.IsWindows)
            throw new QuickLookException(QuickLookError.Unsupported, "QuickLook only runs on Windows");
        return UserSid.Value ?? throw new QuickLookException(QuickLookError.NotRunning, "Cannot determine the current user");
    }

    private static QuickLookException NotRunning()
    {
        return new QuickLookException(QuickLookError.NotRunning, "QuickLook is not running");
    }

    private static string V2PipeName(string sid) => "QuickLook.App.Pipe.v2." + sid;

    private static string V1PipeName(string sid) => "QuickLook.App.Pipe." + sid;

    private static string FullPipeName(string name) => @"\\.\pipe\" + name;

    /// <summary>Quotes an argument for CommandLineToArgvW.</summary>
    private static string QuoteArgument(string argument)
    {
        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            builder.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            builder.Append(c);
            backslashes = 0;
        }
        builder.Append('\\', backslashes * 2);
        return builder.Append('"').ToString();
    }

    private sealed class Connection(NamedPipeClientStream pipe) : IDisposable
    {
        public NamedPipeClientStream Pipe { get; } = pipe;

        public StreamReader Reader { get; } = new(pipe, Utf8, false, 4096, leaveOpen: true);

        public QuickLookServerInfo Server { get; set; } = null!;

        public volatile bool IsBroken;

        public void Dispose()
        {
            Pipe.Dispose();
        }
    }

    private sealed class Pending(Connection connection)
    {
        public Connection Connection { get; } = connection;

        public TaskCompletionSource<Dictionary<string, object?>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
