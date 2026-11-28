# 6. Integration patterns: protocol adapters, canonical model and content-based routing

- Status: accepted
- Date: 2026-11-27

## Context

In v1 one class, `MqttIngestionService`, did everything between the broker and the database:
held the MQTT connection, parsed the JSON contract from ADR 0004, picked the machine code from
the topic, clamped counters, auto-registered unknown machines, persisted the reading and pushed
it to SignalR. That was the right size for one protocol.

It stops being the right size the moment a second protocol appears, and on a real plant floor
one always does. The JSON contract assumes a device that can format JSON; most installed PLCs
and machine controllers speak register-oriented protocols instead — Modbus RTU/TCP above all,
OPC UA on newer equipment — and are read by a gateway that forwards what it reads. Adding that
to the existing class would mean a second parser, a second set of normalisation rules and a
growing `if` on the topic, all in the one component whose failure stops all ingestion.

The forces:

- **Each protocol has its own wire format and its own quirks** (byte order, register maps,
  exception responses, missing clocks) that should be isolated and testable on their own.
- **The rules after decoding are the same for every protocol**: the topic identifies the
  machine (ADR 0004), counters are clamped, a missing timestamp becomes the receipt time,
  unknown machines are auto-registered or refused. They must be written once.
- **Bad field data is normal, not exceptional.** It must never throw out of the receive loop,
  and it should not vanish into a log line nobody reads either.
- **No hardware and no broker in the tests.** The project's tests run in CI without Docker;
  this has to stay true.

## Decision

Adopt four patterns from *Enterprise Integration Patterns* (Hohpe & Woolf), all in the
Application layer so they depend on nothing but the BCL and logging abstractions:

```
transport (MQTT today)          Application/Integration                                    destinations
──────────────────────          ──────────────────────────────────────────────────────    ────────────
 broker delivery ─▶ InboundMessage ─▶ IProtocolAdapter ─▶ IMessageTranslator<T> ─▶ CanonicalTelemetry
                    (address,         (Channel Adapter:     (Message Translator)            │
                     raw bytes,        decode wire format)                                  ▼
                     receivedAt)                                          ContentBasedRouter ─▶ ingest (persist + broadcast)
                         │                    │                           (first match wins) ─▶ dead-letter channel
                         └─ no adapter ───────┴─ decode failed ─────────────────────────────▶ dead-letter channel
```

1. **Channel Adapter** — `IProtocolAdapter` claims messages by address and decodes the wire
   format. Two implementations:
   - `MqttJsonAdapter`: the ADR 0004 JSON contract on `plantwatch/{code}/telemetry`. Unchanged
     on the wire.
   - `ModbusRegisterAdapter`: a *simulated* Modbus gateway that forwards the raw "read holding
     registers" (0x03) response PDU — `[unitId][0x03][byteCount][registers, big-endian]`, the
     RTU frame without the CRC — on `plantwatch/{code}/modbus`. Modbus exception responses
     (function code with the high bit set) are decoded and reported by name. The register map
     is HR0–HR1 Unix timestamp (high word first, 0 = no device clock), HR2 pieces, HR3 rejects,
     HR4 status (bit 0 = running).
2. **Message Translator** — `IMessageTranslator<TSource>` maps each decoded protocol message to
   one **Canonical Data Model**, `CanonicalTelemetry`. Normalisation lives here: the topic's
   machine code is authoritative, timestamps become UTC, counters are clamped. Decoding and
   translation are separate types so the wire format and the meaning can be tested apart.
3. **Content-Based Router** — `ContentBasedRouter` evaluates an ordered table of named
   predicates over the canonical message; the first match wins and an explicit fallback catches
   everything else, so no message can be dropped by omission. The default table is deliberately
   small: messages with no machine identity go to the dead-letter channel, everything else to
   ingestion. Because rules see only the canonical model, a rule written once applies to every
   protocol.
4. **Dead Letter Channel** — `IDeadLetterChannel` receives every message the pipeline cannot
   process, with the stage (`adapter`, `routing`, `ingestion`) and a specific reason. The v1
   behaviour — a warning in the log — is the first implementation (`LoggingDeadLetterChannel`).

`MqttIngestionService` becomes a pure transport: it wraps each delivery in an `InboundMessage`
and calls `TelemetryPipeline`. The persist-and-broadcast logic moved, unchanged, into
`TelemetryIngestionHandler`, the router's fallback destination. The service now also subscribes
to `Mqtt:ModbusTopicFilter` (default `plantwatch/+/modbus`; empty disables it), and the
simulator publishes the machines listed in `MODBUS_MACHINES` as Modbus frames — `PACK-03` in
Compose — so both adapters run in the demo.

### Alternatives considered

- **A real Modbus TCP poller (NModbus) or an OPC UA client.** Rejected for this phase: it adds a
  network dependency the tests cannot run without, and a second long-running transport loop in
  the API host (see ADR 0002), to prove a seam that a simulated gateway proves equally well. The
  gateway shape is also realistic — many plants bridge Modbus to MQTT at the edge. A real poller
  is a new transport producing `InboundMessage`s; nothing behind it changes.
- **Separate MQTT subscriptions with one handler each.** Simpler, but couples protocol
  selection to the MQTT client and leaves no place for rules shared across protocols.
- **A recipient list (deliver to every matching route) instead of first-match.** More flexible,
  but makes "where did this message go?" a set rather than a single answer. First-match is
  easier to reason about and to log; a recipient list can be added as a destination later.
- **A message bus library (MassTransit, Wolverine).** These solve broker plumbing, retries and
  sagas — problems this system does not have yet — at the cost of a framework the reviewer must
  learn before reading the code.

## Consequences

- Adding a protocol is one adapter, one translator and two DI lines. Ingestion, persistence,
  broadcasting and routing rules do not change.
- The whole pipeline is unit-tested without a broker, a database or SignalR (in-memory doubles in
  `tests/PlantWatch.Application.Tests`), including an end-to-end check that a JSON sample and a
  Modbus sample with the same content persist identical readings, and contract tests that the
  simulator's frames decode to what it encoded.
- Rejected messages now carry a stage and a reason, and unknown machines with auto-registration
  off are dead-lettered rather than only logged. The dead-letter channel is still only a log; a
  persistent store or a `plantwatch/deadletter` topic with a replay tool is future work.
- The register map is fixed and the machine identity comes from the gateway's topic, not from
  the Modbus unit id. A real deployment needs per-device-model register maps and a unit-id →
  machine mapping; both fit behind the same translator interface.
- The application layer now references `Microsoft.Extensions.Logging.Abstractions`. It is an
  abstractions-only package and keeps error logging inside the use cases, which the engineering
  standard asks for.
- The router, pipeline and ingestion handler are scoped per message because the ingestion
  destination depends on scoped repositories. At current volumes (one message per machine every
  few seconds) the per-message allocation is irrelevant; if it ever is, the router can become a
  singleton that resolves its destinations from the scope.
