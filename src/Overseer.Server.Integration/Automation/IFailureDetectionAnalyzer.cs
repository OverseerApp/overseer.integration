namespace Overseer.Server.Integration.Automation;

/// <summary>
/// Analyzes camera frames for print failures.
///
/// Implementations own their camera connection and any model state. Frames must never leave the
/// implementation: <see cref="AnalyzeAsync"/> returns only a verdict, which keeps the analysis cheap
/// to marshal across a process boundary.
/// </summary>
public interface IFailureDetectionAnalyzer : IAsyncDisposable
{
  /// <summary>
  /// Starts capturing frames from the given URL for analysis.
  /// </summary>
  ValueTask StartAsync(string url, CancellationToken cancellationToken = default);

  /// <summary>
  /// Stops the frame capturing process. Must be idempotent.
  /// </summary>
  ValueTask StopAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// Analyzes the latest frame for failure detection. Returns null when no frame is available yet.
  /// </summary>
  Task<FailureDetectionAnalysisResult?> AnalyzeAsync(CancellationToken cancellationToken = default);
}
