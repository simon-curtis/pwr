# WI-10: Implement PowerShell remoting

## Outcome

PWR supports secure temporary and persistent remote sessions, remote command
fan-out, stream multiplexing, object serialization, cancellation, and lifecycle
commands behind transport/authentication abstractions.

## Protocol boundaries

- Separate the host-facing remoting API from transport, authentication,
  framing, serialization, endpoint policy, and remote runspace management.
- Define a versioned capability handshake: protocol version, PWR/PowerShell
  version, language features, stream types, serializer limits, compression,
  reconnect support, and platform identity.
- Use authenticated encryption provided by maintained platform libraries or the
  selected secure transport. Never invent cryptography or transmit credentials
  in protocol payloads/logs.
- Start with a testable loopback/in-process transport, then a production SSH
  transport. Treat WSMan as a separate Windows adapter only if a maintained
  supported API can meet the contract.
- Define endpoint configuration and policy: allowed language mode, commands,
  modules, providers, filesystem roots, quotas, concurrency, idle timeout, and
  audit hooks.

## Session and invocation behavior

- Implement `New/Get/Remove/Enter/Exit-PSSession` and `Invoke-Command` remote
  parameter sets through the command ledger.
- Support temporary sessions and pooled persistent sessions, multi-target
  fan-out, throttle limits, input distribution, per-target origin metadata, and
  deterministic aggregate ordering rules.
- Multiplex success, error, warning, verbose, debug, information, progress, and
  host-request frames without head-of-line deadlock.
- Forward cancellation/stop and acknowledge terminal state. A lost transport
  moves the session/job to a precise Broken/Disconnected state.
- Implement disconnect/reconnect only after durable server-side ownership,
  identity, expiration, and replay offsets exist.

## Serialization

- Create a versioned, allowlisted object graph format with depth, collection,
  string, byte, property, and total-message limits.
- Preserve primitive types and safe well-known types; other objects become
  descriptive property bags carrying source type names, not executable CLR types.
- Detect cycles and repeated references deterministically.
- Preserve error records, invocation metadata, progress records, and stream
  origin. Never deserialize arbitrary type names into constructors.

## Required tests

- Loopback protocol conformance, fragmentation/coalescing, invalid frames,
  version mismatch, quota violations, and abrupt disconnect.
- Single/multiple target invocation, throttle enforcement, input, every stream,
  remote errors, exit codes, cancellation, timeout, and jobs.
- Serializer golden fixtures, cycles, hostile sizes/depths/type names, Unicode,
  version evolution, and cross-platform paths.
- Authentication success/failure/expiry without secret exposure in logs/errors.
- Session cleanup on client exit, server shutdown, network loss, and reconnect.
- End-to-end SSH tests in isolated CI where credentials/host keys are ephemeral.

## Exit criteria

- No transport or serializer bypasses endpoint policy or resource quotas.
- Remote sessions reuse the WI-09 runspace model and WI-02 bounded streams.
- Unsupported transports/authentication methods are explicit ledger/platform
  statuses, not silent fallbacks.

## Primary reference

- [about_Remote](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_remote?view=powershell-7.6)
