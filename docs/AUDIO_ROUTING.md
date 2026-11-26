# Audio routing and virtual microphone setup

## Design contract

SoundForge emits a single final mix consisting of enabled soundboard clips and, optionally, the selected physical microphone. Its virtual-microphone target is the **playback** endpoint named **CABLE Input (VB-Audio Virtual Cable)**. Other applications receive that mix from the paired **recording** endpoint named **CABLE Output (VB-Audio Virtual Cable)**.

`CABLE Input` is not the microphone application users select in Discord, Meet, Zoom, or OBS. Those applications must select `CABLE Output`.

## Routing model

```mermaid
sequenceDiagram
  participant Mic as Physical microphone
  participant SF as SoundForge mixer
  participant In as CABLE Input (playback)
  participant Cable as VB-CABLE driver
  participant Out as CABLE Output (recording)
  participant Call as Call/recording application
  Mic->>SF: WASAPI capture frames
  SF->>SF: Mix clips + mic, gain/mute, limiter
  SF->>In: WASAPI render frames
  In->>Cable: Playback signal
  Cable->>Out: Forwarded signal
  Call->>Out: Capture as microphone
```

## First-use setup

1. Download and install VB-CABLE from the [official VB-Audio Cable page](https://vb-audio.com/Cable/). Run the vendor installer with the required administrator permission and reboot if the vendor instructs it.
2. Leave headphones/speakers as the normal Windows system output. Do not set CABLE Input as the normal output unless intentionally routing all desktop audio through it.
3. In SoundForge Audio Setup, select a physical microphone by endpoint ID and select CABLE Input as the virtual output.
4. Start routing in SoundForge, then select CABLE Output as the microphone in the receiving application.
5. Keep local monitoring disabled unless a physical monitor output is deliberately chosen. Never choose CABLE Input as the monitor device.

SoundForge only detects and uses an already installed driver. It does not change the Windows default microphone/output devices, install drivers, or make any network request during normal operation.

## Runtime behavior

- Internal format: 48 kHz stereo floating-point; device-specific resampling/channel conversion happens at the edges via `MicrophoneFrameNormalizer`.
- Clip streams are decoded into in-memory float buffers and combined by `RealtimeMixer` (physical playback) and `VirtualMicMixer` (virtual output).
- Microphone capture writes converted frames into a lock-free, bounded SPSC float ring buffer (`SpscFloatRingBuffer`). The renderer reads that buffer and clip commands without locks, UI dispatch, or disk access.
- Source gains and mutes apply independently before a hard output limiter clamping to [-1.0, 1.0].
- Physical soundboard playback to speakers/headphones remains 100% intact and independent of virtual routing.
- Endpoint state is reported as Ready, Capturing, Streaming, Stopped, or Missing. A removed selected device safely updates status and never falls back to an arbitrary index.
- Live level meters provide sub-microsecond atomic peak level snapshots to the UI via `VirtualMicMixer.GetLevels()`.

## Diagnostics and failure guidance

| State | User-facing guidance |
| --- | --- |
| VB-CABLE not found | Install VB-CABLE from the official vendor site, reboot if required, then refresh devices. |
| CABLE Input unavailable | Enable/reconnect the playback endpoint in Windows Sound settings; do not select CABLE Output as SoundForge's render target. |
| Receiving app hears nothing | Verify SoundForge routing is active and select CABLE Output as the app microphone. |
| Feedback/echo | Disable monitoring, ensure CABLE Input is not the normal system output, and use headphones when monitoring. |
| Device disconnected | Reconnect the selected physical device and resume once its persisted endpoint ID returns. |
| Crackles/dropouts | Show buffer/underflow diagnostics; reduce competing audio load and inspect device sample-rate settings. |

## Manual validation required in Phase 4

- Confirm CABLE Input and CABLE Output appear as paired Windows endpoints after a user-installed driver setup.
- Play simultaneous clips and confirm the receiving application captures them through CABLE Output.
- Mix a physical microphone with clips; independently mute each source and verify the resulting capture.
- Verify no feedback with monitoring disabled, then validate opt-in monitoring on headphones.
- Remove/reconnect the selected mic and cable endpoint, confirming clear recovery status and no silent rerouting.

## Latency measurement and acceptance plan

Phase 4 must measure actual end-to-end routing latency on native Windows hardware; buffer-size settings and requested WASAPI latency are not accepted as substitutes.

1. Add a diagnostic-only, deterministic one-sample impulse source to the audio test harness. Timestamp its insertion into the mixer with `Stopwatch.GetTimestamp()`.
2. Record CABLE Output with a separate WASAPI capture session while routing to CABLE Input. Locate the impulse in the recorded floating-point samples by cross-correlation and calculate injection-to-observation latency.
3. Repeat the measurement 30 times for the soundboard-only path after warm-up. Record minimum, median, p95, maximum, and detected dropouts.
4. For microphone passthrough, feed a repeatable impulse from a physical test source into the selected microphone and correlate it with CABLE Output. Use a shared external reference recorder when available; otherwise label the result as an approximate software measurement because the input and output device clocks differ.
5. Repeat both paths after 30 minutes of continuous routing and while multiple clips are active. Include selected endpoint IDs, device formats, configured buffer duration, CPU load observation, and application build version in the diagnostic report.

Phase 4 acceptance thresholds on the reference Windows test machine are: soundboard-to-CABLE-Output median latency at or below 75 ms and p95 at or below 120 ms; microphone-to-CABLE-Output median latency at or below 100 ms and p95 at or below 150 ms; zero unhandled buffer underflows/overflows in the 30-minute run. A failure is a Phase 4 defect or an explicitly documented hardware/driver limitation, never a silently relaxed threshold.
