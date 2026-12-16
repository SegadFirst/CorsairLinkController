using CorsairLink.Lighting;
using System.Text;

namespace CorsairLink.Devices.ICueLink;

public sealed class ICueLinkHubDevice : DeviceBase, ILightingDevice
{
    private static class Commands
    {
        private const byte HANDLE_ID = 0x01;

        public static ReadOnlySpan<byte> EnterSoftwareMode => new byte[] { 0x01, 0x03, 0x00, 0x02 };
        public static ReadOnlySpan<byte> EnterHardwareMode => new byte[] { 0x01, 0x03, 0x00, 0x01 };
        public static ReadOnlySpan<byte> ReadFirmwareVersion => new byte[] { 0x02, 0x13 };
        public static ReadOnlySpan<byte> OpenEndpoint => new byte[] { 0x0d, HANDLE_ID };
        public static ReadOnlySpan<byte> CloseEndpoint => new byte[] { 0x05, 0x01, HANDLE_ID };
        public static ReadOnlySpan<byte> Read => new byte[] { 0x08, HANDLE_ID };
        public static ReadOnlySpan<byte> Write => new byte[] { 0x06, HANDLE_ID };

        // Lighting uses its own handle (as OpenLinkHub does) so it never interferes with the fan handle.
        // The color endpoint is opened once and kept open between writes.
        private const byte LIGHTING_HANDLE_ID = 0x00;

        public static ReadOnlySpan<byte> OpenLightingEndpoint => new byte[] { 0x0d, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> CloseLightingEndpoint => new byte[] { 0x05, 0x01, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> WriteLighting => new byte[] { 0x06, LIGHTING_HANDLE_ID };
        public static ReadOnlySpan<byte> WriteLightingContinue => new byte[] { 0x07, LIGHTING_HANDLE_ID };
    }

    private static class Endpoints
    {
        public static ReadOnlySpan<byte> GetSpeeds => new byte[] { 0x17 };
        public static ReadOnlySpan<byte> GetTemperatures => new byte[] { 0x21 };
        public static ReadOnlySpan<byte> SoftwareSpeedFixedPercent => new byte[] { 0x18 };
        public static ReadOnlySpan<byte> GetSubDevices => new byte[] { 0x36 };
        public static ReadOnlySpan<byte> LightingColor => new byte[] { 0x22 };
    }

    private static class DataTypes
    {
        public static ReadOnlySpan<byte> Speeds => new byte[] { 0x25, 0x00 };
        public static ReadOnlySpan<byte> Temperatures => new byte[] { 0x10, 0x00 };
        public static ReadOnlySpan<byte> SoftwareSpeedFixedPercent => new byte[] { 0x07, 0x00 };
        public static ReadOnlySpan<byte> SubDevices => new byte[] { 0x21, 0x00 };
        public static ReadOnlySpan<byte> Continuation => new byte[] { };
        public static ReadOnlySpan<byte> LightingColor => new byte[] { 0x12, 0x00 };
    }

    private static class ResponseStatuses
    {
        public const byte Ok = 0x00;
        public const byte IncorrectModeError = 0x03;
    }

    private const int DEFAULT_SPEED_CHANNEL_POWER = 50;
    private const int DEFAULT_SPEED_CHANNEL_POWER_PUMP = 100;
    private const byte PERCENT_MIN = 0;
    private const byte PERCENT_MAX = 100;
    private const int SEND_COMMAND_WAIT_FOR_DATA_TYPE_READ_TIMEOUT_MS = 500;
    private const int PACKET_SIZE = 512;
    private const int PACKET_SIZE_OUT = PACKET_SIZE + 1;
    private const int COMMAND_PACKET_HEADER_LENGTH = 5; // report id, 0x00, 0x01, command (2 bytes)
    private const int LIGHTING_RESEND_INTERVAL_MS = 30000; // safety resend; the hub keeps colors while in software mode
    private const int LIGHTING_MAX_CONSECUTIVE_FAILURES = 3;
    private const int LIGHTING_PAUSE_AFTER_FAILURES_MS = 60000;
    private const int LIGHTING_MAX_TOTAL_LEDS = 238; // OpenLinkHub starts limiting brightness above this; we just don't go there
    private const byte LINK_MODEL_LCD_CAP = 0x06; // iCUE LINK cooler pump LCD cap (no LEDs in the hub color frame)
    private const byte LINK_MODEL_XD5_LCD = 0x0e; // iCUE LINK XD5 Elite LCD (no LEDs in the hub color frame)
    private const int AIO_LCD_RING_LED_COUNT = 24; // AIO with LCD cap: the cap's LED ring is appended to the pump's LEDs

    private readonly IHidDeviceProxy _device;
    private readonly IDeviceGuardManager _guardManager;
    private readonly byte _pumpPowerMinimum;
    private bool _isChangingDeviceMode;
    private bool _supportsAdditionalSubDevices;
    private bool _needsDeviceModeChange;

    private readonly ChannelTrackingStore _requestedChannelPower = new();
    private readonly Dictionary<int, SpeedSensor> _speedSensors = new();
    private readonly Dictionary<int, TemperatureSensor> _temperatureSensors = new();
    private readonly Dictionary<int, (LinkHubConnectedDevice HubDevice, KnownLinkDevice KnownDevice)> _channels = new();
    private LightingSettings? _lightingSettings;
    private IReadOnlyCollection<LinkHubConnectedDevice>? _lightingSubDevices; // last sub-device list
    private List<LightingZone>? _lightingZones;
    private bool _lightingLayoutInvalid; // unknown LED count / too many LEDs: never light this hub
    private readonly object _lightingLock = new();
    private LightingRenderer? _lightingRenderer;
    private byte[]? _lightingFrame;
    private LightingPacketBuffer? _lightingPackets; // pre-allocated packets: no allocations per frame
    private Timer? _lightingTimer;
    private readonly LightingFrameStats _lightingStats = new();
    private int[] _lightingHiddenLedOffsets = Array.Empty<int>(); // AIO LEDs 16-19 under the LCD cap
    private readonly bool _restoreHardwareModeOnDisconnect;
    private readonly bool _lightPumpLedsUnderLcd;
    private readonly RgbColor? _pumpLedsUnderLcdColor;
    private readonly System.Diagnostics.Stopwatch _lightingClock = System.Diagnostics.Stopwatch.StartNew();
    private bool _lightingEnabled;
    private bool _lightingEndpointOpen;
    private bool _lightingWritePending;
    private long _lightingLastWriteTicks;
    private int _lightingConsecutiveFailures;
    private long _lightingRetryAtMs;
    private long _lightingFirstFailureMs;
    private bool _isOpen;

    public ICueLinkHubDevice(IHidDeviceProxy device, IDeviceGuardManager guardManager, ICueLinkHubDeviceOptions options, ILogger logger)
        : base(logger)
    {
        _device = device;
        _guardManager = guardManager;

        var deviceInfo = device.GetDeviceInfo();
        Name = $"{deviceInfo.ProductName} ({deviceInfo.SerialNumber})";
        UniqueId = deviceInfo.DevicePath;

        _pumpPowerMinimum = (byte)Utils.Clamp(options.MinimumPumpPower ?? ICueLinkHubDeviceOptions.MinimumPumpPowerDefault, PERCENT_MIN, PERCENT_MAX);
        _lightingSettings = options.Lighting
            ?? (options.LightingColor is { } color ? LightingSettings.Solid(color, options.LightingBrightness ?? 100) : null);
        _lightingEnabled = _lightingSettings is not null;
        _restoreHardwareModeOnDisconnect = options.RestoreHardwareModeOnDisconnect ?? false;
        _lightPumpLedsUnderLcd = options.LightPumpLedsUnderLcd ?? false;
        _pumpLedsUnderLcdColor = options.PumpLedsUnderLcdColor;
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
            _ = SendCommand(Commands.EnterSoftwareMode);
            _isChangingDeviceMode = false;
            _needsDeviceModeChange = false;
        }

        // after a mode change the hub drops software state: reopen the color endpoint and resend
        _lightingEndpointOpen = false;
        _lightingWritePending = true;

        return true;
    }

    private void Initialize()
    {
        var fw = GetFirmwareVersion();

        if (CanLogDebug)
        {
            LogDebug($"FW: {fw}");
        }

        // firmware v2.5 or above should have proper support for 24 devices using two endpoint reads instead of one
        var fwParts = fw.Split('.').Select(x => Convert.ToInt32(x)).ToArray();
        _supportsAdditionalSubDevices = (fwParts[0] == 2 && fwParts[1] >= 5) || fwParts[0] >= 3;

        if (CanLogDebug)
        {
            LogDebug($"FW supports additional subdevices: {_supportsAdditionalSubDevices}");
        }

        TryChangeDeviceMode();
        RefreshImpl(initialize: true);
    }

    public override void Disconnect()
    {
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

        return LinkHubDataReader.GetFirmwareVersion(response);
    }

    public override void Refresh(CancellationToken cancellationToken = default) => RefreshImpl(initialize: false);

    private void RefreshImpl(bool initialize = false)
    {
        if (initialize)
        {
            var subDevicesResponses = GetSubDevicesResponses();
            InitializeChannels(subDevicesResponses[0]!, subDevicesResponses[1]);
            InitializeSpeedChannels();
        }

        if (_needsDeviceModeChange)
        {
            TryChangeDeviceMode();
        }

        WriteRequestedSpeeds();

        if (_lightingTimer is null)
        {
            TryWriteLighting(); // static lighting: resend from the refresh loop; animated: the timer does it
        }

        var speedsResponse = ReadFromEndpoint(Endpoints.GetSpeeds, DataTypes.Speeds);
        RefreshSpeeds(speedsResponse);

        var temperaturesResponse = ReadFromEndpoint(Endpoints.GetTemperatures, DataTypes.Temperatures);
        RefreshTemperatures(temperaturesResponse);

        if (CanLogDebug)
        {
            LogDebug(GetStateStringRepresentation());
        }
    }

    private EndpointResponse?[] GetSubDevicesResponses()
    {
        if (!_supportsAdditionalSubDevices)
        {
            return [
                ReadFromEndpoint(Endpoints.GetSubDevices, DataTypes.SubDevices),
                null,
            ];
        }

        byte[] res1, res2;

        using (_guardManager.AwaitExclusiveAccess())
        {
            SendCommand(Commands.CloseEndpoint, Endpoints.GetSubDevices);
            SendCommand(Commands.OpenEndpoint, Endpoints.GetSubDevices);
            res1 = SendCommand(Commands.Read, waitForDataType: DataTypes.SubDevices);
            res2 = SendCommand(Commands.Read);
            SendCommand(Commands.CloseEndpoint, Endpoints.GetSubDevices);
        }

        return [
            new EndpointResponse(res1, DataTypes.SubDevices),
            new EndpointResponse(res2, DataTypes.Continuation),
        ];
    }

    private void InitializeChannels(EndpointResponse subDevicesResponse, EndpointResponse? subDevicesContinuationResponse)
    {
        _channels.Clear();

        var subDevices = LinkHubDataReader.GetDevices(subDevicesResponse.Payload, subDevicesContinuationResponse?.Payload ?? []);

        foreach (var subDevice in subDevices)
        {
            var knownDevice = KnownLinkDevices.Find((LinkDeviceModel)subDevice.Model, subDevice.Variant);
            if (knownDevice is null)
            {
                LogWarning($"Unsupported iCUE LINK device (model={subDevice.Model}, variant={subDevice.Variant}, channel={subDevice.Channel}, id={subDevice.Id})");
                continue;
            }

            _channels[subDevice.Channel] = (subDevice, knownDevice);
        }

        InitializeLighting(subDevices);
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
            _lightingConsecutiveFailures = 0;
            _lightingEnabled = !_lightingLayoutInvalid;

            if (!_isOpen || !_lightingEnabled || _lightingSubDevices is null)
            {
                return; // applied on next connect
            }

            if (_lightingZones is null)
            {
                BuildLightingZones(_lightingSubDevices);
            }

            BuildLightingRenderer(writeNow: true);
        }
    }

    private void InitializeLighting(IReadOnlyCollection<LinkHubConnectedDevice> subDevices)
    {
        StopLightingTimer();
        _lightingSubDevices = subDevices;
        _lightingZones = null;
        _lightingRenderer = null;
        _lightingPackets = null;

        if (!_lightingEnabled || _lightingSettings is null)
        {
            return;
        }

        BuildLightingZones(subDevices);
        BuildLightingRenderer();
    }

    private void BuildLightingZones(IReadOnlyCollection<LinkHubConnectedDevice> subDevices)
    {
        _lightingZones = null;

        var hasLcd = subDevices.Any(x => x.Model == LINK_MODEL_LCD_CAP || x.Model == LINK_MODEL_XD5_LCD);
        var zones = new List<LightingZone>();
        var hiddenLeds = new List<int>();
        var ledOffset = 0;

        foreach (var subDevice in subDevices.OrderBy(x => x.Channel))
        {
            if (subDevice.Model == LINK_MODEL_LCD_CAP || subDevice.Model == LINK_MODEL_XD5_LCD)
            {
                continue;
            }

            var knownDevice = KnownLinkDevices.Find((LinkDeviceModel)subDevice.Model, subDevice.Variant);
            if (knownDevice?.LedCount is not int ledCount)
            {
                // an unknown LED count would shift every LED after it: don't guess
                _lightingEnabled = false;
                _lightingLayoutInvalid = true;
                LogWarning($"Lighting disabled for this hub: LED count unknown for device on channel {subDevice.Channel} (model={subDevice.Model}, variant={subDevice.Variant}). Fan control is not affected.");
                return;
            }

            if (ledCount == 0)
            {
                continue;
            }

            if (knownDevice.IsAio)
            {
                // AIO: pump LEDs, then (with an LCD cap) the cap's 24-LED ring, per OpenLinkHub
                zones.Add(new LightingZone($"link.ch{subDevice.Channel}.pump", ledCount));
                if (hasLcd)
                {
                    for (var led = LinkHubDataWriter.AioLcdMaskedLedStart; led < LinkHubDataWriter.AioLcdMaskedLedStart + LinkHubDataWriter.AioLcdMaskedLedCount && led < ledCount; led++)
                    {
                        hiddenLeds.Add(ledOffset + led);
                    }

                    zones.Add(new LightingZone($"link.ch{subDevice.Channel}.lcd", AIO_LCD_RING_LED_COUNT));
                    ledCount += AIO_LCD_RING_LED_COUNT;
                }
            }
            else
            {
                zones.Add(new LightingZone($"link.ch{subDevice.Channel}", ledCount));
            }

            ledOffset += ledCount;
        }

        if (ledOffset > LIGHTING_MAX_TOTAL_LEDS)
        {
            _lightingEnabled = false;
            _lightingLayoutInvalid = true;
            LogWarning($"Lighting disabled for this hub: {ledOffset} LEDs exceeds the safe limit ({LIGHTING_MAX_TOTAL_LEDS}).");
            return;
        }

        _lightingHiddenLedOffsets = hiddenLeds.Select(x => x * 3).ToArray();
        _lightingZones = zones;
    }

    private void BuildLightingRenderer(bool writeNow = false)
    {
        _lightingRenderer = null;
        _lightingPackets = null;

        if (!_lightingEnabled || _lightingSettings is null || _lightingZones is null)
        {
            return;
        }

        var renderer = new LightingRenderer(_lightingSettings, _lightingZones);
        if (renderer.FrameLength == 0)
        {
            LogInfo("Lighting: no RGB devices on this hub.");
            return;
        }

        _lightingFrame = new byte[renderer.FrameLength];
        _lightingPackets = new LightingPacketBuffer(DataTypes.LightingColor, renderer.FrameLength, PACKET_SIZE_OUT - COMMAND_PACKET_HEADER_LENGTH);
        _lightingRenderer = renderer;
        _lightingWritePending = true;

        var hiddenNote = _lightingHiddenLedOffsets.Length == 0 ? string.Empty
            : !_lightPumpLedsUnderLcd ? ", pump LEDs under the LCD off"
            : _pumpLedsUnderLcdColor is { } c ? $", pump LEDs under the LCD {c.R},{c.G},{c.B}" : string.Empty;
        LogInfo($"Lighting zones: {string.Join("; ", renderer.DescribeZones())}{hiddenNote}. Frame {renderer.FrameLength} bytes, {_lightingPackets.Chunks.Count} packets{(renderer.IsAnimated ? $", animated at {1000 / renderer.FrameIntervalMs} fps" : string.Empty)}.");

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

    private void ApplyHiddenLeds(byte[] frame)
    {
        if (_lightPumpLedsUnderLcd && _pumpLedsUnderLcdColor is null)
        {
            return; // rendered like the rest
        }

        var color = _lightPumpLedsUnderLcd ? _pumpLedsUnderLcdColor! : null;
        var brightness = _lightingSettings?.Brightness ?? 100;

        foreach (var o in _lightingHiddenLedOffsets)
        {
            frame[o] = color is null ? (byte)0 : (byte)((color.R * brightness + 50) / 100);
            frame[o + 1] = color is null ? (byte)0 : (byte)((color.G * brightness + 50) / 100);
            frame[o + 2] = color is null ? (byte)0 : (byte)((color.B * brightness + 50) / 100);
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
        if (!_lightingEnabled || _lightingRenderer is null || _lightingFrame is null || _lightingPackets is null)
        {
            return;
        }

        if (_lightingClock.ElapsedMilliseconds < _lightingRetryAtMs)
        {
            return; // backing off after an error
        }

        _lightingRenderer.Render(LightingClock.Seconds, _lightingFrame);
        ApplyHiddenLeds(_lightingFrame);
        var changed = _lightingPackets.Update(_lightingFrame);

        var now = _lightingClock.ElapsedMilliseconds;
        if (!changed && !_lightingWritePending && now - _lightingLastWriteTicks < LIGHTING_RESEND_INTERVAL_MS)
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

    public override void SetChannelPower(int channel, int percent)
    {
        var clampMin = PERCENT_MIN;
        if (_channels[channel].KnownDevice.IsPump)
        {
            clampMin = _pumpPowerMinimum;
        }

        _requestedChannelPower[channel] = (byte)Utils.Clamp(percent, clampMin, PERCENT_MAX);
    }

    public override void ResetChannel(int channel)
    {
        var value = DEFAULT_SPEED_CHANNEL_POWER;
        if (_channels[channel].KnownDevice.IsPump)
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

    private void RefreshSpeeds(EndpointResponse speedsResponse)
    {
        var sensors = GetSpeedSensors(speedsResponse);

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

    private void InitializeSpeedChannels()
    {
        foreach (var i in _channels.Keys)
        {
            ResetChannel(i);
        }
    }

    private IReadOnlyCollection<SpeedSensor> GetSpeedSensors(EndpointResponse speedsResponse)
    {
        var sensors = new List<SpeedSensor>();
        var parsedSensors = LinkHubDataReader.GetSpeedSensors(speedsResponse.Payload);

        foreach (var sensor in parsedSensors)
        {
            if (!_channels.TryGetValue(sensor.Channel, out var channel))
            {
                continue;
            }

            if (sensor.Status == LinkHubSpeedSensorStatus.Available)
            {
                sensors.Add(new SpeedSensor($"{sensor.Channel}: {channel.KnownDevice.Name}", sensor.Channel, sensor.Rpm, supportsControl: true));
            }
        }

        return sensors;
    }

    private IReadOnlyCollection<TemperatureSensor> GetTemperatureSensors(EndpointResponse temperaturesResponse)
    {
        var sensors = new List<TemperatureSensor>();
        var parsedSensors = LinkHubDataReader.GetTemperatureSensors(temperaturesResponse.Payload);

        foreach (var sensor in parsedSensors)
        {
            if (!_channels.TryGetValue(sensor.Channel, out var channel))
            {
                continue;
            }

            if (sensor.Status == LinkHubTemperatureSensorStatus.Available)
            {
                sensors.Add(new TemperatureSensor($"{sensor.Channel}: {channel.KnownDevice.Name}", sensor.Channel, sensor.TempCelsius));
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

        var channelSpeeds = new Dictionary<int, byte>(_channels.Count);
        foreach (var channel in _channels.Keys)
        {
            channelSpeeds[channel] = _requestedChannelPower[channel];
        }

        var data = LinkHubDataWriter.CreateSoftwareSpeedFixedPercentData(channelSpeeds);

        WriteToEndpoint(Endpoints.SoftwareSpeedFixedPercent, DataTypes.SoftwareSpeedFixedPercent, data);
    }

    private byte[] SendCommand(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default, ReadOnlySpan<byte> waitForDataType = default)
    {
        var writeBuf = LinkHubDataWriter.CreateCommandPacket(PACKET_SIZE_OUT, command, data);
        var readBuf = new byte[PACKET_SIZE];

        Write(writeBuf);
        Read(readBuf);

        var (isError, errorCode) = GetResponseError(readBuf);

        if (isError)
        {
            if (errorCode == ResponseStatuses.IncorrectModeError)
            {
                _needsDeviceModeChange = true;
            }

            throw CreateCommandException("Command error: An error code was returned after sending the command.", command, data, waitForDataType, errorCode, writeBuf, readBuf);
        }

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

    private static CorsairLinkDeviceException CreateCommandException(
        string message,
        ReadOnlySpan<byte> command,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> waitForDataType = default,
        byte errorCode = default,
        ReadOnlySpan<byte> writeBuffer = default,
        ReadOnlySpan<byte> readBuffer = default)
    {
        var exception = new CorsairLinkDeviceException(message);
        exception.Data[nameof(command)] = command.ToHexString();
        exception.Data[nameof(data)] = data.ToHexString();
        if (!waitForDataType.IsEmpty)
        {
            exception.Data[nameof(waitForDataType)] = waitForDataType.ToHexString();
        }
        if (errorCode > 0)
        {
            exception.Data[nameof(errorCode)] = errorCode.ToHexString();
        }
        if (!writeBuffer.IsEmpty)
        {
            exception.Data[nameof(writeBuffer)] = writeBuffer.ToHexString();
        }
        if (!readBuffer.IsEmpty)
        {
            exception.Data[nameof(readBuffer)] = readBuffer.ToHexString();
        }
        return exception;
    }

    private (bool IsError, byte ErrorCode) GetResponseError(ReadOnlySpan<byte> responseBuffer)
    {
        var errorByte = responseBuffer[4];
        return (errorByte != ResponseStatuses.Ok, errorByte);
    }

    private bool DoesResponseDataTypeMatchExpected(ReadOnlySpan<byte> responseBuffer, ReadOnlySpan<byte> expectedDataType)
    {
        var resDataType = responseBuffer.Slice(5, 2);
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
        var writeBuf = LinkHubDataWriter.CreateWriteData(dataType, data);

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

        public ReadOnlySpan<byte> GetData() => Payload.AsSpan().Slice(4 + DataType.Length);
    }
}
