using System.Buffers.Binary;

namespace PlantWatch.Application.Integration.Adapters;

/// <summary>
/// A decoded Modbus "read holding registers" (function 0x03) response.
/// </summary>
/// <param name="UnitId">Modbus unit (slave) identifier of the device that answered.</param>
/// <param name="FunctionCode">Function code of the response; 0x03 for a normal read.</param>
/// <param name="Registers">Holding register values, in address order starting at 0.</param>
public sealed record ModbusRegisterFrame(byte UnitId, byte FunctionCode, IReadOnlyList<ushort> Registers);

/// <summary>
/// Register map of a PlantWatch-compatible machine controller, as a gateway reads it.
/// </summary>
/// <remarks>
/// Holding registers are 16-bit big-endian words. The map is deliberately small and fixed for
/// the simulated adapter; a real deployment would load it per device model. See ADR 0006.
/// </remarks>
public static class ModbusRegisterMap
{
    /// <summary>High word of the sample instant, Unix epoch seconds (uint32). 0 in both words means "no clock".</summary>
    public const int TimestampHigh = 0;

    /// <summary>Low word of the sample instant.</summary>
    public const int TimestampLow = 1;

    /// <summary>Pieces produced since the previous read (uint16).</summary>
    public const int PiecesProduced = 2;

    /// <summary>Rejected pieces within <see cref="PiecesProduced"/> (uint16).</summary>
    public const int RejectedPieces = 3;

    /// <summary>Status word. Bit 0 = running.</summary>
    public const int Status = 4;

    /// <summary>Status bit set while the machine is producing.</summary>
    public const ushort StatusRunningBit = 0x0001;

    /// <summary>Number of registers a frame must contain to be translated.</summary>
    public const int RequiredRegisterCount = 5;
}

/// <summary>
/// Adapter for a simulated Modbus gateway that forwards raw "read holding registers" responses
/// on <c>plantwatch/{machineCode}/modbus</c>.
/// </summary>
/// <remarks>
/// <para>
/// Payload layout, which is the Modbus RTU response PDU without the CRC (the transport already
/// guarantees integrity): <c>[unitId][functionCode][byteCount][registers…]</c>, registers
/// big-endian. An exception response — function code with the high bit set followed by one
/// exception code byte — is decoded and dead-lettered with the Modbus exception name, because
/// that is the first thing a commissioning engineer will want to see.
/// </para>
/// <para>
/// No real Modbus TCP/RTU stack is involved: this proves the adapter seam with a second,
/// binary, register-oriented protocol that looks nothing like the JSON one.
/// </para>
/// </remarks>
public sealed class ModbusRegisterAdapter : IProtocolAdapter
{
    /// <summary>Protocol name reported on canonical messages.</summary>
    public const string ProtocolName = "modbus-registers";

    /// <summary>Topic channel suffix this adapter listens on.</summary>
    public const string Channel = "modbus";

    /// <summary>Function code for "read holding registers".</summary>
    public const byte ReadHoldingRegisters = 0x03;

    private const byte ExceptionFlag = 0x80;

    private readonly IMessageTranslator<ModbusRegisterFrame> _translator;

    /// <summary>Creates the adapter.</summary>
    public ModbusRegisterAdapter(IMessageTranslator<ModbusRegisterFrame> translator) => _translator = translator;

    /// <inheritdoc />
    public string Protocol => ProtocolName;

    /// <inheritdoc />
    public bool CanHandle(InboundMessage message) => TopicAddress.IsChannel(message.Address, Channel);

    /// <inheritdoc />
    public AdapterResult Adapt(InboundMessage message)
    {
        if (!TryDecode(message.Payload.Span, out ModbusRegisterFrame? frame, out string? error))
        {
            return AdapterResult.Failure(error!);
        }

        if (frame!.Registers.Count < ModbusRegisterMap.RequiredRegisterCount)
        {
            return AdapterResult.Failure(
                $"Frame from unit {frame.UnitId} has {frame.Registers.Count} registers; the register map needs {ModbusRegisterMap.RequiredRegisterCount}.");
        }

        string? topicCode = TopicAddress.TryParse(message.Address, out string code, out _) ? code : null;
        return AdapterResult.Success(_translator.Translate(frame, topicCode, message.ReceivedAt));
    }

    /// <summary>
    /// Decodes a read-holding-registers response PDU. Returns false with a reason for anything
    /// that is not a well-formed 0x03 response.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> payload, out ModbusRegisterFrame? frame, out string? error)
    {
        frame = null;
        error = null;

        if (payload.Length < 2)
        {
            error = $"Frame too short ({payload.Length} bytes).";
            return false;
        }

        byte unitId = payload[0];
        byte functionCode = payload[1];

        if ((functionCode & ExceptionFlag) != 0)
        {
            byte exceptionCode = payload.Length >= 3 ? payload[2] : (byte)0;
            error = $"Unit {unitId} returned Modbus exception 0x{exceptionCode:X2} ({DescribeException(exceptionCode)}) for function 0x{functionCode & ~ExceptionFlag:X2}.";
            return false;
        }

        if (functionCode != ReadHoldingRegisters)
        {
            error = $"Unsupported function code 0x{functionCode:X2}; expected 0x{ReadHoldingRegisters:X2}.";
            return false;
        }

        if (payload.Length < 3)
        {
            error = "Frame has no byte count.";
            return false;
        }

        int byteCount = payload[2];

        if (byteCount % 2 != 0)
        {
            error = $"Byte count {byteCount} is odd; registers are 16-bit.";
            return false;
        }

        if (payload.Length - 3 != byteCount)
        {
            error = $"Byte count says {byteCount} bytes but the frame carries {payload.Length - 3}.";
            return false;
        }

        ushort[] registers = new ushort[byteCount / 2];

        for (int i = 0; i < registers.Length; i++)
        {
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3 + (i * 2), 2));
        }

        frame = new ModbusRegisterFrame(unitId, functionCode, registers);
        return true;
    }

    private static string DescribeException(byte code) => code switch
    {
        0x01 => "illegal function",
        0x02 => "illegal data address",
        0x03 => "illegal data value",
        0x04 => "server device failure",
        0x06 => "server device busy",
        0x0B => "gateway target device failed to respond",
        _ => "unknown exception"
    };
}

/// <summary>
/// Translates a Modbus register frame into the canonical model using <see cref="ModbusRegisterMap"/>.
/// </summary>
public sealed class ModbusFrameTranslator : IMessageTranslator<ModbusRegisterFrame>
{
    /// <inheritdoc />
    public CanonicalTelemetry Translate(ModbusRegisterFrame source, string? addressMachineCode, DateTimeOffset receivedAt)
    {
        IReadOnlyList<ushort> r = source.Registers;

        uint epochSeconds = ((uint)r[ModbusRegisterMap.TimestampHigh] << 16) | r[ModbusRegisterMap.TimestampLow];

        // Many small controllers have no real-time clock. A zero timestamp means "use the time
        // the gateway delivered it", which is the same rule the JSON contract applies to a
        // missing timestamp.
        DateTimeOffset timestamp = epochSeconds == 0
            ? receivedAt.ToUniversalTime()
            : DateTimeOffset.FromUnixTimeSeconds(epochSeconds);

        int pieces = r[ModbusRegisterMap.PiecesProduced];

        return new CanonicalTelemetry(
            // Modbus frames carry a unit id, not a machine code: the identity comes from the
            // topic the gateway publishes on, exactly as for JSON (ADR 0004).
            MachineCode: addressMachineCode?.Trim() ?? string.Empty,
            Timestamp: timestamp,
            PiecesProduced: pieces,
            RejectedPieces: Math.Min(r[ModbusRegisterMap.RejectedPieces], pieces),
            IsRunning: (r[ModbusRegisterMap.Status] & ModbusRegisterMap.StatusRunningBit) != 0,
            SourceProtocol: ModbusRegisterAdapter.ProtocolName);
    }
}
