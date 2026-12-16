using CorsairLink.FanEngine;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CorsairLink.Controller;

/// <summary>mcp.json: whether the MCP server runs, its port and the bearer token clients must send.</summary>
public sealed class McpSettings
{
    public const int DefaultPort = 8765;

    public bool Enabled { get; set; }
    public int Port { get; set; } = DefaultPort;
    public string Token { get; set; } = string.Empty;

    private static string PathOf => Path.Combine(AppPaths.DataDirectory, "mcp.json");

    public static McpSettings Load()
    {
        try
        {
            if (File.Exists(PathOf) && JsonSerializer.Deserialize<McpSettings>(File.ReadAllText(PathOf), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) is { } s)
            {
                if (s.Port is < 1024 or > 65535)
                {
                    s.Port = DefaultPort;
                }

                return s;
            }
        }
        catch
        {
            // unreadable: defaults (disabled)
        }

        return new McpSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var tmp = PathOf + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        File.Move(tmp, PathOf, overwrite: true);
    }

    public void EnsureToken()
    {
        if (Token.Length < 32)
        {
            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        }
    }
}

/// <summary>
/// Model Context Protocol server (Streamable HTTP, JSON responses) so an AI client can read the PC's cooling state
/// and adjust it. Runs inside the app, so it sees the live control loop.
///
/// Safety: listens on 127.0.0.1 only, needs "Authorization: Bearer &lt;token&gt;", rejects browser requests
/// (Origin header) and foreign Host headers (DNS rebinding). Speed holds expire by themselves, have a floor,
/// and never touch the watchdog; configuration changes are validated and the previous fans.json is kept.
/// </summary>
public sealed class McpServer : IDisposable
{
    private const string LOG = "MCP";
    private const string ProtocolVersion = "2025-03-26";
    private const int MaxBodyBytes = 1024 * 1024;
    private const int MinHoldPercent = 20;
    private const int MaxHoldSeconds = 300;

    private readonly ControllerService _service;
    private readonly FileLogger _logger;
    private readonly McpSettings _settings;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public McpServer(ControllerService service, FileLogger logger, McpSettings settings)
    {
        _service = service;
        _logger = logger;
        _settings = settings;
    }

    public bool Running => _listener?.IsListening == true;
    public string Url => $"http://127.0.0.1:{_settings.Port}/mcp";

    public void Start()
    {
        if (Running)
        {
            return;
        }

        _settings.EnsureToken();
        _settings.Save();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{_settings.Port}/mcp/");
        listener.Prefixes.Add($"http://127.0.0.1:{_settings.Port}/mcp");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            _logger.Error(LOG, $"Could not listen on {Url}", ex);
            listener.Close();
            throw;
        }

        _listener = listener;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoop(listener, _cts.Token));
        _logger.Info(LOG, $"MCP server listening on {Url}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        try
        {
            _listener?.Close();
        }
        catch
        {
            // already closed
        }

        if (_listener is not null)
        {
            _logger.Info(LOG, "MCP server stopped");
        }

        _listener = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoop(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break; // listener closed
            }

            _ = Task.Run(() => Handle(context), ct);
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            if (!IsAllowedHost(request) || request.Headers["Origin"] is not null)
            {
                Reply(response, 403, "Forbidden");
                return;
            }

            if (!TokenMatches(request.Headers["Authorization"]))
            {
                response.AddHeader("WWW-Authenticate", "Bearer");
                Reply(response, 401, "Unauthorized");
                return;
            }

            switch (request.HttpMethod)
            {
                case "POST":
                    break;
                case "DELETE":
                    Reply(response, 200, null); // stateless: nothing to close
                    return;
                default:
                    response.AddHeader("Allow", "POST, DELETE");
                    Reply(response, 405, "Use POST (no server-initiated stream).");
                    return;
            }

            if (request.ContentLength64 > MaxBodyBytes)
            {
                Reply(response, 413, "Too large");
                return;
            }

            string body;
            using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
            {
                body = reader.ReadToEnd();
            }

            if (body.Length > MaxBodyBytes)
            {
                Reply(response, 413, "Too large");
                return;
            }

            JsonNode? payload;
            try
            {
                payload = JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                ReplyJson(response, Error(null, -32700, "Parse error"));
                return;
            }

            if (payload is JsonArray batch)
            {
                var results = new JsonArray();
                foreach (var item in batch.OfType<JsonObject>())
                {
                    if (Dispatch(item) is { } r)
                    {
                        results.Add(r);
                    }
                }

                if (results.Count == 0)
                {
                    Reply(response, 202, null);
                }
                else
                {
                    ReplyJson(response, results);
                }

                return;
            }

            if (payload is not JsonObject single)
            {
                ReplyJson(response, Error(null, -32600, "Invalid Request"));
                return;
            }

            var result = Dispatch(single);
            if (result is null)
            {
                Reply(response, 202, null); // notification
            }
            else
            {
                ReplyJson(response, result);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, "Request failed", ex);
            try
            {
                Reply(response, 500, "Internal error");
            }
            catch
            {
                // connection gone
            }
        }
    }

    private bool IsAllowedHost(HttpListenerRequest request)
    {
        var host = request.Headers["Host"];
        return host is not null && (host.Equals($"127.0.0.1:{_settings.Port}", StringComparison.Ordinal) || host.Equals($"localhost:{_settings.Port}", StringComparison.OrdinalIgnoreCase));
    }

    private bool TokenMatches(string? header)
    {
        const string prefix = "Bearer ";
        if (header is null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || _settings.Token.Length == 0)
        {
            return false;
        }

        var given = Encoding.UTF8.GetBytes(header[prefix.Length..].Trim());
        var expected = Encoding.UTF8.GetBytes(_settings.Token);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    private static void Reply(HttpListenerResponse response, int status, string? text)
    {
        response.StatusCode = status;
        if (text is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            response.ContentType = "text/plain; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
        }

        response.Close();
    }

    private static void ReplyJson(HttpListenerResponse response, JsonNode node)
    {
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        response.StatusCode = 200;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes);
        response.Close();
    }

    // --- JSON-RPC ---

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static JsonObject Ok(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    /// <summary>Handles one message; null for notifications and responses (nothing to answer).</summary>
    private JsonObject? Dispatch(JsonObject message)
    {
        var id = message["id"];
        var method = message["method"]?.GetValue<string>();
        if (method is null)
        {
            return null; // a response from the client: we send no requests
        }

        if (id is null)
        {
            return null; // notification (e.g. notifications/initialized)
        }

        try
        {
            switch (method)
            {
                case "initialize":
                    return Ok(id, new JsonObject
                    {
                        ["protocolVersion"] = ProtocolVersion,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "corsairlink-controller", ["version"] = Updater.CurrentText },
                        ["instructions"] = "Controls the PC cooling (fans, pump, graphics card fans) of CorsairLink Controller. Start with get_status. "
                            + "Speed holds are temporary and the watchdog (beast mode) always wins. Temperatures are °C, speeds are percent.",
                    });
                case "ping":
                    return Ok(id, new JsonObject());
                case "tools/list":
                    return Ok(id, new JsonObject { ["tools"] = Tools.Descriptors() });
                case "tools/call":
                    return Ok(id, CallTool(message["params"] as JsonObject));
                default:
                    return Error(id, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(LOG, $"{method} failed", ex);
            return Error(id, -32603, ex.Message);
        }
    }

    private JsonObject CallTool(JsonObject? parameters)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? string.Empty;
        var args = parameters?["arguments"] as JsonObject ?? new JsonObject();
        try
        {
            var result = name switch
            {
                "get_status" => GetStatus(),
                "list_sensors" => ListSensors(args),
                "get_fan_config" => JsonNode.Parse(_service.EditableConfig().ToJson())!,
                "update_fan_config" => UpdateFanConfig(args),
                "hold_fan_speed" => HoldFanSpeed(args),
                "release_fan_speed" => ReleaseFanSpeed(args),
                "set_beast_mode" => SetBeast(args),
                "list_profiles" => JsonSerializer.SerializeToNode(ProfileStore.List())!,
                "apply_profile" => ApplyProfile(args),
                _ => throw new ArgumentException($"Unknown tool '{name}'."),
            };

            _logger.Info(LOG, $"tool {name}{(name.StartsWith("get_") || name.StartsWith("list_") ? string.Empty : " " + args.ToJsonString())}");
            return Content(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), isError: false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or JsonException or InvalidDataException or FileNotFoundException)
        {
            return Content(ex.Message, isError: true); // the AI sees the reason and can retry
        }
    }

    private static JsonObject Content(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    // --- tools ---

    private static readonly JsonSerializerOptions Dto = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private JsonNode GetStatus()
    {
        var s = _service.Status ?? throw new InvalidOperationException("The control loop has not produced a reading yet; try again in a second.");
        var config = _service.EditableConfig();
        return new JsonObject
        {
            ["time"] = s.Time,
            ["problem"] = s.Problem,
            ["devices"] = JsonSerializer.SerializeToNode(s.Devices, Dto),
            ["beast"] = JsonSerializer.SerializeToNode(s.Beast, Dto),
            ["alerts"] = JsonSerializer.SerializeToNode(s.Alerts, Dto),
            ["recentEvents"] = JsonSerializer.SerializeToNode(s.Events.Take(10), Dto),
            ["controls"] = new JsonArray(s.Controls.Select(c =>
            {
                var cfg = config.Controls.FirstOrDefault(x => x.Name == c.Name);
                var node = (JsonObject)JsonSerializer.SerializeToNode(c, Dto)!;
                if (cfg is not null)
                {
                    node["device"] = cfg.Device.ToString().ToLowerInvariant();
                    node["channel"] = cfg.Channel;
                    node["isPump"] = cfg.IsPump;
                    node["minPercent"] = cfg.MinPercent;
                    node["maxPercent"] = cfg.MaxPercent;
                }

                return (JsonNode)node;
            }).ToArray()),
            ["curveSensors"] = JsonSerializer.SerializeToNode(s.Sensors, Dto),
        };
    }

    private JsonNode ListSensors(JsonObject args)
    {
        var s = _service.Status ?? throw new InvalidOperationException("No reading yet.");
        var filter = args["filter"]?.GetValue<string>();
        var items = s.AllSensors.Where(x => string.IsNullOrEmpty(filter) || x.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) || x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        return JsonSerializer.SerializeToNode(items.Take(300), Dto)!;
    }

    private (DeviceKind Kind, int Channel) ResolveChannel(JsonObject args)
    {
        if (!Enum.TryParse<DeviceKind>(args["device"]?.GetValue<string>(), ignoreCase: true, out var kind))
        {
            throw new ArgumentException("'device' must be core, link or gpu.");
        }

        var channel = args["channel"]?.GetValue<int>() ?? throw new ArgumentException("'channel' is required.");
        if (!_service.EditableConfig().Controls.Any(c => c.Device == kind && c.Channel == channel))
        {
            throw new ArgumentException($"{kind} channel {channel} is not a control in fans.json (see get_status).");
        }

        return (kind, channel);
    }

    private JsonNode HoldFanSpeed(JsonObject args)
    {
        var (kind, channel) = ResolveChannel(args);
        var percent = args["percent"]?.GetValue<int>() ?? throw new ArgumentException("'percent' is required.");
        var seconds = args["seconds"]?.GetValue<int>() ?? 30;
        if (percent is < MinHoldPercent or > 100)
        {
            throw new ArgumentException($"'percent' must be {MinHoldPercent}-100 (a hold below {MinHoldPercent} % could overheat the PC).");
        }

        seconds = Math.Clamp(seconds, 1, MaxHoldSeconds);
        _service.Fans.Override(kind, channel, percent, TimeSpan.FromSeconds(seconds));
        return new JsonObject { ["held"] = true, ["device"] = kind.ToString().ToLowerInvariant(), ["channel"] = channel, ["percent"] = percent, ["seconds"] = seconds, ["note"] = "Expires by itself. Beast mode / watchdog still raise speeds when needed." };
    }

    private JsonNode ReleaseFanSpeed(JsonObject args)
    {
        var (kind, channel) = ResolveChannel(args);
        _service.Fans.ClearOverride(kind, channel);
        return new JsonObject { ["released"] = true };
    }

    private JsonNode SetBeast(JsonObject args)
    {
        var on = args["on"]?.GetValue<bool>() ?? throw new ArgumentException("'on' (boolean) is required.");
        _service.SetManualBeast(on);
        return new JsonObject { ["beastMode"] = on };
    }

    private JsonNode UpdateFanConfig(JsonObject args)
    {
        var node = args["config"] ?? throw new ArgumentException("'config' (the full fans.json object) is required; start from get_fan_config.");
        var config = FanConfig.Parse(node is JsonValue v && v.TryGetValue<string>(out var text) ? text : node.ToJsonString());
        var current = _service.EditableConfig();

        var problems = new List<string>();
        if (current.Guardian.Enabled && !config.Guardian.Enabled)
        {
            problems.Add("The watchdog (guardian) cannot be turned off through MCP.");
        }

        foreach (var pump in config.Controls.Where(c => c.Enabled && c.IsPump && (c.Manual ?? c.MinPercent) < MinHoldPercent))
        {
            problems.Add($"Pump '{pump.Name}' must not run below {MinHoldPercent} % (minPercent/manual).");
        }

        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", problems));
        }

        // keep the previous file (last 5) so a bad change can be undone by hand
        var backup = Path.Combine(AppPaths.DataDirectory, $"fans.before-mcp-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        current.Save(backup);
        foreach (var old in Directory.GetFiles(AppPaths.DataDirectory, "fans.before-mcp-*.json").OrderDescending().Skip(5))
        {
            File.Delete(old);
        }

        var errors = _service.ApplyFanConfig(config);
        if (errors.Count > 0)
        {
            throw new ArgumentException("Configuration rejected, nothing changed: " + string.Join(" | ", errors));
        }

        return new JsonObject { ["applied"] = true, ["controls"] = config.Controls.Count, ["curves"] = config.Curves.Count, ["backup"] = backup };
    }

    private JsonNode ApplyProfile(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? throw new ArgumentException("'id' is required (see list_profiles).");
        if (!ProfileStore.List().Any(p => p.Id == id))
        {
            throw new ArgumentException($"No profile '{id}'.");
        }

        var (kind, fansJson, lightingJson) = ProfileStore.Load(id);
        if (fansJson is not null)
        {
            var errors = _service.ApplyFanConfig(FanConfig.Parse(fansJson));
            if (errors.Count > 0)
            {
                throw new ArgumentException("Profile not applied: " + string.Join(" | ", errors));
            }
        }

        ProfileStore.WriteLighting(lightingJson);
        return new JsonObject { ["applied"] = id, ["kind"] = kind, ["note"] = "An open CorsairLink window refreshes when it is reopened." };
    }

    // --- tool descriptions ---

    private static class Tools
    {
        private static JsonObject Schema(JsonObject? properties = null, params string[] required) => new()
        {
            ["type"] = "object",
            ["properties"] = properties ?? new JsonObject(),
            ["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
        };

        private static JsonObject Prop(string type, string description) => new() { ["type"] = type, ["description"] = description };

        private static JsonObject Tool(string name, string description, JsonObject schema, bool readOnly) => new()
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema,
            ["annotations"] = new JsonObject { ["readOnlyHint"] = readOnly, ["destructiveHint"] = false },
        };

        private static JsonObject Channel() => new()
        {
            ["device"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("core", "link", "gpu"), ["description"] = "Controller of the fan (as in get_status controls[].device)." },
            ["channel"] = Prop("integer", "Channel number (get_status controls[].channel)."),
        };

        public static JsonArray Descriptors()
        {
            var hold = Channel();
            hold["percent"] = Prop("integer", $"Speed, {MinHoldPercent}-100 %.");
            hold["seconds"] = Prop("integer", $"How long to hold, 1-{MaxHoldSeconds} (default 30). It expires on its own.");

            return new JsonArray(
                Tool("get_status", "Live cooling state: every fan/pump with its curve, target percent, RPM and fail-safe flag; the sensors the curves use; devices; watchdog alerts, beast mode and recent events.", Schema(), true),
                Tool("list_sensors", "All temperature/load sensors with their current value and id (ids are what curves use as 'source').", Schema(new JsonObject { ["filter"] = Prop("string", "Optional text to match in the id or name, e.g. 'cpu' or 'gpu'.") }), true),
                Tool("get_fan_config", "The fan configuration in use (fans.json): curves, controls and watchdog thresholds. Edit it and send it back with update_fan_config.", Schema(), true),
                Tool("update_fan_config", "Replace the fan configuration. Send the complete object (from get_fan_config, modified). It is validated first; the previous version is saved as fans.before-mcp-*.json. The watchdog cannot be disabled and pumps cannot be set below 20 %.", Schema(new JsonObject { ["config"] = new JsonObject { ["type"] = "object", ["description"] = "The full fans.json content." } }, "config"), false),
                Tool("hold_fan_speed", "Temporarily force one fan/pump to a fixed speed (e.g. to test or quiet it). Expires by itself; the watchdog can still override it upward.", Schema(hold, "device", "channel", "percent"), false),
                Tool("release_fan_speed", "Cancel a hold_fan_speed so the fan goes back to its curve.", Schema(Channel(), "device", "channel"), false),
                Tool("set_beast_mode", "Turn manual beast mode on (all ventilation to 100 %) or off.", Schema(new JsonObject { ["on"] = Prop("boolean", "true = 100 % everywhere until turned off.") }, "on"), false),
                Tool("list_profiles", "Saved profiles (full = fans + lighting, lighting = lighting only).", Schema(), true),
                Tool("apply_profile", "Apply a saved profile (fans and/or lighting).", Schema(new JsonObject { ["id"] = Prop("string", "Profile id from list_profiles.") }, "id"), false));
        }
    }
}
