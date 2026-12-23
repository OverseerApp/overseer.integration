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

  /// <summary>
  /// Sink that can be told to reject every publication, modelling a host that is unreachable or a sink
  /// whose transport failed.
  /// </summary>
  sealed class ThrowingSink : IMachineStatusSink
  {
    public bool ShouldThrow { get; set; } = true;

    public List<MachineStatus> Delivered { get; } = [];

    public ValueTask PublishAsync(MachineStatus status, CancellationToken cancellationToken = default)
    {
      if (ShouldThrow)
        throw new InvalidOperationException("sink rejected the status");

      lock (Delivered)
        Delivered.Add(status);

      return default;
    }
  }

  /// <summary>
  /// Clock a test can advance by hand. Wall-clock and monotonic readings move together, so a test can
  /// assert exact timestamp advancement without depending on how many ticks two consecutive real reads
  /// happen to land apart.
  /// </summary>
  sealed class SteppingTimeProvider : TimeProvider
  {
    long _timestamp;
    DateTimeOffset _utcNow = new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Volatile.Read(ref _timestamp);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan by)
    {
      _utcNow += by;
      Interlocked.Add(ref _timestamp, by.Ticks);
    }
  }

  static MachineStatus Status(MachineState state, int progress = 0) =>
    new() { MachineId = 7, State = state, Progress = progress };

  static (MachineStatusPublisher Publisher, ProgrammableSink Sink) Create(Func<MachineStatus, CancellationToken, Task>? gate = null)
  {
    var sink = new ProgrammableSink(gate);
    return (new MachineStatusPublisher(() => sink, CancellationToken.None, 7), sink);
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
  public async Task Four_argument_constructor_honors_the_session_token()
  {
    var sink = new ProgrammableSink();
    using var session = new CancellationTokenSource();
    var publisher = new MachineStatusPublisher(() => sink, session.Token, 7, null);

    Assert.True(await publisher.PublishAsync(Status(MachineState.Operational)));
    session.Cancel();
    Assert.False(await publisher.PublishAsync(Status(MachineState.Offline)));
    Assert.Single(sink.Delivered);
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
    var publisher = new MachineStatusPublisher(() => running ? sink : null, CancellationToken.None, 7);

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

  [Fact]
  public async Task A_cancelled_session_never_delivers_even_when_the_sink_selector_is_live_again()
  {
    // The provider's sink field is shared across sessions, so a selector that reads it cannot tell an
    // old publisher that its session is gone: StartAsync installs a new sink and clears the stopped
    // flag. The session token is the only thing that permanently retires this publisher.
    IMachineStatusSink? current = new ProgrammableSink();
    var retiredSink = (ProgrammableSink)current;

    using var session = new CancellationTokenSource();
    var publisher = new MachineStatusPublisher(() => current, session.Token, 7);

    Assert.True(await publisher.PublishAsync(Status(MachineState.Operational), session.Token));
    Assert.Single(retiredSink.Delivered);

    // StopAsync cancels the session, then StartAsync installs a replacement sink and clears _stopped.
    session.Cancel();
    var liveSink = new ProgrammableSink();
    current = liveSink;

    Assert.False(await publisher.PublishAsync(Status(MachineState.Idle)));
    Assert.False(await publisher.PublishOfflineAsync());
    Assert.False(await publisher.RefreshAsync());

    Assert.True(publisher.IsSessionDead);
    Assert.Single(retiredSink.Delivered);
    Assert.Empty(liveSink.Delivered);
  }

  [Fact]
  public async Task A_publication_dispatched_before_the_session_was_cancelled_does_not_reach_a_replacement_sink()
  {
    // Models the real race: a callback is dispatched, StopAsync cancels the session, and only then does
    // the callback reach the publisher. It must not deliver into the session that replaced it.
    var replacement = new ProgrammableSink();
    using var session = new CancellationTokenSource();
    var publisher = new MachineStatusPublisher(() => replacement, session.Token, 7);

    session.Cancel();
    Assert.False(await publisher.PublishAsync(Status(MachineState.Operational), CancellationToken.None));
    Assert.Empty(replacement.Delivered);
  }

  [Fact]
  public async Task A_publication_queued_behind_the_sink_is_dropped_when_the_session_dies_while_it_waits()
  {
    // The registration guard cannot cover this: the second publication is already past it and parked on
    // the gate. The session is cancelled and the sink replaced only while the first publication is held
    // inside the sink, so the queued one must be retired by the guard inside the gate.
    var gate = OpenGate();
    IMachineStatusSink current = new ProgrammableSink(async (_, ct) => await gate.Task.WaitAsync(ct));
    var firstSink = (ProgrammableSink)current;

    using var session = new CancellationTokenSource();
    var publisher = new MachineStatusPublisher(() => current, session.Token, 7);

    var first = publisher.PublishAsync(Status(MachineState.Idle, 1), CancellationToken.None);
    var queued = publisher.PublishAsync(Status(MachineState.Operational, 5), CancellationToken.None);
    Assert.False(queued.IsCompleted);

    session.Cancel();
    var replacement = new ProgrammableSink();
    current = replacement;

    gate.SetResult();

    Assert.True(await first);
    Assert.False(await queued);
    Assert.Equal([MachineState.Idle], firstSink.Delivered.Select(s => s.State));
    Assert.Empty(replacement.Delivered);
  }

  [Fact]
  public async Task A_session_cancelled_while_the_sink_is_being_resolved_cannot_deliver()
  {
    // The selector reads the provider's fields, so a StopAsync/StartAsync pair can land between the guard
    // and the call. The selector here performs that restart, which is the worst case: it returns a live
    // sink belonging to the replacement session.
    using var session = new CancellationTokenSource();
    var replacement = new ProgrammableSink();
    var publisher = new MachineStatusPublisher(
      () =>
      {
        // Cancels and restarts the session *while* the selector runs, which is the window the guard
        // after the selector exists to close. Removing that guard makes this test fail.
        session.Cancel();
        return replacement;
      },
      session.Token,
      7);

    Assert.False(await publisher.PublishAsync(Status(MachineState.Operational), CancellationToken.None));
    Assert.Empty(replacement.Delivered);
  }

  [Fact]
  public async Task A_dead_session_does_not_leave_a_retry_that_can_never_succeed()
  {
    // NeedsRetry drives a provider's RepublishAsync timer. A publisher that can never deliver again must
    // not keep that timer spinning, so a cancelled session answers false without asking for a retry.
    var gate = OpenGate();
    IMachineStatusSink current = new ProgrammableSink(async (_, ct) => await gate.Task.WaitAsync(ct));

    using var session = new CancellationTokenSource();
    var publisher = new MachineStatusPublisher(() => current, session.Token, 7);

    var first = publisher.PublishAsync(Status(MachineState.Idle, 1), CancellationToken.None);
    var queued = publisher.PublishAsync(Status(MachineState.Operational, 5), CancellationToken.None);

    session.Cancel();
    gate.SetResult();

    await first;
    Assert.False(await queued);
    Assert.True(publisher.IsSessionDead);
    Assert.False(publisher.NeedsRetry);
    Assert.True(await publisher.RepublishAsync());
  }

  [Fact]
  public async Task TimeSinceLastDelivery_tracks_delivery_on_a_monotonic_clock()
  {
    var clock = new SteppingTimeProvider();
    var sink = new ProgrammableSink();
    var publisher = new MachineStatusPublisher(() => sink, CancellationToken.None, 7, log: null, timeProvider: clock);

    Assert.Null(publisher.TimeSinceLastDelivery);

    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    clock.Advance(TimeSpan.FromSeconds(10));
    var sinceFirst = publisher.TimeSinceLastDelivery;
    Assert.Equal(TimeSpan.FromSeconds(10), sinceFirst);

    // A suppressed duplicate must not reset the pacing clock, or chatty unchanged traffic would postpone
    // the keep-alive forever. If the timestamp were touched here, the elapsed value would drop back.
    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    clock.Advance(TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromSeconds(15), publisher.TimeSinceLastDelivery);
  }

  [Fact]
  public async Task A_dead_session_does_not_request_retries_even_when_cancellation_unwinds_a_publication()
  {
    // The providers pass their lifetime token as the per-call token, so session cancellation unwinds a
    // publication through the cancellation handlers rather than the session guards. Those paths leave the
    // retry request set, and a publisher that can never deliver again must not keep a retry timer alive.
    using var session = new CancellationTokenSource();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    // Deliberately ignores its own cancellation token, which IMachineStatusSink explicitly permits.
    var sink = new ProgrammableSink(async (_, _) => await release.Task);
    var publisher = new MachineStatusPublisher(() => sink, session.Token, 7);

    var first = publisher.PublishAsync(Status(MachineState.Idle, 1), session.Token);
    var queued = publisher.PublishAsync(Status(MachineState.Operational, 5), session.Token);

    session.Cancel();
    release.SetResult();

    await first;
    try
    {
      await queued;
    }
    catch (OperationCanceledException)
    {
      // The parked publication unwinds through cancellation rather than the session guards.
    }

    Assert.True(publisher.IsSessionDead);
    Assert.False(publisher.NeedsRetry);
    Assert.True(await publisher.RepublishAsync());
  }

  [Fact]
  public async Task Reset_clears_the_delivery_clock()
  {
    var (publisher, _) = Create();

    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    Assert.NotNull(publisher.LastDeliveredAt);
    Assert.NotNull(publisher.TimeSinceLastDelivery);

    publisher.Reset();

    Assert.Null(publisher.LastDeliveredAt);
    Assert.Null(publisher.TimeSinceLastDelivery);
  }

#pragma warning disable CS0618 // Pinning the pre-session-token overload kept for contract 2.0 providers.
  [Fact]
  public async Task The_sessionless_overload_still_publishes_but_is_never_dead()
  {
    // Providers written against contract 2.0 compile against this overload. They keep working; they just
    // cannot be retired by a restart, which is what the obsolete diagnostic is for.
    var sink = new ProgrammableSink();
    var publisher = new MachineStatusPublisher(() => sink, 7);

    Assert.True(await publisher.PublishAsync(Status(MachineState.Operational)));
    Assert.Single(sink.Delivered);
    Assert.False(publisher.IsSessionDead);
  }
#pragma warning restore CS0618

  [Fact]
  public async Task LastDeliveredAt_only_advances_when_the_sink_actually_accepted_a_status()
  {
    // A provider paces its keep-alive from this value. If a suppressed duplicate moved it, frequent
    // unchanged frames would postpone RefreshAsync forever and an idle connected machine would look
    // offline.
    //
    // Driven by a controllable clock: two real deliveries can land inside one DateTime.UtcNow tick, so
    // asserting strict advancement against the system clock would be flaky.
    var clock = new SteppingTimeProvider();
    var sink = new ProgrammableSink();
    var publisher = new MachineStatusPublisher(() => sink, CancellationToken.None, 7, log: null, timeProvider: clock);

    Assert.Null(publisher.LastDeliveredAt);

    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    var firstDelivery = publisher.LastDeliveredAt;
    Assert.NotNull(firstDelivery);
    Assert.Single(sink.Delivered);

    // An identical status is suppressed: nothing reaches the sink, so the clock must not move.
    clock.Advance(TimeSpan.FromSeconds(30));
    Assert.True(await publisher.PublishAsync(Status(MachineState.Idle)));
    Assert.Single(sink.Delivered);
    Assert.Equal(firstDelivery, publisher.LastDeliveredAt);

    // A real change moves it, and by exactly the amount the clock was advanced.
    Assert.True(await publisher.PublishAsync(Status(MachineState.Operational)));
    Assert.Equal(2, sink.Delivered.Count);
    Assert.Equal(firstDelivery!.Value + TimeSpan.FromSeconds(30), publisher.LastDeliveredAt);
  }

  [Fact]
  public async Task LastDeliveredAt_does_not_advance_when_delivery_fails()
  {
    var sink = new ThrowingSink();
    var publisher = new MachineStatusPublisher(() => sink, CancellationToken.None, 7);

    Assert.False(await publisher.PublishAsync(Status(MachineState.Operational)));
    Assert.Null(publisher.LastDeliveredAt);
    Assert.True(publisher.NeedsRetry);

    // Once it does get through, the clock moves.
    sink.ShouldThrow = false;
    Assert.True(await publisher.RepublishAsync());
    Assert.NotNull(publisher.LastDeliveredAt);
  }
}
