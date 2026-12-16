namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Manages the status and operations of a single machine.
///
/// One instance is created per configured machine and is long-lived: it is started, stopped and
/// restarted as monitoring is enabled or disabled, and is disposed when the machine is removed or
/// the plugin is unloaded. A provider instance must not service multiple machines.
///
/// Every member is asynchronous and cancellation-aware. There are no <c>async void</c> members and
/// no event-based status reporting: status flows through the <see cref="IMachineStatusSink"/> handed
/// to <see cref="StartAsync"/>, which lets updates be marshalled across a process boundary.
/// </summary>
public interface IMachineProvider : IAsyncDisposable
{
  /// <summary>
  /// The machine type this provider instance was created for.
  /// </summary>
  string MachineType { get; }

  /// <summary>
  /// Starts monitoring the machine.
  /// </summary>
  /// <param name="machine">The machine configuration. Treat this as an immutable snapshot.</param>
  /// <param name="intervalMs">The polling interval in milliseconds.</param>
  /// <param name="sink">The sink to publish status updates to.</param>
  /// <param name="cancellationToken">Cancelled when the provider is being stopped.</param>
  /// <remarks>
  /// If the provider supports real-time communication (WebSocket, MQTT, etc.) it should emit updates
  /// as they arrive, and periodically refresh or re-emit while connected at <paramref name="intervalMs"/>.
  /// When a machine cannot be reached or its connection drops, the provider must emit a status with
  /// <see cref="MachineState.Offline"/> so Overseer reflects that the machine is unreachable.
  /// </remarks>
  ValueTask StartAsync(Machine machine, int intervalMs, IMachineStatusSink sink, CancellationToken cancellationToken = default);

  /// <summary>
  /// Stops monitoring the machine and releases any connection or timer resources. Must be idempotent.
  /// </summary>
  ValueTask StopAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// Pauses the current job on the machine.
  /// </summary>
  ValueTask PauseJobAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// Resumes a paused job on the machine.
  /// </summary>
  ValueTask ResumeJobAsync(CancellationToken cancellationToken = default);

  /// <summary>
  /// Cancels the current job on the machine.
  /// </summary>
  ValueTask CancelJobAsync(CancellationToken cancellationToken = default);
}
