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
  ///
  /// Statuses arriving from more than one place (push messages, a heartbeat timer, a disconnect path)
  /// must not be published directly: a publication suspended on the sink can resume after a newer one
  /// and leave the host showing a connected printer. Publish through <see cref="MachineStatusPublisher"/>,
  /// which serializes delivery against deduplication and offline transitions, and give it a token that
  /// <see cref="StopAsync"/> cancels so a slow sink cannot delay shutdown.
  /// </remarks>
  ValueTask StartAsync(Machine machine, int intervalMs, IMachineStatusSink sink, CancellationToken cancellationToken = default);

  /// <summary>
  /// Stops monitoring the machine and releases any connection or timer resources. Must be idempotent.
  /// </summary>
  /// <remarks>
  /// Must return even when a sink is still awaiting a previous publication: cancel the token handed to
  /// those publications and wait for them to unwind rather than waiting on them uninterruptibly.
  /// </remarks>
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
