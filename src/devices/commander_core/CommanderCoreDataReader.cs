using System.Buffers.Binary;

namespace CorsairLink.Devices.CommanderCore;

public static class CommanderCoreDataReader
{
    /// <summary>
    /// Parses the LED count endpoint (0x20) response (payload = read buffer without report id).
    /// Layout (per OpenRGB): [3..4] data type, [5] channel count, then 4 bytes per channel:
    /// [status u16 LE][led count u16 LE]. Channel 0 is the pump/AIO header, 1..6 the RGB ports.
    /// </summary>
    public static IReadOnlyList<(ushort Status, ushort LedCount)> GetLedCounts(ReadOnlySpan<byte> packet)
    {
        var count = packet[5];
        var result = new List<(ushort, ushort)>(count);

        for (var i = 0; i < count; i++)
        {
            var offset = 6 + i * 4;
            if (offset + 4 > packet.Length)
            {
                break;
            }

            result.Add((BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(offset, 2)), BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(offset + 2, 2))));
        }

        return result;
    }

    public static string GetFirmwareVersion(ReadOnlySpan<byte> packet)
    {
        var v1 = (int)packet[3];
        var v2 = (int)packet[4];
        var v3 = BinaryPrimitives.ReadInt16LittleEndian(packet.Slice(5, 2));

        return $"{v1}.{v2}.{v3}";
    }

    public static byte GetSpeedSensorCount(ReadOnlySpan<byte> packet)
    {
        return packet[5];
    }

    public static IReadOnlyCollection<CommanderCoreSpeedSensor> GetSpeedSensors(ReadOnlySpan<byte> connectedSpeedsPacket, ReadOnlySpan<byte> speedsPacket)
    {
        var count = GetSpeedSensorCount(connectedSpeedsPacket);
        var connectedData = connectedSpeedsPacket.Slice(6);
        var sensorData = speedsPacket.Slice(6);
        var sensors = new List<CommanderCoreSpeedSensor>(count);

        for (int i = 0, s = 0; i < count; i++, s += 2)
        {
            var currentSensor = sensorData.Slice(s, 2);
            var status = (CommanderCoreSpeedSensorStatus)connectedData[i];
            int? rpm = status.IsConnected()
                ? BinaryPrimitives.ReadInt16LittleEndian(currentSensor)
                : null;

            sensors.Add(new CommanderCoreSpeedSensor(i, status, rpm));
        }

        return sensors;
    }

    public static IReadOnlyCollection<CommanderCoreTemperatureSensor> GetTemperatureSensors(ReadOnlySpan<byte> packet)
    {
        var count = packet[5];
        var sensorData = packet.Slice(6);
        var sensors = new List<CommanderCoreTemperatureSensor>(count);

        for (int i = 0, s = 0; i < count; i++, s += 3)
        {
            var currentSensor = sensorData.Slice(s, 3);
            var status = (CommanderCoreTemperatureSensorStatus)currentSensor[0];
            float? tempCelsius = status.IsConnected()
                ? BinaryPrimitives.ReadInt16LittleEndian(currentSensor.Slice(1, 2)) / 10f
                : null;

            sensors.Add(new CommanderCoreTemperatureSensor(i, status, tempCelsius));
        }

        return sensors;
    }
}
