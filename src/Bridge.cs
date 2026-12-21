using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GornCoop;

// Test-only RPC server, wire-compatible with coop-anything tools/bridge PROTOCOL.md v1:
// one JSON object per line over TCP on loopback. Main-thread methods are queued and run from Pump().
public sealed class Bridge
{
    public delegate JsonNode Handler(JsonObject p);

    sealed class Pending
    {
        public JsonNode Id;
        public string Method;
        public JsonObject Params;
        public DateTime Deadline;
        public TaskCompletionSource<string> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly Dictionary<string, Handler> _main = new();
    readonly Dictionary<string, Handler> _direct = new();
    readonly ConcurrentQueue<Pending> _queue = new();
    readonly ConcurrentQueue<JsonObject> _events = new();
    TcpListener _listener;
    volatile bool _running;
    long _frames;
    long _lastPumpTicks;
    public int Port { get; private set; }
    public string Game = "gorn2";
    public string Build = "dev";

    public void Register(string name, Handler h, bool direct = false)
    {
        if (direct) _direct[name] = h; else _main[name] = h;
    }

    public void PushEvent(string type, JsonNode data)
    {
        _events.Enqueue(new JsonObject { ["t"] = DateTime.UtcNow.ToString("o"), ["type"] = type, ["data"] = data });
        while (_events.Count > 500) _events.TryDequeue(out _);
    }

    public void Start(int port, string endpointFile)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _running = true;
        new Thread(AcceptLoop) { IsBackground = true, Name = "bridge-accept" }.Start();
        if (!string.IsNullOrEmpty(endpointFile))
        {
            var o = new JsonObject
            {
                ["protocol"] = 1, ["game"] = Game, ["pid"] = Environment.ProcessId,
                ["endpoints"] = new JsonArray($"tcp://127.0.0.1:{Port}")
            };
            File.WriteAllText(endpointFile, o.ToJsonString());
        }
    }

    public void Stop()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
    }

    void AcceptLoop()
    {
        while (_running)
        {
            TcpClient c;
            try { c = _listener.AcceptTcpClient(); } catch { return; }
            new Thread(() => Serve(c)) { IsBackground = true, Name = "bridge-conn" }.Start();
        }
    }

    void Serve(TcpClient c)
    {
        using (c)
        {
            var s = c.GetStream();
            var r = new StreamReader(s, new UTF8Encoding(false));
            var w = new StreamWriter(s, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            while (_running)
            {
                string line;
                try { line = r.ReadLine(); } catch { return; }
                if (line == null) return;
                line = line.Trim();
                if (line.Length == 0) continue;
                string reply;
                try { reply = Handle(line); }
                catch (Exception e) { reply = Err(null, -32603, e.Message); }
                try { w.WriteLine(reply); } catch { return; }
            }
        }
    }

    string Handle(string line)
    {
        JsonObject req;
        try { req = JsonNode.Parse(line) as JsonObject; }
        catch { return Err(null, -32700, "parse error"); }
        if (req == null) return Err(null, -32700, "not an object");
        var id = Clone(req["id"]);
        var method = req["method"]?.GetValue<string>() ?? "";
        var p = req["params"] as JsonObject ?? new JsonObject();
        int timeoutMs = 30000;
        if (p["timeoutMs"] is JsonValue tv && tv.TryGetValue<int>(out var t)) timeoutMs = t;

        switch (method)
        {
            case "ping":
                long age = _lastPumpTicks == 0 ? -1 : (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastPumpTicks)) / TimeSpan.TicksPerMillisecond;
                return Ok(id, new JsonObject
                {
                    ["pong"] = true, ["protocol"] = 1, ["game"] = Game, ["pid"] = Environment.ProcessId,
                    ["frames"] = Interlocked.Read(ref _frames), ["mainLoopAgeMs"] = age, ["ready"] = _frames > 0, ["loadedCount"] = 0
                });
            case "version":
                return Ok(id, new JsonObject { ["protocol"] = 1, ["game"] = Game, ["build"] = Build, ["server"] = "gorncoop-cs 1", ["pid"] = Environment.ProcessId });
            case "methods":
                var arr = new JsonArray("ping", "version", "methods", "events");
                foreach (var k in _direct.Keys) arr.Add(k);
                foreach (var k in _main.Keys) arr.Add(k);
                return Ok(id, new JsonObject { ["methods"] = arr });
            case "events":
                var ev = new JsonArray();
                while (_events.TryDequeue(out var e)) ev.Add(e);
                return Ok(id, new JsonObject { ["events"] = ev });
        }
        if (_direct.TryGetValue(method, out var dh)) return Ok(id, dh(p));
        if (!_main.ContainsKey(method)) return Err(id, -32601, "method not found: " + method);

        var pend = new Pending { Id = id, Method = method, Params = p, Deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs) };
        if (_queue.Count > 256) return Err(id, -32003, "too many pending");
        _queue.Enqueue(pend);
        if (pend.Done.Task.Wait(timeoutMs + 2000)) return pend.Done.Task.Result;
        return Err(id, -32001, "main thread did not run the request in time");
    }

    // Main thread, once per frame.
    public void Pump()
    {
        Interlocked.Increment(ref _frames);
        Interlocked.Exchange(ref _lastPumpTicks, DateTime.UtcNow.Ticks);
        for (int i = 0; i < 16 && _queue.TryDequeue(out var p); i++)
        {
            if (DateTime.UtcNow > p.Deadline.AddSeconds(2)) { p.Done.TrySetResult(Err(p.Id, -32001, "expired")); continue; }
            try { p.Done.TrySetResult(Ok(p.Id, _main[p.Method](p.Params))); }
            catch (Exception e) { p.Done.TrySetResult(Err(p.Id, -32000, e.GetType().Name + ": " + e.Message)); }
        }
    }

    static JsonNode Clone(JsonNode n) => n == null ? null : JsonNode.Parse(n.ToJsonString());

    static string Ok(JsonNode id, JsonNode result) =>
        new JsonObject { ["id"] = Clone(id), ["result"] = result }.ToJsonString();

    static string Err(JsonNode id, int code, string msg) =>
        new JsonObject { ["id"] = Clone(id), ["error"] = new JsonObject { ["code"] = code, ["message"] = msg } }.ToJsonString();
}
