// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Simple;

/// <summary>
/// Zero-dependency native Windows Named Pipe IPC client for Discord Rich Presence (discord-ipc-0..9).
/// Safely connects to the local Discord desktop client, updates Playing status (PUBG MOBILE / Simple),
/// tracks elapsed session timestamps, and cleanly clears presence on disable or exit.
/// </summary>
public sealed class DiscordRichPresenceClient : IDisposable
{
    /// <summary>
    /// Official public Discord Application ID for Simple Stable (safe to embed; not a secret).
    /// </summary>
    public const string OfficialSimpleClientId = "1586807532108914821";

    /// <summary>
    /// Official public Discord Application ID for Simple Beta Program (safe to embed; not a secret).
    /// </summary>
    public const string OfficialBetaClientId = "1586835488096915588";

    private const int OpHandshake = 0;
    private const int OpFrame = 1;
    private const int OpClose = 2;

    private readonly object _sync = new();
    private NamedPipeClientStream? _pipe;
    private string _connectedClientId = "";
    private bool _isConnected;
    private bool _disposed;

    public bool IsConnected => _isConnected;
    public string LastStatus { get; private set; } = "Off";

    public bool UpdatePresence(
        string clientId,
        string details,
        string state,
        long? startTimestampUnix,
        out string statusMessage,
        string? largeImageKey = null,
        string? largeImageText = null,
        string? smallImageKey = null,
        string? smallImageText = null)
    {
        if (_disposed)
        {
            statusMessage = "Closed";
            return false;
        }

        var cleanId = string.IsNullOrWhiteSpace(clientId) ? OfficialSimpleClientId : clientId.Trim();
        if (cleanId.Length < 16 || !cleanId.All(char.IsDigit))
        {
            cleanId = OfficialSimpleClientId;
        }

        lock (_sync)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (!_isConnected || _pipe is null || !_pipe.IsConnected ||
                        !string.Equals(_connectedClientId, cleanId, StringComparison.Ordinal))
                    {
                        DisconnectInternal(clearActivity: false);
                        if (!TryConnectAndHandshake(cleanId, out var connectErr))
                        {
                            LastStatus = connectErr;
                            statusMessage = LastStatus;
                            return false;
                        }
                    }

                    var activityObj = new Dictionary<string, object?>
                    {
                        ["details"] = details,
                        ["state"] = state,
                        ["instance"] = false
                    };
                    if (startTimestampUnix is long start && start > 0)
                    {
                        activityObj["timestamps"] = new Dictionary<string, object> { ["start"] = start };
                    }
                    if (!string.IsNullOrWhiteSpace(largeImageKey) || !string.IsNullOrWhiteSpace(smallImageKey))
                    {
                        var assets = new Dictionary<string, object>();
                        if (!string.IsNullOrWhiteSpace(largeImageKey))
                        {
                            assets["large_image"] = largeImageKey;
                            if (!string.IsNullOrWhiteSpace(largeImageText)) assets["large_text"] = largeImageText;
                        }
                        if (!string.IsNullOrWhiteSpace(smallImageKey))
                        {
                            assets["small_image"] = smallImageKey;
                            if (!string.IsNullOrWhiteSpace(smallImageText)) assets["small_text"] = smallImageText;
                        }
                        activityObj["assets"] = assets;
                    }

                    var payload = new Dictionary<string, object?>
                    {
                        ["cmd"] = "SET_ACTIVITY",
                        ["args"] = new Dictionary<string, object?>
                        {
                            ["pid"] = Environment.ProcessId,
                            ["activity"] = activityObj
                        },
                        ["nonce"] = Guid.NewGuid().ToString("N")
                    };

                    SendFrame(OpFrame, JsonSerializer.Serialize(payload));
                    var ack = TryReadFrame(timeoutMs: 1200);
                    if (ack is null || ack.Contains("\"evt\":\"ERROR\"", StringComparison.OrdinalIgnoreCase))
                    {
                        // Stale/half-open pipe (e.g. Discord just finished launching or restarted) — reset and retry once!
                        DisconnectInternal(clearActivity: false);
                        continue;
                    }

                    LastStatus = $"Connected to Discord · {details} ({state})";
                    statusMessage = LastStatus;
                    return true;
                }
                catch (Exception)
                {
                    DisconnectInternal(clearActivity: false);
                }
            }

            LastStatus = "Waiting for Discord desktop app (auto-connects within 5s when Discord opens).";
            statusMessage = LastStatus;
            return false;
        }
    }

    public void ClearAndDisconnect()
    {
        lock (_sync)
        {
            DisconnectInternal(clearActivity: true);
            LastStatus = "Off";
        }
    }

    private bool TryConnectAndHandshake(string clientId, out string error)
    {
        error = "Discord desktop app not running (start Discord to show Rich Presence).";
        for (int i = 0; i <= 9; i++)
        {
            NamedPipeClientStream? candidate = null;
            try
            {
                candidate = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                candidate.Connect(250);
                _pipe = candidate;

                var handshake = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["v"] = 1,
                    ["client_id"] = clientId
                });
                SendFrame(OpHandshake, handshake);

                var resp = TryReadFrame(timeoutMs: 1200);
                if (resp is not null && resp.Contains("\"evt\":\"READY\"", StringComparison.OrdinalIgnoreCase))
                {
                    _connectedClientId = clientId;
                    _isConnected = true;
                    return true;
                }

                if (resp is not null && resp.Contains("Invalid Client ID", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Discord rejected that Application ID (Invalid Client ID) — double-check it in Discord Developer Portal.";
                    DisconnectInternal(clearActivity: false);
                    return false;
                }

                DisconnectInternal(clearActivity: false);
            }
            catch
            {
                try { candidate?.Dispose(); } catch { }
                _pipe = null;
            }
        }
        return false;
    }

    private void SendFrame(int opcode, string json)
    {
        if (_pipe is null || !_pipe.IsConnected)
            throw new IOException("Discord IPC pipe disconnected.");

        var body = Encoding.UTF8.GetBytes(json);
        var packet = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4, 4), body.Length);
        Buffer.BlockCopy(body, 0, packet, 8, body.Length);

        _pipe.Write(packet, 0, packet.Length);
        _pipe.Flush();
    }

    private string? TryReadFrame(int timeoutMs)
    {
        if (_pipe is null || !_pipe.IsConnected) return null;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            var header = new byte[8];
            int read = ReadExactAsync(_pipe, header, cts.Token).GetAwaiter().GetResult();
            if (read < 8) return null;

            int len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
            if (len <= 0 || len > 65536) return null;

            var payload = new byte[len];
            int bodyRead = ReadExactAsync(_pipe, payload, cts.Token).GetAwaiter().GetResult();
            return bodyRead == len ? Encoding.UTF8.GetString(payload) : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private void DisconnectInternal(bool clearActivity)
    {
        if (_pipe is not null)
        {
            try
            {
                if (clearActivity && _isConnected && _pipe.IsConnected)
                {
                    var clearJson = JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["cmd"] = "SET_ACTIVITY",
                        ["args"] = new Dictionary<string, object?>
                        {
                            ["pid"] = Environment.ProcessId,
                            ["activity"] = null
                        },
                        ["nonce"] = Guid.NewGuid().ToString("N")
                    });
                    SendFrame(OpFrame, clearJson);
                    SendFrame(OpClose, "{}");
                }
            }
            catch { }
            try { _pipe.Dispose(); } catch { }
            _pipe = null;
        }
        _isConnected = false;
        _connectedClientId = "";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearAndDisconnect();
    }
}
