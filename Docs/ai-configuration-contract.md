# Sampan AI configuration contract v1

This module accepts only two fixed kinds: `soundProfile` and `djPlan`. AI output is data, never executable content. The importer rejects unknown fields, duplicate JSON properties, unknown kinds or schema versions, malformed JSON, and invalid field combinations before producing a preview.

## DTO and supported fields

`AIConfigurationDocumentDto` contains required `kind`, `schemaVersion` (currently `1`), and `appVersion`, with optional `device`, `preferences`, `effects`, `eq`, `output`, and `explanation`. The kind-specific `events` field is permitted only for `djPlan`. `appVersion` is an informational SemVer string; it does not select a parser or executable behavior.

| Field | Allowed values |
| --- | --- |
| `device.category` | `headphones`, `speakers`, `car`, `other`; recommendation context only |
| `preferences.normalizationEnabled` | Boolean |
| `preferences.targetLufs` | −30 through −5 LUFS |
| `effects.tempoRatio` | 0.25 through 2.0 |
| `effects.pitchSemitones` | −6 through +6 |
| `effects.reverbMixPercent` | Integer 0 through 60 |
| `eq.enabled`, `eq.autoHeadroom` | Boolean |
| `eq.preampDb` | −24 through 0 dB |
| `eq.bandsDb` | Exactly 10 finite numbers, each −12 through +12 dB, ordered 31 Hz to 16 kHz |
| `output.exclusiveMode` | Boolean; must preserve current value; omitted from export |
| `explanation` | Optional plain text, at most 500 Unicode scalar values |
| `events` | `djPlan` only; 1–64 ordered events, each 0–14,400 seconds, at least 0.25 seconds apart |

Each DJ event has required `atSeconds`, `operation`, and `value`, with optional `bandIndex`. `operation` must be one of `setTempoRatio`, `setPitchSemitones`, `setReverbMixPercent`, or `setEqBandDb`. The value follows the corresponding range above; `bandIndex` is required only for `setEqBandDb` and must be 0–9. Events must be strictly increasing. A plan with an empty event array is invalid.

Every document is limited to 64 KiB UTF-8, JSON depth 8, 10 EQ bands, and 64 DJ events. Non-finite numbers, integer overflow, duplicate fields at any depth, and unknown properties are errors. Omitted optional properties preserve the current value; present properties override only those properties.

Version 1 EQ is limited to the existing ten Sampan band gains. frequencyHz, per-filter gainDb/Q/shelfSlope, filter-type enums, and variable filter arrays are not in the v1 allowlist; unknown fields using these names are rejected rather than ignored or downgraded. Version 1 DJ operations are limited to the four named operations above. It does not promise beat quantization, loops, rolls, or beat echo. Expanding EQ representation or adding playback operations requires a reviewed schema version/allowlist change and migration after the managed C# API and playback state transitions have passed validation.

## Transaction and module boundaries

- `IAIConfigurationCodec` parses and validates text into a typed candidate and a field-by-field preview against one captured current snapshot. It performs no I/O and changes no application state.
- `IAIConfigurationService` exposes preview, apply, and undo. Apply accepts a preview token, checks its captured revision and runtime, persists one complete snapshot and corresponding legacy keys, then publishes it through the runtime boundary. The runtime checks again on the UI dispatcher. Cancellation before persistence and validation/initial persistence failure leave live state unchanged. Runtime failures attempt runtime and storage rollback independently; any rollback failures are surfaced together, never reported as success.
- `IAIConfigurationStore` reads/writes a versioned snapshot through atomic replacement and performs explicit version migration. The legacy EQ five-band migration maps to the existing ten-band order. Failed or corrupt migration does not mark itself complete.
- `IAIProvider` is an explicitly invoked narrow HTTP client. It sends only user-provided prompt text and the requested output schema description; it never receives audio, library metadata, paths, history, or credentials from ordinary settings. Its returned text goes through the same codec and preview. The API key belongs in Windows Credential Locker behind `IApiCredentialStore`.
- The module does not change the Sound Studio page or DSP implementation. It calls existing managed setting and playback APIs outside audio callbacks; no network or disk work occurs on audio callbacks.

## Version 1 example

```json
{
  "kind": "soundProfile",
  "schemaVersion": 1,
  "appVersion": "0.5.29",
  "device": { "category": "headphones" },
  "preferences": { "normalizationEnabled": true, "targetLufs": -18 },
  "effects": { "tempoRatio": 1, "pitchSemitones": 0, "reverbMixPercent": 0 },
  "eq": { "enabled": true, "preampDb": 0, "autoHeadroom": true, "bandsDb": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0] },
  "output": { "exclusiveMode": false },
  "explanation": "A neutral headphone starting point."
}
```

## Public preview and apply API

`IAIConfigurationService.PreviewImport(string json)` returns an immutable current/proposed snapshot, field changes, warnings, an opaque GUID preview token, and the base revision. The public UI operation is `IAIConfigurationService.ApplyAsync(Guid previewToken, CancellationToken)`; it rejects unknown or stale tokens. A successful apply consumes outstanding previews and increments the revision. `UndoAsync(CancellationToken)` persists and applies the prior snapshot as a new revision.

The UI calls PreviewImport for both file imports and provider responses, renders the preview, then calls ApplyAsync only after confirmation. Closing or cancelling the preview requires no compensating call. Cancellation before persistence has no effect; once persistence begins, the transaction completes or rolls back.

AIConfigurationPreview.CanApply lets the UI disable confirmation for validated but unavailable behavior. In v1, djPlan documents are validated and previewable with CanApply=false; the app does not persist or automatically execute those plans until source-position, seek, stop, and playback-rate behavior is verified. The current adapter also rejects output routing and tempo/pitch/reverb/normalization changes. EQ changes require playback paused or stopped and A1's awaited ten-band native result; while playing the preview explains that the user must pause and create a fresh preview. Metadata and disabled normalization target edits remain applicable. See ai-configuration-handoff.md for the precise tested scope and remaining integration checks.
