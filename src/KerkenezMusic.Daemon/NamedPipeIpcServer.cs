using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Daemon;

public sealed class NamedPipeIpcServer : IDisposable
{
    private sealed class ClientConnection : IDisposable
    {
        public required NamedPipeServerStream Pipe { get; init; }
        public required StreamWriter Writer { get; init; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);

        public void Dispose()
        {
            try { Writer.Dispose(); } catch { }
            try { Pipe.Dispose(); } catch { }
            WriteLock.Dispose();
        }
    }

    private readonly DaemonHost _host;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();
    private readonly Timer _positionTickTimer;
    private Task? _acceptTask;
    private bool _disposed;

    public int ConnectedClientCount => _clients.Count;

    public NamedPipeIpcServer(DaemonHost host, string? pipeName = null)
    {
        _host = host;
        _pipeName = pipeName ?? IpcConstants.PipeName;
        _positionTickTimer = new Timer(OnPositionTick, null, Timeout.Infinite, Timeout.Infinite);
        _host.BroadcastEvent += OnHostBroadcastEvent;
    }

    public void Start()
    {
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(ct);

                var conn = new ClientConnection
                {
                    Pipe = pipe,
                    Writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true }
                };
                var id = Guid.NewGuid();
                _clients[id] = conn;
                UpdatePositionTimerState();

                _ = Task.Run(() => ClientReadLoopAsync(id, conn, ct), ct);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                AppLogger.Warn("IpcServer", $"Accept error: {ex.Message}");
                await Task.Delay(250, ct);
            }
        }
    }

    private async Task ClientReadLoopAsync(Guid id, ClientConnection conn, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(conn.Pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            while (!ct.IsCancellationRequested && conn.Pipe.IsConnected)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                IpcEnvelope? req;
                try
                {
                    req = JsonSerializer.Deserialize<IpcEnvelope>(line, IpcJson.Options);
                }
                catch
                {
                    continue;
                }

                if (req == null) continue;

                IpcEnvelope resp;
                try
                {
                    object? result = await _host.HandleIpcCommandAsync(req.Command, req.Payload);
                    JsonElement? payloadEl = result != null
                        ? JsonSerializer.SerializeToElement(result, IpcJson.Options)
                        : null;

                    resp = new IpcEnvelope
                    {
                        Kind = "response",
                        Id = req.Id,
                        Command = req.Command,
                        Ok = true,
                        Payload = payloadEl
                    };
                }
                catch (Exception ex)
                {
                    resp = new IpcEnvelope
                    {
                        Kind = "response",
                        Id = req.Id,
                        Command = req.Command,
                        Ok = false,
                        Error = ex.Message
                    };
                }

                await SendToClientAsync(conn, resp, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            AppLogger.Debug("IpcServer", $"Client disconnected: {ex.Message}");
        }
        finally
        {
            _clients.TryRemove(id, out _);
            conn.Dispose();
            UpdatePositionTimerState();
        }
    }

    private void UpdatePositionTimerState()
    {
        // Zero IPC position ticks when no UI client is connected
        try
        {
            if (_clients.IsEmpty)
                _positionTickTimer.Change(Timeout.Infinite, Timeout.Infinite);
            else
                _positionTickTimer.Change(250, 250);
        }
        catch { }
    }

    private void OnPositionTick(object? state)
    {
        if (_disposed || _clients.IsEmpty) return;
        if (_host.Audio.Status != PlaybackStatus.Playing)
            return;

        OnHostBroadcastEvent(IpcEvents.PositionTick, new
        {
            positionMs = _host.Audio.PositionMs,
            durationMs = _host.Audio.DurationMs
        });
    }

    private void OnHostBroadcastEvent(string eventName, object? payload)
    {
        if (_disposed || _clients.IsEmpty) return;

        var env = new IpcEnvelope
        {
            Kind = "event",
            Id = "",
            Command = eventName,
            Ok = true,
            Payload = payload != null ? JsonSerializer.SerializeToElement(payload, IpcJson.Options) : null
        };

        string json = JsonSerializer.Serialize(env, IpcJson.Options);
        foreach (var kv in _clients)
        {
            _ = SendRawLineAsync(kv.Key, kv.Value, json);
        }
    }

    private static async Task SendToClientAsync(ClientConnection conn, IpcEnvelope env, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(env, IpcJson.Options);
        try
        {
            await conn.WriteLock.WaitAsync(ct);
            try
            {
                if (conn.Pipe.IsConnected)
                    await conn.Writer.WriteLineAsync(json);
            }
            finally
            {
                conn.WriteLock.Release();
            }
        }
        catch (ObjectDisposedException) { }
    }

    private async Task SendRawLineAsync(Guid id, ClientConnection conn, string line)
    {
        try
        {
            await conn.WriteLock.WaitAsync(_cts.Token);
            try
            {
                if (conn.Pipe.IsConnected)
                    await conn.Writer.WriteLineAsync(line);
            }
            finally
            {
                conn.WriteLock.Release();
            }
        }
        catch
        {
            if (_clients.TryRemove(id, out var removed))
            {
                removed.Dispose();
                UpdatePositionTimerState();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.BroadcastEvent -= OnHostBroadcastEvent;
        _positionTickTimer.Dispose();
        _cts.Cancel();

        foreach (var kv in _clients)
        {
            kv.Value.Dispose();
        }
        _clients.Clear();

        try { _acceptTask?.Wait(500); } catch { }
        _cts.Dispose();
    }
}
