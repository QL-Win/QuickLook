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

using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QuickLook.Common.Helpers;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuickLook.Interop;

/// <summary>
/// One client connection: splits the byte stream into JSON lines, runs requests in order and writes responses and events.
/// </summary>
internal sealed class InteropSession : IDisposable
{
    private const int MaxMessageBytes = 1024 * 1024;
    private const int MaxQueuedRequests = 256;
    private const int MaxPendingWrites = 64;

    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly InteropServer _server;
    private readonly NamedPipeServerStream _pipe;
    private readonly ConcurrentQueue<InteropRequest> _requests = new();
    private readonly SemaphoreSlim _requestSignal = new(0);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _stateLock = new();

    private int _pendingWrites;
    private bool _disposed;
    private bool _readingCompleted;
    private bool _isKeyboardHost;

    public InteropSession(InteropServer server, NamedPipeServerStream pipe)
    {
        _server = server;
        _pipe = pipe;

        GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var processId);
        ClientProcessId = processId;
    }

    public uint ClientProcessId { get; }

    public string ClientName { get; set; } = string.Empty;

    public bool HelloReceived { get; set; }

    public bool WantsEvents { get; set; }

    public async Task RunAsync()
    {
        _ = ProcessRequestsAsync();

        var buffer = new byte[4096];
        var line = new MemoryStream();
        var abort = false;

        try
        {
            while (true)
            {
                var read = await _pipe.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read == 0)
                    break;

                var start = 0;
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] != (byte)'\n')
                        continue;

                    line.Write(buffer, start, i - start);
                    start = i + 1;

                    if (!Enqueue(line))
                    {
                        abort = true;
                        return;
                    }

                    line.SetLength(0);
                }

                line.Write(buffer, start, read - start);

                if (line.Length > MaxMessageBytes)
                {
                    await SendAsync(InteropServer.CreateError(null,
                        new InteropException(InteropException.InvalidRequest, "Message exceeds 1 MiB"))).ConfigureAwait(false);
                    abort = true;
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Client disconnected or the server is shutting down
        }
        catch (Exception e)
        {
            ProcessHelper.WriteLog(e.ToString());
        }
        finally
        {
            if (abort)
            {
                Dispose();
            }
            else
            {
                // Requests already received still run, e.g. a notification written just before disconnecting
                Volatile.Write(ref _readingCompleted, true);
                _requestSignal.Release();
            }
        }
    }

    public void RegisterKeyboardHost()
    {
        lock (_stateLock)
        {
            if (_disposed || _isKeyboardHost)
                return;

            _isKeyboardHost = true;
            InteropHostRegistry.Add(ClientProcessId);
        }
    }

    /// <summary>
    /// Whether a request that shows a preview is queued behind the one currently running.
    /// </summary>
    public bool HasQueuedShowRequest()
    {
        return _requests.Any(r => r.IsShowRequest);
    }

    public void SendEvent(string name, string reason)
    {
        if (!WantsEvents)
            return;

        _ = SendAsync(new JObject
        {
            ["event"] = name,
            ["reason"] = reason,
        });
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_isKeyboardHost)
                InteropHostRegistry.Remove(ClientProcessId);
        }

        // Wake the request loop so that it can exit
        _requestSignal.Release();
        _pipe.Dispose();
        _server.OnSessionClosed(this);
    }

    private bool Enqueue(MemoryStream line)
    {
        var text = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length).Trim();
        if (text.Length == 0)
            return true;

        if (_requests.Count >= MaxQueuedRequests)
        {
            ProcessHelper.WriteLog($"Interop: closing connection from {ClientName} (pid {ClientProcessId}), too many queued requests");
            return false;
        }

        _requests.Enqueue(InteropRequest.Parse(text));
        _requestSignal.Release();
        return true;
    }

    private async Task ProcessRequestsAsync()
    {
        while (true)
        {
            await _requestSignal.WaitAsync().ConfigureAwait(false);

            while (!Volatile.Read(ref _disposed) && _requests.TryDequeue(out var request))
            {
                var response = await _server.HandleRequestAsync(this, request).ConfigureAwait(false);
                if (response != null)
                    await SendAsync(response).ConfigureAwait(false);
            }

            if (Volatile.Read(ref _disposed))
                return;

            if (Volatile.Read(ref _readingCompleted) && _requests.IsEmpty)
            {
                Dispose();
                return;
            }
        }
    }

    private Task SendAsync(JObject message)
    {
        if (Volatile.Read(ref _disposed))
            return Task.CompletedTask;

        if (Interlocked.Increment(ref _pendingWrites) > MaxPendingWrites)
        {
            Interlocked.Decrement(ref _pendingWrites);
            ProcessHelper.WriteLog($"Interop: closing connection from {ClientName} (pid {ClientProcessId}), client stopped reading");
            Dispose();
            return Task.CompletedTask;
        }

        return SendCoreAsync(message);
    }

    private async Task SendCoreAsync(JObject message)
    {
        var bytes = Utf8.GetBytes(message.ToString(Formatting.None) + "\n");

        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _pipe.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            Dispose();
        }
        finally
        {
            Interlocked.Decrement(ref _pendingWrites);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}
