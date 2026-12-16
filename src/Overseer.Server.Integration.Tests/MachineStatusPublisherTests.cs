using Overseer.Server.Integration.Machines;

namespace Overseer.Server.Integration.Tests;

/// <summary>
/// The publisher is the shared fix for the "stale status overwrites Offline" and "shutdown hangs on a
/// slow sink" races that providers each reimplemented wrongly. These tests pin the guarantees the
/// providers rely on.
/// </summary>
public class MachineStatusPublisherTests
{
  /// <summary>
  /// Sink whose completion the test controls. When <paramref name="gate"/> is supplied every
  /// publication blocks on it, which is how a real cross-process sink applying backpressure behaves.
  /// </summary>
  sealed class ProgrammableSink(Func<MachineStatus, CancellationToken, Task>? gate = null) : IMachineStatusSink
  {
    int _observedCancellation;

    public List<MachineStatus> Delivered { get; } = [];

    public bool SawCancellation => Volatile.Read(ref _observedCancellation) > 0;

    public ValueTask PublishAsync(MachineStatus status, CancellationToken cancellationToken = default)
    {
      lock (Delivered)
        Delivered.Add(status);

      if (gate is null)
        return default;

      cancellationToken.Register(() => Interlocked.Increment(ref _observedCancellation));

      return new ValueTask(gate(status, cancellationToken));
    }
  }

  static MachineStatus Status(MachineState state, int progress = 0) =>
    new() { MachineId = 7, State = state, Progress = progress };

  static (MachineStatusPublisher Publisher, ProgrammableSink Sink) Create(Func<MachineStatus, CancellationToken, Task>? gate = null)
  {
    var sink = new ProgrammableSink(gate);
    return (new MachineStatusPublisher(() => sink, 7), sink);
  }

  static TaskCompletionSource OpenGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>
  /// Runs <paramref name="actions"/> on separate workers released at the same instant, so the publisher's
  /// lock boundaries are actually contended. Awaiting the publishes in sequence would never interleave
  /// them and could not catch a registration race.
  /// </summary>
  static async Task<bool[]> RaceAsync(params Func<ValueTask<bool>>[] actions)
  {
    using var start = new SemaphoreSlim(0);
    var workers = actions
      .Select(action => Task.Run(async () =>
      {
        await start.WaitAsync();
        return await action();
      }))
      .ToArray();

    start.Release(actions.Length);
    return await Task.WhenAll(workers);
  }

  [Fact]
  public async Task Delivers_the_first_status()
  {
    var (publisher, sink) = Create();

    Assert.True(await publisher.PublishAsync(Status(MachineState.Operational)));

    Assert.Single(sink.Delivered);
    Assert.Equal(MachineState.Operational, publisher.LastPublished!.State);
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task Suppresses_a_status_equal_to_the_last_delivered_one()
  {
    var (publisher, sink) = Create();

    await publisher.PublishAsync(Status(MachineState.Idle, 10));
    var again = await publisher.PublishAsync(Status(MachineState.Idle, 10));

    Assert.True(again);
    Assert.Single(sink.Delivered);
  }

  [Fact]
  public async Task A_status_still_queued_when_a_newer_one_arrives_is_never_delivered()
  {
    // The first publication holds the sink, so the online status behind it is still queued when Offline
    // is requested. Delivering that online status afterwards would move the host's view backwards and
    // leave a disconnected printer shown as printing.
    var gate = OpenGate();
    var (publisher, sink) = Create(async (_, ct) => await gate.Task.WaitAsync(ct));

    var first = publisher.PublishAsync(Status(MachineState.Idle, 1));
    var online = publisher.PublishAsync(Status(MachineState.Operational, 5));
    var offline = publisher.PublishOfflineAsync();

    gate.SetResult();

    Assert.True(await first);
    Assert.True(await online);
    Assert.True(await offline);

    Assert.Equal([MachineState.Idle, MachineState.Offline], sink.Delivered.Select(s => s.State));
    Assert.Equal(MachineState.Offline, publisher.LastPublished!.State);
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task A_status_already_inside_the_sink_is_not_recalled_by_offline()
  {
    // Ordering rather than suppression: once a status is inside the sink it cannot be taken back, so
    // Offline must queue behind it instead of overtaking it.
    var gate = OpenGate();
    var (publisher, sink) = Create(async (_, ct) => await gate.Task.WaitAsync(ct));

    var online = publisher.PublishAsync(Status(MachineState.Operational));
    var offline = publisher.PublishOfflineAsync();
    gate.SetResult();

    await online;
    await offline;

    Assert.Equal([MachineState.Operational, MachineState.Offline], sink.Delivered.Select(s => s.State));
    Assert.Equal(MachineState.Offline, publisher.LastPublished!.State);
  }

  [Fact]
  public async Task Republish_delivers_a_status_whose_first_attempt_threw()
  {
    var failing = true;
    var (publisher, sink) = Create((_, _) => failing ? Task.FromException(new IOException("sink down")) : Task.CompletedTask);

    Assert.False(await publisher.PublishAsync(Status(MachineState.Operational)));
    Assert.True(publisher.NeedsRetry);
    Assert.Null(publisher.LastPublished);

    failing = false;
    Assert.True(await publisher.RepublishAsync());

    Assert.False(publisher.NeedsRetry);
    Assert.Equal(MachineState.Operational, publisher.LastPublished!.State);
    Assert.Equal(2, sink.Delivered.Count);
  }

  [Fact]
  public async Task Republish_without_anything_pending_is_a_no_op()
  {
    var (publisher, sink) = Create();

    Assert.True(await publisher.RepublishAsync());
    Assert.Empty(sink.Delivered);
  }

  [Fact]
  public async Task A_failed_offline_status_stays_pending_until_it_lands()
  {
    // The case a provider cannot recover from on its own: the socket is gone, so no further status
    // arrives unless the cached Offline is retried.
    var failing = true;
    var (publisher, _) = Create((_, _) => failing ? Task.FromException(new IOException("sink down")) : Task.CompletedTask);

    Assert.False(await publisher.PublishOfflineAsync());
    Assert.True(publisher.NeedsRetry);
    Assert.Equal(MachineState.Offline, publisher.LastRequested!.State);

    failing = false;
    Assert.True(await publisher.RepublishAsync());
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task Cancelling_releases_a_publication_blocked_on_the_sink()
  {
    using var cts = new CancellationTokenSource();
    var (publisher, sink) = Create(async (_, ct) => await Task.Delay(Timeout.Infinite, ct));

    var publish = publisher.PublishAsync(Status(MachineState.Operational), cts.Token);
    Assert.False(publish.IsCompleted);

    cts.Cancel();

    Assert.False(await publish);
    Assert.True(sink.SawCancellation);
    Assert.True(publisher.NeedsRetry);
  }

  [Fact]
  public async Task Drain_waits_for_an_in_flight_publication()
  {
    var gate = OpenGate();
    var (publisher, _) = Create(async (_, ct) => await gate.Task.WaitAsync(ct));

    var publish = publisher.PublishAsync(Status(MachineState.Operational));
    var drain = publisher.DrainAsync();
    Assert.False(drain.IsCompleted);

    gate.SetResult();

    await publish;
    await drain.AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task Drain_returns_immediately_when_nothing_is_in_flight()
  {
    var (publisher, _) = Create();

    await publisher.DrainAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1));
  }

  [Fact]
  public async Task Reset_clears_the_cache_so_a_restart_re_emits()
  {
    var (publisher, sink) = Create();

    await publisher.PublishAsync(Status(MachineState.Idle));
    publisher.Reset();

    Assert.Null(publisher.LastPublished);
    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    Assert.Equal(2, sink.Delivered.Count);
  }

  [Fact]
  public async Task A_missing_sink_leaves_the_status_pending_instead_of_dropping_it()
  {
    // A publication that races teardown must be retried by the next session, not silently lost.
    var running = false;
    var sink = new ProgrammableSink();
    var publisher = new MachineStatusPublisher(() => running ? sink : null, 7);

    Assert.False(await publisher.PublishAsync(Status(MachineState.Operational)));
    Assert.True(publisher.NeedsRetry);
    Assert.Empty(sink.Delivered);

    running = true;
    Assert.True(await publisher.RepublishAsync());
    Assert.Single(sink.Delivered);
  }

  [Fact]
  public async Task Refresh_re_emits_an_unchanged_status()
  {
    // A real-time provider must periodically re-emit while connected; duplicate suppression would
    // otherwise drop the heartbeat.
    var (publisher, sink) = Create();

    await publisher.PublishAsync(Status(MachineState.Operational, 40));
    Assert.True(await publisher.RefreshAsync());

    Assert.Equal(2, sink.Delivered.Count);
    Assert.Equal(40, publisher.LastPublished!.Progress);
  }

  [Fact]
  public async Task Refresh_before_any_status_is_a_no_op()
  {
    var (publisher, sink) = Create();

    Assert.True(await publisher.RefreshAsync());
    Assert.Empty(sink.Delivered);
  }

  [Fact]
  public async Task Many_requests_are_all_resolved_and_the_newest_state_wins()
  {
    var (publisher, sink) = Create();

    var publishes = Enumerable.Range(1, 20)
      .Select(i => publisher.PublishAsync(Status(MachineState.Operational, progress: i)))
      .ToArray();

    var results = await Task.WhenAll(publishes.Select(p => p.AsTask()));

    Assert.All(results, delivered => Assert.True(delivered));
    Assert.NotEmpty(sink.Delivered);
    Assert.Equal(MachineState.Operational, publisher.LastPublished!.State);
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task A_delivered_status_is_cached_even_when_a_newer_request_supersedes_it()
  {
    // Offline lands, Operational blocks in the sink, and a second Offline queues behind it. When
    // Operational succeeds it is no longer the newest request, and skipping the cache update there left
    // the cache at Offline - so the queued Offline was suppressed as a duplicate and the host was left
    // showing Operational with no retry pending, for a printer that had disconnected.
    var gate = OpenGate();
    var calls = 0;
    var (publisher, sink) = Create(async (_, ct) =>
    {
      // Only the Operational publication blocks, so the second Offline is still queued behind the gate
      // when Operational commits.
      if (Interlocked.Increment(ref calls) == 2)
        await gate.Task.WaitAsync(ct);
    });

    Assert.True(await publisher.PublishOfflineAsync());

    var operational = publisher.PublishAsync(Status(MachineState.Operational));
    var offlineAgain = publisher.PublishOfflineAsync();
    gate.SetResult();

    Assert.True(await operational);
    Assert.True(await offlineAgain);

    // Operational really reached the sink, so it must be what the cache holds, and the Offline that
    // superseded it must still be delivered rather than suppressed as a duplicate of the stale cache.
    Assert.Equal(
      [MachineState.Offline, MachineState.Operational, MachineState.Offline],
      sink.Delivered.Select(s => s.State));
    Assert.Equal(MachineState.Offline, publisher.LastPublished!.State);
    Assert.False(publisher.NeedsRetry);
  }

  [Fact]
  public async Task Concurrent_requests_all_resolve_without_losing_the_cache()
  {
    // Contending the lock boundaries from several workers at once. The registration order is genuinely
    // nondeterministic here, so this pins the invariants that must hold whatever that order turns out to
    // be: every caller is released, the cache always reflects a status that actually reached the sink,
    // and nothing is left pending once a delivery succeeded.
    for (var attempt = 0; attempt < 200; attempt++)
    {
      var (publisher, sink) = Create();

      var actions = new List<Func<ValueTask<bool>>>();
      for (var i = 1; i <= 6; i++)
      {
        var progress = i;
        actions.Add(() => publisher.PublishAsync(Status(MachineState.Operational, progress: progress)));
      }
      actions.Add(() => publisher.PublishOfflineAsync());
      actions.Add(() => publisher.RefreshAsync());

      Assert.All(await RaceAsync([.. actions]), delivered => Assert.True(delivered));

      Assert.NotEmpty(sink.Delivered);
      Assert.NotNull(publisher.LastPublished);
      Assert.NotNull(publisher.LastRequested);

      // The cache must be a status the sink really received, never one that was dropped as superseded.
      Assert.Contains(sink.Delivered, delivered => delivered.Equals(publisher.LastPublished));
    }
  }
}
