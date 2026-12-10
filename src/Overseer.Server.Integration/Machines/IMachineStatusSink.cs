namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Receives status updates from a running <see cref="IMachineProvider"/>.
///
/// Implementations must be safe to call from any thread and must not throw for routine reasons;
/// a faulted sink is reported to the host rather than propagated into the provider's loop.
/// </summary>
public interface IMachineStatusSink
{
  /// <summary>
  /// Publishes a status update for the machine the provider was started with.
  /// </summary>
  ValueTask PublishAsync(MachineStatus status, CancellationToken cancellationToken = default);
}
