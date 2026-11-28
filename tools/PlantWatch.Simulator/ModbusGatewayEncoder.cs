using System.Buffers.Binary;

namespace PlantWatch.Simulator;

/// <summary>
/// Encodes a sample the way a Modbus-to-MQTT gateway would forward it: the raw "read holding
/// registers" (0x03) response PDU, published on <c>plantwatch/{code}/modbus</c>.
/// </summary>
/// <remarks>
/// Like <see cref="TelemetrySample"/>, the register map is duplicated from the server on
/// purpose (ADR 0004, ADR 0006): a gateway does not share types with the server.
/// Layout: <c>[unitId][0x03][byteCount][HR0..HR4 big-endian]</c> where HR0-HR1 are the Unix
/// timestamp (high word first), HR2 pieces, HR3 rejects, HR4 status (bit 0 = running).
/// </remarks>
public static class ModbusGatewayEncoder
{
    private const int RegisterCount = 5;

    /// <summary>Encodes <paramref name="sample"/> as a read-holding-registers response from <paramref name="unitId"/>.</summary>
    public static byte[] Encode(TelemetrySample sample, byte unitId)
    {
        uint epoch = (uint)sample.Timestamp.ToUnixTimeSeconds();
        ushort[] registers =
        [
            (ushort)(epoch >> 16),
            (ushort)(epoch & 0xFFFF),
            (ushort)Math.Clamp(sample.PiecesProduced, 0, ushort.MaxValue),
            (ushort)Math.Clamp(sample.RejectedPieces, 0, ushort.MaxValue),
            (ushort)(sample.IsRunning ? 0x0001 : 0x0000)
        ];

        byte[] frame = new byte[3 + (RegisterCount * 2)];
        frame[0] = unitId;
        frame[1] = 0x03;
        frame[2] = RegisterCount * 2;

        for (int i = 0; i < RegisterCount; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3 + (i * 2), 2), registers[i]);
        }

        return frame;
    }
}
