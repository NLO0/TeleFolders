using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeleFolders.Core;

internal static class TdNative
{
    private const string Lib = "tdjson";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int td_create_client_id();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void td_send(int clientId, IntPtr request);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr td_receive(double timeout);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr td_execute(IntPtr request);
}

public sealed class TdException : Exception
{
    public int Code { get; }
    public TdException(int code, string message) : base(message) => Code = code;
}

public interface ITdRequester
{
    Task<JsonElement> RequestAsync(JsonObject request, CancellationToken ct = default);
}

/// <summary>Thin wrapper over the tdjson C API: request/response matching through @extra.</summary>
public sealed class TdClient : ITdRequester, IDisposable
{
    private readonly int _clientId;
    private readonly Thread _thread;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private long _extra;
    private volatile bool _stop;
    private bool _started;

    /// <summary>Raised on the receiver thread for every update (message without @extra).</summary>
    public event Action<JsonElement>? Update;

    public TdClient(int logVerbosity = 1)
    {
        Execute(new JsonObject { ["@type"] = "setLogVerbosityLevel", ["new_verbosity_level"] = logVerbosity });
        _clientId = TdNative.td_create_client_id();
        _thread = new Thread(Loop) { IsBackground = true, Name = "TDLib receiver" };
    }

    /// <summary>Subscribe to Update first, then call Start().</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _thread.Start();
        // TDLib starts producing updates after the first request.
        _ = RequestAsync(new JsonObject { ["@type"] = "getOption", ["name"] = "version" })
            .ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }

    public Task<JsonElement> RequestAsync(JsonObject request, CancellationToken ct = default)
    {
        var extra = Interlocked.Increment(ref _extra);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[extra] = tcs;
        request["@extra"] = extra;
        Send(request.ToJsonString());
        if (ct.CanBeCanceled)
        {
            ct.Register(() =>
            {
                if (_pending.TryRemove(extra, out var t)) t.TrySetCanceled(ct);
            });
        }
        return tcs.Task;
    }

    private void Send(string json)
    {
        var ptr = Marshal.StringToCoTaskMemUTF8(json);
        try { TdNative.td_send(_clientId, ptr); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    private static void Execute(JsonObject request)
    {
        var ptr = Marshal.StringToCoTaskMemUTF8(request.ToJsonString());
        try { TdNative.td_execute(ptr); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    private void Loop()
    {
        while (!_stop)
        {
            var ptr = TdNative.td_receive(1.0);
            if (ptr == IntPtr.Zero) continue;
            var json = Marshal.PtrToStringUTF8(ptr);
            if (json is null) continue;
            try { Handle(json); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("TDLib handler error: " + ex); }
        }
    }

    private void Handle(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.Clone();
        if (root.TryGet("@extra", out _))
        {
            if (_pending.TryRemove(root.Long("@extra"), out var tcs))
            {
                if (root.TdType() == "error")
                    tcs.TrySetException(new TdException(root.Int("code"), root.Str("message")));
                else
                    tcs.TrySetResult(root);
            }
            return;
        }
        Update?.Invoke(root);
    }

    public void Dispose()
    {
        if (_started && !_stop)
        {
            try { Send("{\"@type\":\"close\"}"); } catch { }
        }
        // Give TDLib a moment to flush its database before the process exits.
        Thread.Sleep(300);
        _stop = true;
    }
}
