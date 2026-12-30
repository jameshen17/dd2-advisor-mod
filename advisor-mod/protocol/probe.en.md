# Local message protocol

[简体中文](probe.md)

## Advice messages

The [schema](v1.schema.json) describes v1 messages. A single UTF-8 JSON object is written atomically to a file, or appears on one line in a development replay. Message types are context, pending, advice, blocked and revoke. The implementation rejects duplicate keys, non-finite numbers, oversized data and invalid types.

## Freshness

The session, current state and selection epoch guard against stale advice. Preliminary results cannot trigger an action. The panel shows a calculation in progress until a final recommendation for the current turn supplies the move and target. Execution requires a fresh check of the combat state and selected action. [Synthetic protocol checks](../../tests/advisor/fixtures/protocol.jsonl) cover successful and rejected messages.
