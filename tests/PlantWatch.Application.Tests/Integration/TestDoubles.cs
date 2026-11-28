using System.Buffers.Binary;
using System.Text;
using PlantWatch.Application.Abstractions;
using PlantWatch.Application.Dtos;
using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Routing;
using PlantWatch.Domain.Machines;

namespace PlantWatch.Application.Tests.Integration;

// In-memory doubles: the pipeline is tested without a broker, a database or SignalR.

internal sealed class InMemoryDeadLetterChannel : IDeadLetterChannel
{
    public List<DeadLetter> Letters { get; } = [];

    public Task PublishAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        Letters.Add(deadLetter);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingHandler : ITelemetryHandler
{
    public List<RoutedMessage> Received { get; } = [];

    public Task HandleAsync(RoutedMessage message, CancellationToken cancellationToken = default)
    {
        Received.Add(message);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryMachineRepository : IMachineRepository
{
    public List<Machine> Machines { get; } = [];

    public int SaveCount { get; private set; }

    public Task<IReadOnlyList<Machine>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Machine>>(Machines);

    public Task<Machine?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        Task.FromResult(Machines.FirstOrDefault(m => m.Code == code));

    public Task AddAsync(Machine machine, CancellationToken cancellationToken = default)
    {
        Machines.Add(machine);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveCount++;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryReadingRepository : IReadingRepository
{
    public List<SensorReading> Readings { get; } = [];

    public Task AddAsync(SensorReading reading, CancellationToken cancellationToken = default)
    {
        Readings.Add(reading);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SensorReading>> GetForPeriodAsync(
        Guid machineId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SensorReading>>(
            Readings.Where(r => r.MachineId == machineId && r.Timestamp >= from && r.Timestamp < to).ToList());

    public Task<IReadOnlyList<SensorReading>> GetLatestAsync(
        Guid machineId, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SensorReading>>(
            Readings.Where(r => r.MachineId == machineId).OrderByDescending(r => r.Timestamp).Take(take).ToList());

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class RecordingBroadcaster : ITelemetryBroadcaster
{
    public List<ReadingDto> Broadcasts { get; } = [];

    public Task BroadcastReadingAsync(ReadingDto reading, CancellationToken cancellationToken = default)
    {
        Broadcasts.Add(reading);
        return Task.CompletedTask;
    }
}

internal static class Messages
{
    public static readonly DateTimeOffset ReceivedAt = new(2026, 11, 27, 3, 0, 0, TimeSpan.Zero);

    public static InboundMessage Json(string topic, string json) =>
        new(topic, Encoding.UTF8.GetBytes(json), ReceivedAt);

    public static InboundMessage Raw(string topic, byte[] payload) => new(topic, payload, ReceivedAt);

    /// <summary>Builds a read-holding-registers response PDU: [unit][0x03][byteCount][registers BE].</summary>
    public static byte[] ModbusFrame(byte unitId, params ushort[] registers)
    {
        byte[] frame = new byte[3 + (registers.Length * 2)];
        frame[0] = unitId;
        frame[1] = 0x03;
        frame[2] = (byte)(registers.Length * 2);

        for (int i = 0; i < registers.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3 + (i * 2), 2), registers[i]);
        }

        return frame;
    }

    /// <summary>Registers for one sample, following ModbusRegisterMap.</summary>
    public static ushort[] Sample(uint epochSeconds, ushort pieces, ushort rejects, bool running) =>
    [
        (ushort)(epochSeconds >> 16),
        (ushort)(epochSeconds & 0xFFFF),
        pieces,
        rejects,
        (ushort)(running ? 0x0001 : 0x0000)
    ];
}
