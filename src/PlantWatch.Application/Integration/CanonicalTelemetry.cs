namespace PlantWatch.Application.Integration;

/// <summary>
/// The canonical data model for one telemetry sample, whatever protocol it arrived over.
/// </summary>
/// <remarks>
/// Every protocol adapter translates into this type, and nothing downstream of the translators
/// depends on which protocol a sample came from — <see cref="SourceProtocol"/> is carried for
/// diagnostics and for routing rules only. Adding a protocol is therefore one adapter and one
/// translator, not N changes across ingestion, persistence and broadcasting. See ADR 0006.
/// Values are already normalised by the translator: UTC timestamp, non-negative counters,
/// rejects never exceeding pieces produced.
/// </remarks>
/// <param name="MachineCode">Shop-floor machine code; empty when the source did not provide one.</param>
/// <param name="Timestamp">Sample instant, UTC.</param>
/// <param name="PiecesProduced">Pieces produced since the previous sample.</param>
/// <param name="RejectedPieces">Rejected pieces within <paramref name="PiecesProduced"/>.</param>
/// <param name="IsRunning">Whether the machine was producing during the sampled interval.</param>
/// <param name="SourceProtocol">Protocol name of the adapter that produced this sample.</param>
public sealed record CanonicalTelemetry(
    string MachineCode,
    DateTimeOffset Timestamp,
    int PiecesProduced,
    int RejectedPieces,
    bool IsRunning,
    string SourceProtocol);
