# Failure Detection Analyzer Plugin Guide

This guide describes how to create a failure detection analyzer plugin for Overseer. Failure
detection analyzers monitor print jobs and detect potential failures in real-time using video
analysis, sensor data, or other detection methods.

## Overview

An analyzer plugin declares the `FailureDetectionAnalyzer` capability in its `plugin.json` manifest
and implements:

- `IOverseerPlugin` — the entry point, which exposes `CreateFailureDetectionAnalyzer()`
- `IFailureDetectionAnalyzer` — the analyzer itself

Frames must never leave your implementation. Overseer only ever sees the verdict returned by
`AnalyzeAsync`, which keeps the analysis cheap to marshal across a process boundary and lets you keep
native libraries (OpenCV, ONNX Runtime) private to your plugin.

---

## Creating a Failure Detection Analyzer

### 1) Implement `IFailureDetectionAnalyzer`

```csharp
using Overseer.Server.Integration.Automation;

public class MyAnalyzer(MyCameraStreamer cameraStreamer, MyModel model) : IFailureDetectionAnalyzer
{
  bool _stopped = true;

  public ValueTask StartAsync(string url, CancellationToken cancellationToken = default)
  {
    cameraStreamer.Start(url);
    _stopped = false;
    return ValueTask.CompletedTask;
  }

  public async Task<FailureDetectionAnalysisResult?> AnalyzeAsync(CancellationToken cancellationToken = default)
  {
    var frame = cameraStreamer.GetProcessedFrame();
    if (frame is null || frame.Length == 0)
    {
      // No frame yet. Returning null means "nothing to report" and Overseer will simply ask again.
      return null;
    }

    var verdict = model.Classify(frame);

    return new FailureDetectionAnalysisResult
    {
      IsFailureDetected = verdict.IsFailure,
      ConfidenceScore = verdict.Confidence,
      FailureReason = verdict.Reason,
      Details = verdict.Details,
    };
  }

  public ValueTask StopAsync(CancellationToken cancellationToken = default)
  {
    if (_stopped)
      return ValueTask.CompletedTask;

    cameraStreamer.Stop();
    _stopped = true;
    return ValueTask.CompletedTask;
  }

  public async ValueTask DisposeAsync()
  {
    await StopAsync();
    cameraStreamer.Dispose();
  }
}
```

### 2) Expose it from the entry point

```csharp
using Overseer.Server.Integration;
using Overseer.Server.Integration.Automation;
using Overseer.Server.Integration.Machines;

public sealed class MyAnalyzerPlugin : IOverseerPlugin
{
  IPluginContext _context = null!;
  MyModel? _model;

  public PluginDescriptor Initialize(IPluginContext context)
  {
    _context = context;
    return new PluginDescriptor(
      "my-analyzer",
      "My Analyzer",
      "1.0.0",
      PluginCapabilities.FailureDetectionAnalyzer
    );
  }

  public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
  public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

  // Analyzer-only plugins contribute no machine types.
  public IReadOnlyList<MachineTypeDescriptor> GetMachineTypes() => [];
  public IMachineProvider? CreateProvider(string machineType) => null;
  public IMachineConfigurationProvider? CreateConfigurationProvider(string machineType) => null;

  public IFailureDetectionAnalyzer? CreateFailureDetectionAnalyzer()
  {
    // Expensive, stateless resources (an ONNX session, for example) can be shared across analyzers.
    _model ??= new MyModel(() => _context.CreateHttpClient("my-analyzer"));
    return new MyAnalyzer(new MyCameraStreamer(), _model);
  }

  public async ValueTask DisposeAsync()
  {
    _model?.Dispose();
    await ValueTask.CompletedTask;
  }
}
```

Declare the capability in `plugin.json`:

```json
{
  "id": "my-analyzer",
  "name": "My Analyzer",
  "version": "1.0.0",
  "entry": "Overseer.MyAnalyzer.dll",
  "entryType": "Overseer.MyAnalyzer.MyAnalyzerPlugin",
  "capabilities": "FailureDetectionAnalyzer",
  "contract": { "min": "2.0.0", "max": "2" }
}
```

---

## Analysis Lifecycle

Your analyzer follows this lifecycle:

1. **`StartAsync(url)`** — Called when a print job begins. Begin monitoring the provided stream URL.
2. **`AnalyzeAsync()`** — Called periodically during the print job. Return the current verdict, or
   `null` when no frame is available yet.
3. **`StopAsync()`** — Called when the print job ends or is cancelled. Must be idempotent.
4. **`DisposeAsync()`** — Called when the plugin is unloaded. Release native resources here.

### Threading Considerations

- `StartAsync` may initialize background tasks or threads for continuous capture.
- `AnalyzeAsync` should be thread-safe and return quickly with the current state; guard shared state
  with a semaphore if the inference step cannot be re-entered.
- `StopAsync` must gracefully shut down any background processing and must not throw.

---

## Analysis Results

The `FailureDetectionAnalysisResult` record provides:

- **`IsFailureDetected`** (bool) — Whether a failure was detected
- **`ConfidenceScore`** (double) — Confidence level of the detection (0.0 to 1.0)
- **`FailureReason`** (string?) — Short label for the failure class
- **`Details`** (string?) — Additional information about the detection or analysis state

### Result Guidelines

- Return `IsFailureDetected = true` only when you have reasonable confidence a failure occurred.
- Use `ConfidenceScore` to indicate certainty (e.g., 0.95 = 95% confident).
- Provide helpful `Details` for debugging and user feedback.
- Prefer returning `null` over a fabricated "no failure" result when you genuinely have no data.
- Consider smoothing over a window of frames before reporting a failure, so a single bad frame does
  not pause a print.

---

## Best Practices

- **Performance**: Keep `AnalyzeAsync` fast; do heavy processing in background tasks.
- **Resource management**: Release native handles in `DisposeAsync`.
- **Error handling**: Gracefully handle network issues, stream interruptions, and errors.
- **Thread safety**: Ensure `AnalyzeAsync` can be called safely while background capture runs.
- **Logging**: Use `IPluginContext.Logs` so output is attributed to your plugin.
- **Configuration**: Make thresholds and settings configurable via `IPluginContext.Settings`.

---

## Quick Checklist

- [ ] `plugin.json` declares `"capabilities": "FailureDetectionAnalyzer"`
- [ ] Entry point returns the analyzer from `CreateFailureDetectionAnalyzer()`
- [ ] `IFailureDetectionAnalyzer` implemented with async members and a cancellation-aware API
- [ ] `StartAsync` handles invalid URLs gracefully
- [ ] `AnalyzeAsync` returns quickly, is thread-safe, and returns `null` when no frame exists
- [ ] `StopAsync` is idempotent and cleans up all resources
- [ ] Frames never leave the plugin process
- [ ] Error handling is robust and logged appropriately

---

## Reference Implementation

For a complete reference implementation, see the
[Overseer Print Guard](https://github.com/OverseerApp/overseer.print-guard) repository.