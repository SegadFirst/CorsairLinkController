using CorsairLink.Devices.CommanderCore;
using CorsairLink.Lighting;
using System.Text;

namespace CorsairLink.Devices;

public sealed class CommanderCoreDevice : DeviceBase, ILightingDevice
{
    private static class Commands
    {
        // This device family supports custom communication handles.
        // Claim use of the 0xfc (236) handle.
        // Note to other developers reading this: choose a different handle.
        private const byte HANDLE_ID = 0xfc;

        public static ReadOnlySpan<byte> EnterSoftwareMode => new byte[] { 0x01, 0x03, 0x00, 0x02 };
        public static ReadOnlySpan<byte> EnterHardwareMode => new byte[] { 0x01, 0x03, 0x00, 0x01 };
        public static ReadOnlySpan<byte> ReadFirmwareVersion => new byte[] { 0x02, 0x13 };
        public static ReadOnlySpan<byte> OpenEndpoint => new byte[] { 0x0d, HANDLE_ID };
        public static ReadOnlySpan<byte> CloseEndpoint => new byte[] { 0x05, 0x01, HANDLE_ID };
        public static ReadOnlySpan<byte> Read => new byte[] { 0x08, HANDLE_ID };
        public static ReadOnlySpan<byte> Write => new byte[] { 0x06, HANDLE_ID };
        public static ReadOnlySpan<byte> WriteContinue => new byte[] { 0x07, HANDLE_ID };

        // Lighting uses its own handle so the color endpoint can stay open while the fan handle
        // opens/closes its endpoints: each frame is then just the write packets (no open/close).
        private const byte LIGHTING_HANDLE_ID = 0x00;

        public static ReadOnlySpan<byte> OpenLightingEndpoint => new byte[] { 0x0d, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> CloseLightingEndpoint => new byte[] { 0x05, 0x01, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> WriteLighting => new byte[] { 0x06, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> WriteLightingContinue => new byte[] { 0x07, LIGHTING_HANDLE_ID };
    }

    private static class Endpoints
    {
        public static ReadOnlySpan<byte> GetSpeeds => new byte[] { 0x17 };
        public static ReadOnlySpan<byte> GetConnectedSpeeds => new byte[] { 0x1a };
        public static ReadOnlySpan<byte> GetTemperatures => new byte[] { 0x21 };
        public static ReadOnlySpan<byte> SoftwareSpeedFixedPercent => new byte[] { 0x18 };
        public static ReadOnlySpan<byte> LightingColor => new byte[] { 0x22 };
        public static ReadOnlySpan<byte> GetLedCounts => new byte[] { 0x20 };
    }

    private static class DataTypes
    {
        public static ReadOnlySpan<byte> Speeds => new byte[] { 0x06, 0x00 };
        public static ReadOnlySpan<byte> ConnectedSpeeds => new byte[] { 0x09, 0x00 };
        public static ReadOnlySpan<byte> Temperatures => new byte[] { 0x10, 0x00 };
        public static ReadOnlySpan<byte> SoftwareSpeedFixedPercent => new byte[] { 0x07, 0x00 };
        public static ReadOnlySpan<byte> LightingColor => new byte[] { 0x12, 0x00 };
    }

    private const int DEFAULT_SPEED_CHANNEL_POWER = 50;
    private const int DEFAULT_SPEED_CHANNEL_POWER_PUMP = 100;
    private const byte PERCENT_MIN = 0;
    private const byte PERCENT_MAX = 100;
    private const int SEND_COMMAND_WAIT_FOR_DATA_TYPE_READ_TIMEOUT_MS = 500;
    private const int PUMP_CHANNEL = 0;
    private const int COMMAND_PACKET_HEADER_LENGTH = 4; // report id, 0x08, command (2 bytes)
    private const int LIGHTING_KEEPALIVE_INTERVAL_MS = 5000; // device turns LEDs off after ~10 s without data
    private const int LIGHTING_MAX_CONSECUTIVE_FAILURES = 3;
    private const int LIGHTING_PAUSE_AFTER_FAILURES_MS = 60000;

    private readonly IHidDeviceProxy _device;
    private readonly IDeviceGuardManager _guardManager;
    private byte _speedChannelCount;
    private bool _isChangingDeviceMode;
    private readonly bool _firstChannelExt;
    private readonly int _packetSize;
    private readonly byte _pumpPowerMinimum;
    private readonly ChannelTrackingStore _requestedChannelPower = new();
    private readonly Dictionary<int, SpeedSensor> _speedSensors = new();
    private readonly Dictionary<int, TemperatureSensor> _temperatureSensors = new();
    private LightingSettings? _lightingSettings;
    private List<LightingZone>? _lightingZones; // from the LED count read (once per connect)
    private IReadOnlyList<(ushort Status, ushort LedCount)>? _ledCounts;
    private readonly object _lightingLock = new();
    private LightingRenderer? _lightingRenderer;
    private byte[]? _lightingFrame;
    private LightingPacketBuffer? _lightingPackets; // pre-allocated packets: no allocations per frame
    private Timer? _lightingTimer;
    private bool _lightingEndpointOpen;
    private readonly LightingFrameStats _lightingStats = new();
    private bool _lightingPortTest;
    private readonly bool _lightingPortTestPacked;
    private readonly bool _lightingPortTestCount;
    private readonly int _lightingBrightness;
    private readonly bool _restoreHardwareModeOnDisconnect;
    private bool _lightingEnabled;
    private int _lightingConsecutiveFailures;
    private long _lightingRetryAtMs;
    private long _lightingFirstFailureMs;
    private long _lightingLastWriteTicks;
    private readonly System.Diagnostics.Stopwatch _lightingClock = System.Diagnostics.Stopwatch.StartNew();
    private bool _lightingWritePending;
    private bool _isOpen;

    public CommanderCoreDevice(IHidDeviceProxy device, IDeviceGuardManager guardManager, CommanderCoreDeviceOptions options, ILogger logger)
        : base(logger)
    {
        _device = device;
        _guardManager = guardManager;

        var deviceInfo = device.GetDeviceInfo();
        Name = $"{deviceInfo.ProductName} ({deviceInfo.SerialNumber})";
        UniqueId = deviceInfo.DevicePath;

        _firstChannelExt = options.IsFirstChannelExt ?? CommanderCoreDeviceOptions.IsFirstChannelExtDefault;
        _packetSize = options.PacketSize ?? CommanderCoreDeviceOptions.PacketSizeDefault;
        _pumpPowerMinimum = (byte)Utils.Clamp(options.MinimumPumpPower ?? CommanderCoreDeviceOptions.MinimumPumpPowerDefault, PERCENT_MIN, PERCENT_MAX);
        _restoreHardwareModeOnDisconnect = options.RestoreHardwareModeOnDisconnect ?? false;

        _lightingPortTest = options.LightingPortTest ?? false;
        _lightingPortTestPacked = options.LightingPortTestPacked ?? false;
        _lightingPortTestCount = options.LightingPortTestCount ?? false;
        _lightingBrightness = options.LightingBrightness ?? 100;

        _lightingSettings = options.Lighting
            ?? (options.LightingColor is { } color ? LightingSettings.Solid(color, _lightingBrightness) : null);
        _lightingEnabled = _lightingSettings is not null;
    }

    public override string UniqueId { get; }

    public override string Name { get; }

    public override IReadOnlyCollection<SpeedSensor> SpeedSensors => _speedSensors.Values;

    public override IReadOnlyCollection<TemperatureSensor> TemperatureSensors => _temperatureSensors.Values;

    public override bool Connect(CancellationToken cancellationToken = default)
    {
        Disconnect();

        var (opened, exception) = _device.Open();
        if (opened)
        {
            _isOpen = true;
            Initialize();
            _device.OnReconnect(() => _ = TryChangeDeviceMode());
            return true;
        }

        if (exception is not null)
        {
            LogError(exception);
        }

        return false;
    }

    private bool TryChangeDeviceMode()
    {
        if (_isChangingDeviceMode)
        {
            LogWarning("Device mode change requested during device mode change.");
            return false;
        }

        using (_guardManager.AwaitExclusiveAccess())
        {
            _isChangingDeviceMode = true;
            LogInfo("Changing device mode to software-controlled");
            SendCommand(Commands.EnterSoftwareMode);
            _isChangingDeviceMode = false;
        }

        // the device dropped its software state (e.g. after reconnect): resend the colors right away
        _lightingWritePending = true;
        _lightingEndpointOpen = false;

        return true;
    }

    private void Initialize()
    {
        TryChangeDeviceMode();
        InitializeLighting();
        RefreshImpl(initialize: true);
    }

    public override void Disconnect()
    {
        _device.OnReconnect(null);
        StopLightingTimer();

        if (_isOpen && _restoreHardwareModeOnDisconnect)
        {
            try
            {
                using (_guardManager.AwaitExclusiveAccess())
                {
                    LogInfo("Changing device mode to hardware-controlled");
                    SendCommand(Commands.EnterHardwareMode);
                }
            }
            catch (Exception ex)
            {
                LogWarning("Failed to restore hardware mode on disconnect.");
                LogWarning(ex);
            }
        }

        _isOpen = false;
        _lightingEndpointOpen = false;
        _device.Close();
    }

    public override string GetFirmwareVersion()
    {
        byte[] response;

        using (_guardManager.AwaitExclusiveAccess())
        {
            response = SendCommand(Commands.ReadFirmwareVersion);
        }

        return CommanderCoreDataReader.GetFirmwareVersion(response);
    }

    public override void Refresh(CancellationToken cancellationToken = default) => RefreshImpl(initialize: false);

    private void RefreshImpl(bool initialize = false)
    {
        var connectedSpeedsResponse = ReadFromEndpoint(Endpoints.GetConnectedSpeeds, DataTypes.ConnectedSpeeds);

        if (initialize)
        {
            InitializeSpeedChannels(connectedSpeedsResponse);
        }

        WriteRequestedSpeeds();

        if (_lightingTimer is null)
        {
            TryWriteLighting(); // static lighting: keepalive from the refresh loop; animated: the timer does it
        }

        var speedsResponse = ReadFromEndpoint(Endpoints.GetSpeeds, DataTypes.Speeds);
        RefreshSpeeds(connectedSpeedsResponse, speedsResponse);

        var temperaturesResponse = ReadFromEndpoint(Endpoints.GetTemperatures, DataTypes.Temperatures);
        RefreshTemperatures(temperaturesResponse);

        if (CanLogDebug)
        {
            LogDebug(GetStateStringRepresentation());
        }
    }

    public override void SetChannelPower(int channel, int percent)
    {
        var clampMin = PERCENT_MIN;
        if (_firstChannelExt && channel == PUMP_CHANNEL)
        {
            clampMin = _pumpPowerMinimum;
        }

        _requestedChannelPower[channel] = (byte)Utils.Clamp(percent, clampMin, PERCENT_MAX);
    }

    public override void ResetChannel(int channel)
    {
        var value = DEFAULT_SPEED_CHANNEL_POWER;
        if (_firstChannelExt && channel == PUMP_CHANNEL)
        {
            value = DEFAULT_SPEED_CHANNEL_POWER_PUMP;
        }

        SetChannelPower(channel, value);
    }

    private void RefreshTemperatures(EndpointResponse temperaturesResponse)
    {
        var sensors = GetTemperatureSensors(temperaturesResponse);

        foreach (var sensor in sensors)
        {
            if (!_temperatureSensors.TryGetValue(sensor.Channel, out var existingSensor))
            {
                _temperatureSensors[sensor.Channel] = sensor;
                continue;
            }

            existingSensor.TemperatureCelsius = sensor.TemperatureCelsius;
        }
    }

    private void RefreshSpeeds(EndpointResponse connectedSpeedsResponse, EndpointResponse speedsResponse)
    {
        var sensors = GetSpeedSensors(connectedSpeedsResponse, speedsResponse);

        foreach (var sensor in sensors)
        {
            if (!_speedSensors.TryGetValue(sensor.Channel, out var existingSensor))
            {
                _speedSensors[sensor.Channel] = sensor;
                continue;
            }

            existingSensor.Rpm = sensor.Rpm;
        }
    }

    private void InitializeSpeedChannels(EndpointResponse connectedSpeedsResponse)
    {
        _speedChannelCount = CommanderCoreDataReader.GetSpeedSensorCount(connectedSpeedsResponse.Payload);
        _requestedChannelPower.Clear();

        for (int i = 0; i < _speedChannelCount; i++)
        {
            ResetChannel(i);
        }
    }

    private IReadOnlyCollection<SpeedSensor> GetSpeedSensors(EndpointResponse connectedSpeedsResponse, EndpointResponse speedsResponse)
    {
        var speedSensors = CommanderCoreDataReader.GetSpeedSensors(connectedSpeedsResponse.Payload, speedsResponse.Payload);
        var sensors = new List<SpeedSensor>(speedSensors.Count);

        foreach (var speedSensor in speedSensors)
        {
            var i = speedSensor.Channel;

            if (!_firstChannelExt)
            {
                sensors.Add(new SpeedSensor($"Fan #{i + 1}", i, speedSensor.Rpm, supportsControl: true));
            }
            else
            {
                sensors.Add(new SpeedSensor(i == PUMP_CHANNEL ? "Pump" : $"Fan #{i}", i, speedSensor.Rpm, supportsControl: true));
            }
        }

        return sensors;
    }

    private IReadOnlyCollection<TemperatureSensor> GetTemperatureSensors(EndpointResponse temperaturesResponse)
    {
        var temperatureSensors = CommanderCoreDataReader.GetTemperatureSensors(temperaturesResponse.Payload);
        var sensors = new List<TemperatureSensor>(temperatureSensors.Count);

        foreach (var temperatureSensor in temperatureSensors)
        {
            var i = temperatureSensor.Channel;

            if (!_firstChannelExt)
            {
                sensors.Add(new TemperatureSensor($"Temp #{i + 1}", i, temperatureSensor.TempCelsius));
            }
            else
            {
                sensors.Add(new TemperatureSensor(i == PUMP_CHANNEL ? "Liquid Temp" : $"Temp #{i}", i, temperatureSensor.TempCelsius));
            }
        }

        return sensors;
    }

    private void WriteRequestedSpeeds()
    {
        if (!_requestedChannelPower.ApplyChanges())
        {
            return;
        }

        var channelSpeeds = new Dictionary<int, byte>(_speedChannelCount);
        for (var channel = 0; channel < _speedChannelCount; channel++)
        {
            channelSpeeds[channel] = _requestedChannelPower[channel];
        }

        var data = CommanderCoreDataWriter.CreateSoftwareSpeedFixedPercentData(channelSpeeds);

        WriteToEndpoint(Endpoints.SoftwareSpeedFixedPercent, DataTypes.SoftwareSpeedFixedPercent, data);
    }

    private IReadOnlyList<(ushort Status, ushort LedCount)>? ReadLedCounts()
    {
        try
        {
            byte[] res;
            using (_guardManager.AwaitExclusiveAccess())
            {
                SendCommand(Commands.CloseEndpoint, Endpoints.GetLedCounts);
                SendCommand(Commands.OpenEndpoint, Endpoints.GetLedCounts);
                res = SendCommand(Commands.Read);
                SendCommand(Commands.CloseEndpoint, Endpoints.GetLedCounts);
            }

            var counts = CommanderCoreDataReader.GetLedCounts(res);
            var desc = string.Join(", ", counts.Select((c, i) => $"{(i == 0 ? "pump" : $"port{i}")}={c.LedCount} (status {c.Status})"));
            LogInfo($"Lighting LED counts (endpoint 0x20, data type {res.AsSpan(3, 2).ToArray().ToHexString()}): {desc}");
            return counts.Count > 0 ? counts : null;
        }
        catch (Exception ex)
        {
            LogWarning("Could not read LED counts (endpoint 0x20). Using the default lighting layout.");
            LogWarning(ex);
            return null;
        }
    }

    public IReadOnlyList<string> LightingZoneIds => _lightingZones?.Select(z => z.Id).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    public IReadOnlyList<(string ZoneId, byte[] Rgb)> SnapshotZoneColors()
    {
        var zones = _lightingZones;
        var frame = _lightingFrame;
        if (zones is null || frame is null || _lightingRenderer is null)
        {
            return Array.Empty<(string, byte[])>();
        }

        var result = new List<(string, byte[])>(zones.Count);
        var offset = 0;
        foreach (var zone in zones)
        {
            var length = zone.LedCount * 3;
            if (offset + length > frame.Length)
            {
                break;
            }

            result.Add((zone.Id, frame.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        return result;
    }

    public void ApplyLighting(LightingSettings? settings)
    {
        StopLightingTimer();

        lock (_lightingLock)
        {
            _lightingSettings = settings ?? LightingSettings.Solid(new RgbColor(0, 0, 0), 0);
            _lightingEnabled = true;
            _lightingPortTest = false;
            _lightingConsecutiveFailures = 0;

            if (!_isOpen)
            {
                return; // applied on next connect
            }

            EnsureLightingZones();
            BuildLightingRenderer(writeNow: true);
        }
    }

    private void InitializeLighting()
    {
        StopLightingTimer();
        _lightingZones = null;
        _ledCounts = null;

        if (!_lightingEnabled || _lightingSettings is null)
        {
            return;
        }

        EnsureLightingZones();

        if (_lightingPortTest && _ledCounts is not null)
        {
            var maxChunkLength = _packetSize + 1 - COMMAND_PACKET_HEADER_LENGTH;
            var portLeds = _ledCounts.Skip(1).Select(x => (int)x.LedCount).ToList();
            var data = CommanderCoreDataWriter.CreatePortTestLightingData(_ledCounts[0].LedCount, portLeds, _lightingPortTestPacked, _lightingBrightness, _lightingPortTestCount);
            _lightingRenderer = null;
            _lightingPackets = new LightingPacketBuffer(DataTypes.LightingColor, data.Length, maxChunkLength);
            _lightingPackets.Update(data);
            _lightingWritePending = true;
            LogInfo($"Lighting PORT TEST ({(_lightingPortTestPacked ? "packed" : "34-LED slots")} layout{(_lightingPortTestCount ? ", LED count" : string.Empty)}). Frame {data.Length} bytes, {_lightingPackets.Chunks.Count} packets.");
            return;
        }

        BuildLightingRenderer();
    }

    private void EnsureLightingZones()
    {
        if (_lightingZones is not null)
        {
            return;
        }

        _ledCounts = ReadLedCounts();

        // Layout verified on hardware: pump LEDs first, then the ports back to back with their reported LED counts.
        // If the counts can't be read, fall back to OpenRGB's layout (29 pump LEDs + 34-LED slot per port).
        var zones = new List<LightingZone>();
        if (_ledCounts is not null)
        {
            if (_ledCounts[0].LedCount > 0)
            {
                zones.Add(new LightingZone("core.pump", _ledCounts[0].LedCount));
            }

            for (var port = 1; port < _ledCounts.Count; port++)
            {
                if (_ledCounts[port].LedCount > 0)
                {
                    zones.Add(new LightingZone($"core.port{port}", _ledCounts[port].LedCount));
                }
            }
        }
        else
        {
            zones.Add(new LightingZone("core.pump", CommanderCoreDataWriter.LightingPumpLedCount));
            for (var port = 1; port <= CommanderCoreDataWriter.LightingPortCount; port++)
            {
                zones.Add(new LightingZone($"core.port{port}", CommanderCoreDataWriter.LightingLedsPerPort));
            }
        }

        _lightingZones = zones;
    }

    private void BuildLightingRenderer(bool writeNow = false)
    {
        _lightingRenderer = null;
        _lightingPackets = null;

        if (_lightingSettings is null || _lightingZones is null)
        {
            return;
        }

        var renderer = new LightingRenderer(_lightingSettings, _lightingZones);
        if (renderer.FrameLength == 0)
        {
            LogInfo("Lighting: no RGB LEDs reported on this device.");
            return;
        }

        var maxChunkLength = _packetSize + 1 - COMMAND_PACKET_HEADER_LENGTH;
        _lightingFrame = new byte[renderer.FrameLength];
        _lightingPackets = new LightingPacketBuffer(DataTypes.LightingColor, renderer.FrameLength, maxChunkLength);
        _lightingRenderer = renderer;
        _lightingWritePending = true;

        LogInfo($"Lighting zones: {string.Join("; ", renderer.DescribeZones())}. Frame {renderer.FrameLength} bytes, {_lightingPackets.Chunks.Count} packets{(renderer.IsAnimated ? $", animated at {1000 / renderer.FrameIntervalMs} fps" : string.Empty)}.");

        if (renderer.IsAnimated)
        {
            _lightingTimer = new Timer(_ => TryWriteLighting(fromTimer: true), null, renderer.FrameIntervalMs, renderer.FrameIntervalMs);
        }
        else if (writeNow)
        {
            ThreadPool.QueueUserWorkItem(_ => TryWriteLighting()); // static: show it now, don't wait for the next refresh
        }
    }

    private void StopLightingTimer()
    {
        var timer = Interlocked.Exchange(ref _lightingTimer, null);
        if (timer is null)
        {
            return;
        }

        timer.Dispose();

        // wait for a frame write in progress before the caller touches the device
        lock (_lightingLock)
        {
        }
    }

    private void TryWriteLighting(bool fromTimer = false)
    {
        // never overlap, never wait: a tick that finds a write in progress is dropped (and counted)
        if (!Monitor.TryEnter(_lightingLock))
        {
            if (fromTimer)
            {
                _lightingStats.RecordSkipped();
            }

            return;
        }

        try
        {
            WriteLightingIfDue();
        }
        finally
        {
            Monitor.Exit(_lightingLock);
        }
    }

    private void WriteLightingIfDue()
    {
        if (!_lightingEnabled || _lightingPackets is null)
        {
            return;
        }

        if (_lightingClock.ElapsedMilliseconds < _lightingRetryAtMs)
        {
            return; // backing off after an error
        }

        var changed = false;
        if (_lightingRenderer is not null && _lightingFrame is not null)
        {
            _lightingRenderer.Render(LightingClock.Seconds, _lightingFrame);
            changed = _lightingPackets.Update(_lightingFrame);
        }

        var now = _lightingClock.ElapsedMilliseconds;
        if (!changed && !_lightingWritePending && now - _lightingLastWriteTicks < LIGHTING_KEEPALIVE_INTERVAL_MS)
        {
            return;
        }

        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            double lockWaitMs;
            double usbMs;
            using (_guardManager.AwaitExclusiveAccess())
            {
                lockWaitMs = stopwatch.Elapsed.TotalMilliseconds;
                if (!_lightingEndpointOpen)
                {
                    SendCommand(Commands.CloseLightingEndpoint, Endpoints.LightingColor);
                    SendCommand(Commands.OpenLightingEndpoint, Endpoints.LightingColor);
                    _lightingEndpointOpen = true;
                }

                var chunks = _lightingPackets.Chunks;
                for (var i = 0; i < chunks.Count; i++)
                {
                    SendCommand(i == 0 ? Commands.WriteLighting : Commands.WriteLightingContinue, chunks[i]);
                }

                usbMs = stopwatch.Elapsed.TotalMilliseconds - lockWaitMs;
            }

            _lightingLastWriteTicks = now;
            _lightingWritePending = false;
            _lightingConsecutiveFailures = 0;

            if (_lightingTimer is not null)
            {
                _lightingStats.RecordFrame(now, usbMs, lockWaitMs);
                if (_lightingStats.TryReport(now) is { } report)
                {
                    LogInfo(report);
                }
            }
        }
        catch (Exception ex)
        {
            // lighting must never break fan control: back off, and pause (not give up) after repeated failures
            _lightingEndpointOpen = false;
            _lightingWritePending = true;

            if (ex is CorsairLinkDeviceException && Equals(ex.Data["errorCode"], "03"))
            {
                // the device left software mode (e.g. another program touched it): the fan refresh restores
                // the mode; just retry shortly, this is not a lighting failure
                _lightingRetryAtMs = now + 500;
                return;
            }

            if (_lightingConsecutiveFailures == 0)
            {
                _lightingFirstFailureMs = now;
            }

            _lightingConsecutiveFailures++;
            _lightingRetryAtMs = now + 1000L * _lightingConsecutiveFailures;
            LogWarning($"Lighting write failed ({_lightingConsecutiveFailures}/{LIGHTING_MAX_CONSECUTIVE_FAILURES}), retrying in {_lightingConsecutiveFailures} s.");
            LogWarning(ex);

            if (_lightingConsecutiveFailures >= LIGHTING_MAX_CONSECUTIVE_FAILURES && now - _lightingFirstFailureMs >= 2000)
            {
                _lightingConsecutiveFailures = 0;
                _lightingRetryAtMs = now + LIGHTING_PAUSE_AFTER_FAILURES_MS;
                LogError($"Lighting paused for {LIGHTING_PAUSE_AFTER_FAILURES_MS / 1000} s after repeated failures; it will retry by itself. Fan control is not affected.");
            }
        }
    }

    private byte[] SendCommand(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default, ReadOnlySpan<byte> waitForDataType = default)
    {
        var writeBuf = CommanderCoreDataWriter.CreateCommandPacket(_packetSize + 1, command, data);
        var readBuf = new byte[_packetSize];

        Write(writeBuf);
        Read(readBuf);

        if (waitForDataType.Length == 2)
        {
            var cts = new CancellationTokenSource(SEND_COMMAND_WAIT_FOR_DATA_TYPE_READ_TIMEOUT_MS);

            while (!cts.IsCancellationRequested && !DoesResponseDataTypeMatchExpected(readBuf, waitForDataType))
            {
                Read(readBuf);
            }

            if (cts.IsCancellationRequested)
            {
                throw CreateCommandException("Operation canceled: The expected data type was not read within the specified time.", command, data, waitForDataType);
            }
        }

        return readBuf.AsSpan(1).ToArray();
    }

    private static CorsairLinkDeviceException CreateCommandException(string message, ReadOnlySpan<byte> command, ReadOnlySpan<byte> data, ReadOnlySpan<byte> waitForDataType)
    {
        var exception = new CorsairLinkDeviceException(message);
        exception.Data[nameof(command)] = command.ToHexString();
        exception.Data[nameof(data)] = data.ToHexString();
        exception.Data[nameof(waitForDataType)] = waitForDataType.ToHexString();
        return exception;
    }

    private bool DoesResponseDataTypeMatchExpected(byte[] responseBuffer, ReadOnlySpan<byte> expectedDataType)
    {
        var resDataType = responseBuffer.AsSpan(4, 2);
        return resDataType.SequenceEqual(expectedDataType);
    }

    private EndpointResponse ReadFromEndpoint(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType)
    {
        byte[] res;

        using (_guardManager.AwaitExclusiveAccess())
        {
            SendCommand(Commands.CloseEndpoint, endpoint);
            SendCommand(Commands.OpenEndpoint, endpoint);
            res = SendCommand(Commands.Read, waitForDataType: dataType);
            SendCommand(Commands.CloseEndpoint, endpoint);
        }

        return new EndpointResponse(res, dataType);
    }

    private void WriteToEndpoint(ReadOnlySpan<byte> endpoint, ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        var writeBuf = CommanderCoreDataWriter.CreateWriteData(dataType, data);

        using (_guardManager.AwaitExclusiveAccess())
        {
            SendCommand(Commands.CloseEndpoint, endpoint);
            SendCommand(Commands.OpenEndpoint, endpoint);
            SendCommand(Commands.Write, writeBuf);
            SendCommand(Commands.CloseEndpoint, endpoint);
        }
    }

    private void Write(byte[] buffer)
    {
        if (CanLogDebug)
        {
            LogDebug($"WRITE: {buffer.ToHexString()}");
        }

        try
        {
            _device.Write(buffer);
        }
        catch (TimeoutException)
        {
            if (!TryChangeDeviceMode())
            {
                throw;
            }
        }
    }

    private void Read(byte[] buffer)
    {
        try
        {
            _device.Read(buffer);
        }
        catch (TimeoutException)
        {
            if (!TryChangeDeviceMode())
            {
                throw;
            }
        }

        if (CanLogDebug)
        {
            LogDebug($"READ:  {buffer.ToHexString()}");
        }
    }

    private string GetStateStringRepresentation()
    {
        var sb = new StringBuilder().AppendLine("STATE");

        foreach (var channel in _requestedChannelPower.Channels)
        {
            sb.AppendLine($"Requested power for channel {channel}: {_requestedChannelPower[channel]} %");
        }

        foreach (var sensor in SpeedSensors)
        {
            sb.AppendLine(sensor.ToString());
        }

        foreach (var sensor in TemperatureSensors)
        {
            sb.AppendLine(sensor.ToString());
        }

        return sb.ToString();
    }

    private class EndpointResponse
    {
        public EndpointResponse(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> dataType)
        {
            Payload = payload.ToArray();
            DataType = dataType.ToArray();
        }

        public byte[] Payload { get; }
        public byte[] DataType { get; }

        public ReadOnlySpan<byte> GetData() => Payload.AsSpan().Slice(5);
    }
}
