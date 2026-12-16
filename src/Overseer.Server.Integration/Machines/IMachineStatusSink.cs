namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Receives status updates from a running <see cref="IMachineProvider"/>.
///
/// Implementations must be safe to call from any thread and must not throw for routine reasons;
/// a faulted sink is reported to the host rather than propagated into the provider's loop.
///
/// A sink may await before completing, so a publication can apply backpressure. Providers must pass a
/// cancellation token that shutdown cancels, otherwise a sink that is waiting makes shutdown wait too.
/// Use <see cref="MachineStatusPublisher"/> to get this behaviour, and ordering against
/// <see cref="MachineState.Offline"/> transitions, for free.
/// </summary>
public interface IMachineStatusSink
{
  /// <summary>
  /// Publishes a status update for the machine the provider was started with.
  /// </summary>
  /// <param name="status">The snapshot to deliver.</param>
  /// <param name="cancellationToken">
  /// Cancelled when the publication should be abandoned, typically because the provider is stopping.
  /// A provider must not rely on the sink honouring it, and must tolerate a failed publication and
  /// retry it later.
  /// </param>
  ValueTask PublishAsync(MachineStatus status, CancellationToken cancellationToken = default);
}
