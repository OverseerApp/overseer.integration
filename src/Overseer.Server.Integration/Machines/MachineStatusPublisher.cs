namespace Overseer.Server.Integration.Machines;

/// <summary>
/// Serializes status publication for a single machine so that deduplication, delivery, and the cached
/// "last published" snapshot cannot interleave.
///
/// Providers that publish from more than one place (a push/message handler, a heartbeat or keepalive
/// timer, and a disconnect path) cannot get this right with a plain lock: a lock cannot be held across
/// the <see langword="await"/> on the sink, so a slow publication resumes after a newer one and
/// overwrites the cache with stale state. That is the race this type removes.
///
/// Guarantees:
/// <list type="bullet">
/// <item><description>At most one publication is in flight per instance, and the cache is only updated
/// by the publication that actually reached the sink.</description></item>
/// <item><description>A request superseded by a newer one before it reaches the sink is dropped rather
/// than delivered, so a status captured before a disconnect can never be emitted after
/// <see cref="MachineState.Offline"/>.</description></item>
/// <item><description>A publication that fails is remembered, so the caller can retry it later even
/// when the connection is gone and no new status would otherwise be produced.</description></item>
/// </list>
/// </summary>
/// <remarks>
/// The sink is supplied as a factory rather than a fixed instance because a provider clears its sink
/// when stopping and installs a new one on restart; resolving it per publication means a publication
/// that races teardown is dropped instead of being delivered to a retired sink.
///
/// Resolving lazily is not sufficient on its own, which is why a session token is also required. A
/// provider's sink field is shared by every session, so a callback dispatched before <c>StopAsync</c>
/// can resume after <c>StartAsync</c> installed a replacement sink and cleared the provider's stopped
/// flag; the factory would then hand back the <em>new</em> session's sink and a stale status would land
/// in a live session. The token binds the publisher to one session: once cancelled, the publisher is
/// permanently dead and cannot resolve any sink, however the provider's fields change underneath it.
/// </remarks>
public sealed class MachineStatusPublisher
{
  readonly Func<IMachineStatusSink?> _sinkProvider;
  readonly IPluginLogger? _log;
  readonly SemaphoreSlim _gate = new(1, 1);
  readonly object _stateLock = new();
  readonly CancellationToken _sessionToken;
  readonly TimeProvider _time;

  /// <summary>
  /// Identifies the newest request. Every request takes a fresh value and records its own state under the
  /// same lock, so a request whose value is no longer the newest has been superseded.
  /// </summary>
  long _newestRequested;
  int _inFlight;
  TaskCompletionSource? _idleSource;

  MachineStatus? _lastPublished;
  MachineStatus? _lastRequested;
  DateTime? _lastDeliveredAt;
  long? _lastDeliveredTimestamp;
  bool _retryPending;

  /// <param name="sinkProvider">Resolves the sink to publish to.</param>
  /// <param name="sessionToken">The provider's session lifetime token.</param>
  /// <param name="machineId">The id stamped onto statuses produced by <see cref="PublishOfflineAsync"/>.</param>
  /// <param name="log">Optional logger used to record failed publications.</param>
  public MachineStatusPublisher(
    Func<IMachineStatusSink?> sinkProvider,
    CancellationToken sessionToken,
    int machineId,
    IPluginLogger? log = null)
    : this(sinkProvider, sessionToken, machineId, log, null)
  {
  }

  /// <param name="sinkProvider">
  /// Resolves the sink to publish to, or <see langword="null"/> when the provider is not running.
  /// Called once per attempted publication.
  /// </param>
  /// <param name="sessionToken">
  /// The provider's <em>session</em> lifetime token, cancelled by <c>StopAsync</c> and never by a
  /// disconnect. Once it is cancelled this publisher is permanently dead: it will not resolve a sink,
  /// even if the provider's fields are reused by a later session.
  /// </param>
  /// <param name="machineId">The id stamped onto statuses produced by <see cref="PublishOfflineAsync"/>.</param>
  /// <param name="log">Optional logger used to record failed publications.</param>
  /// <param name="timeProvider">
  /// Clock used for the delivery timestamps. Defaults to <see cref="TimeProvider.System"/>; supplying a
  /// controllable provider lets a test advance time deterministically instead of hoping two reads land
  /// in different ticks.
  /// </param>
  public MachineStatusPublisher(
    Func<IMachineStatusSink?> sinkProvider,
    CancellationToken sessionToken,
    int machineId,
    IPluginLogger? log,
    TimeProvider? timeProvider)
  {
    ArgumentNullException.ThrowIfNull(sinkProvider);

    _sinkProvider = sinkProvider;
    _sessionToken = sessionToken;
    MachineId = machineId;
    _log = log;
    _time = timeProvider ?? TimeProvider.System;
  }

  /// <summary>
  /// Creates a publisher that is not bound to a session. Kept so providers written against contract 2.0
  /// keep compiling; such a publisher cannot tell that its provider was restarted, so a status captured
  /// before a teardown can be delivered into a later session.
  /// </summary>
  [Obsolete("Pass the provider's session token so a publisher retired by StopAsync can never deliver into a replacement session.")]
  public MachineStatusPublisher(Func<IMachineStatusSink?> sinkProvider, int machineId, IPluginLogger? log = null)
    : this(sinkProvider, CancellationToken.None, machineId, log)
  {
  }

  /// <summary>
  /// The id of the machine this publisher reports for.
  /// </summary>
  public int MachineId { get; }

  /// <summary>
  /// The most recent status the sink accepted, or <see langword="null"/> if nothing has been delivered
  /// since the last <see cref="Reset"/>.
  /// </summary>
  public MachineStatus? LastPublished
  {
    get
    {
      lock (_stateLock)
        return _lastPublished;
    }
  }

  /// <summary>
  /// The most recent status handed to this publisher, whether or not it reached the sink. This is what
  /// <see cref="RepublishAsync"/> re-delivers.
  /// </summary>
  public MachineStatus? LastRequested
  {
    get
    {
      lock (_stateLock)
        return _lastRequested;
    }
  }

  /// <summary>
  /// True when the newest requested status never reached the sink and should be retried. A provider's
  /// timer should call <see cref="RepublishAsync"/> whenever this is set, regardless of whether the
  /// machine is still connected: an <see cref="MachineState.Offline"/> status that failed to publish is
  /// exactly the case where no further status would arrive on its own.
  /// <para>
  /// Always <see langword="false"/> once <see cref="IsSessionDead"/> is set. A publication abandoned by
  /// session cancellation leaves its retry request behind, but a publisher that can never deliver again
  /// must not keep a provider's retry timer scheduling impossible deliveries.
  /// </para>
  /// </summary>
  public bool NeedsRetry
  {
    get
    {
      // Session death wins over the flag: the flag is set optimistically when a request is registered,
      // and several paths (gate cancellation, cancellation inside the sink) unwind without clearing it.
      if (_sessionToken.IsCancellationRequested)
        return false;

      lock (_stateLock)
        return _retryPending;
    }
  }

  /// <summary>
  /// True when this publisher's session has been cancelled, so it can never deliver again. A provider
  /// that keeps a single long-lived publisher should stop using it once this is set.
  /// </summary>
  public bool IsSessionDead => _sessionToken.IsCancellationRequested;

  /// <summary>
  /// When the sink last actually accepted a status, or <see langword="null"/> if nothing has been
  /// delivered yet. Wall-clock time, so it is suitable for logging and diagnostics.
  ///
  /// Do not pace a keep-alive from this: a backward clock adjustment would make the elapsed time
  /// negative and postpone keep-alives until the clock caught up. Use
  /// <see cref="TimeSinceLastDelivery"/> for pacing.
  /// </summary>
  public DateTime? LastDeliveredAt {
    get
    {
      lock (_stateLock)
        return _lastDeliveredAt;
    }
  }

  /// <summary>
  /// How long it has been since the sink last actually accepted a status, measured on a monotonic
  /// clock, or <see langword="null"/> if nothing has been delivered yet.
  ///
  /// Providers use this to pace a keep-alive. A provider cannot pace off the moment a status was
  /// <em>observed</em>, because <see cref="PublishAsync"/> suppresses a status equal to the last one
  /// delivered: traffic that arrives more often than the polling interval would keep postponing the
  /// refresh forever and the host would stop receiving updates for a connected machine.
  ///
  /// Monotonic rather than wall-clock so an NTP correction or a manual clock change cannot stall the
  /// keep-alive and make a connected, idle machine look offline.
  /// </summary>
  public TimeSpan? TimeSinceLastDelivery {
    get
    {
      long timestamp;
      lock (_stateLock)
      {
        if (_lastDeliveredTimestamp is not { } recorded)
          return null;

        timestamp = recorded;
      }

      return _time.GetElapsedTime(timestamp, _time.GetTimestamp());
    }
  }

  /// <summary>
  /// Publishes <paramref name="status"/>, unless a newer status has already been requested or the same
  /// status was already delivered.
  /// </summary>
  /// <param name="status">The snapshot to deliver.</param>
  /// <param name="cancellationToken">
  /// A token tied to the <em>provider's lifetime</em>, not to the individual connection. Shutdown
  /// cancels it so a sink applying backpressure cannot keep <c>StopAsync</c> waiting; a token that is
  /// only cancelled on disconnect would leave shutdown blocked.
  /// </param>
  /// <returns>
  /// <see langword="true"/> when the status was delivered or deliberately suppressed (already delivered,
  /// or superseded by a newer one). <see langword="false"/> when it was not delivered and
  /// <see cref="NeedsRetry"/> now requests it.
  /// <para>
  /// A publisher whose session was cancelled answers <see langword="false"/> and does <em>not</em> ask
  /// for a retry, because retrying can never succeed; a provider should check <see cref="IsSessionDead"/>
  /// rather than retrying forever.
  /// </para>
  /// </returns>
  public ValueTask<bool> PublishAsync(MachineStatus status, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(status);
    return new ValueTask<bool>(PublishCoreAsync(status, cancellationToken));
  }

  /// <summary>
  /// Publishes an <see cref="MachineState.Offline"/> status for <see cref="MachineId"/>.
  /// </summary>
  /// <inheritdoc cref="PublishAsync" path="/returns"/>
  public ValueTask<bool> PublishOfflineAsync(CancellationToken cancellationToken = default) =>
    new(PublishCoreAsync(new MachineStatus { MachineId = MachineId, State = MachineState.Offline }, cancellationToken));

  /// <summary>
  /// Re-delivers <see cref="LastRequested"/> after a failed publication. Does nothing when nothing is
  /// pending, so it is safe to call unconditionally from a timer.
  /// </summary>
  /// <inheritdoc cref="PublishAsync" path="/returns"/>
  public async ValueTask<bool> RepublishAsync(CancellationToken cancellationToken = default)
  {
    MachineStatus? pending;
    long generation;
    lock (_stateLock)
    {
      // Mirrors NeedsRetry: a dead session reports nothing pending, so there is nothing to replay.
      if (_sessionToken.IsCancellationRequested || !_retryPending || _lastRequested is null)
        return true;

      pending = _lastRequested;
      generation = _newestRequested;
    }

    return await PublishCoreAsync(pending, cancellationToken, suppressDuplicates: false, expectedGeneration: generation)
      .ConfigureAwait(false);
  }

  /// <summary>
  /// Re-emits <see cref="LastRequested"/> even if the sink already received it. Use this from a timer to
  /// satisfy the contract that a real-time provider periodically refreshes its status while connected;
  /// <see cref="PublishAsync"/> would suppress an unchanged snapshot.
  /// </summary>
  /// <inheritdoc cref="PublishAsync" path="/returns"/>
  public ValueTask<bool> RefreshAsync(CancellationToken cancellationToken = default)
  {
    MachineStatus? current;
    long generation;
    lock (_stateLock)
    {
      current = _lastRequested;
      generation = _newestRequested;
    }

    return current is null
      ? new ValueTask<bool>(true)
      : new ValueTask<bool>(PublishCoreAsync(current, cancellationToken, suppressDuplicates: false, expectedGeneration: generation));
  }

  /// <summary>
  /// Clears cached state so a restart does not suppress the first status as a duplicate of the previous
  /// session's last one.
  /// </summary>
  public void Reset()
  {
    lock (_stateLock)
    {
      _lastPublished = null;
      _lastRequested = null;
      _lastDeliveredAt = null;
      _lastDeliveredTimestamp = null;
      _retryPending = false;
    }
  }

  /// <summary>
  /// Waits until no publication is in flight. Call this before tearing a session down, or before
  /// publishing <see cref="MachineState.Offline"/>, so an outstanding online status cannot be delivered
  /// after the offline transition.
  /// </summary>
  public ValueTask DrainAsync(CancellationToken cancellationToken = default)
  {
    TaskCompletionSource waiter;
    lock (_stateLock)
    {
      if (_inFlight == 0)
        return default;

      waiter = _idleSource ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    return new ValueTask(waiter.Task.WaitAsync(cancellationToken));
  }

  /// <param name="expectedGeneration">
  /// Set by the replay paths to the generation captured with the snapshot. The replay is rejected unless
  /// that generation is still the newest, so a retry cannot resurrect a snapshot a later request replaced.
  /// </param>
  async Task<bool> PublishCoreAsync(
    MachineStatus status,
    CancellationToken cancellationToken,
    bool suppressDuplicates = true,
    long? expectedGeneration = null)
  {
    // Request order is the order the sink must see. The generation and the state describing that request
    // are recorded together under one lock: a separate increment outside the lock let a caller paused
    // between the two steps rewind the newest-request marker to an older request and deliver a status
    // captured before a disconnect after the offline transition.
    long sequence;
    lock (_stateLock)
    {
      // A cancelled session is dead for good. Checked here, at registration, so a callback that was
      // dispatched before StopAsync and only reaches the publisher afterwards cannot deliver into a
      // replacement session that reused the provider's sink field.
      if (_sessionToken.IsCancellationRequested)
        return false;

      // A replay captured its snapshot and generation together. If anything was requested since, that
      // newer request owns the state now and the replay must not displace it.
      if (expectedGeneration is not null && expectedGeneration.Value != _newestRequested)
        return true;

      sequence = ++_newestRequested;
      _lastRequested = status;
      _retryPending = true;
      _inFlight++;
    }

    try
    {
      await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
      try
      {
        lock (_stateLock)
        {
          // The session may also have been cancelled while waiting, which retires this publisher just as
          // surely. Nothing can ever be delivered again, so the retry request taken at registration is
          // dropped: a provider that only looks at NeedsRetry would otherwise call RepublishAsync on a
          // timer forever.
          if (_sessionToken.IsCancellationRequested)
          {
            if (sequence == _newestRequested)
              _retryPending = false;

            return false;
          }

          // Superseded while queued: a newer request owns the transition now, and delivering this older
          // snapshot would move the host's view of the machine backwards.
          if (sequence != _newestRequested)
            return true;
        }

        MachineStatus? lastPublished;
        lock (_stateLock)
          lastPublished = _lastPublished;

        // Redundant-update suppression, decided from what the sink actually received rather than from
        // whatever the caller last remembered. Refresh bypasses it on purpose: a heartbeat must re-emit
        // an unchanged snapshot.
        if (suppressDuplicates && lastPublished is not null && lastPublished.Equals(status))
        {
          // Only the newest request may settle the retry flag; a newer request waiting behind the gate
          // has already asked for its own status to be retried, and clearing that here would silently
          // abandon a failed Offline delivery.
          lock (_stateLock)
          {
            if (sequence == _newestRequested)
              _retryPending = false;
          }

          return true;
        }

        var sink = _sinkProvider();

        // The selector reads the provider's fields, which a concurrent StopAsync/StartAsync pair rewrites.
        // Resolving it is not atomic with the guard above: the session can be cancelled and a replacement
        // session installed while the selector runs, in which case it handed back the *new* session's
        // sink. Re-checking here, before anything is invoked, closes that window; a cancellation after
        // this point can only retire the sink this publisher was already entitled to use.
        lock (_stateLock)
        {
          if (_sessionToken.IsCancellationRequested)
          {
            if (sequence == _newestRequested)
              _retryPending = false;

            return false;
          }
        }

        if (sink is null)
          return false;

        try
        {
          await sink.PublishAsync(status, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
          // Shutdown won this race. Leave the retry flag set: if the provider is restarted rather than
          // disposed, the next session must still deliver the status.
          return false;
        }
        catch (Exception ex)
        {
          _log?.Warn($"Status publication failed: {ex.Message}");
          return false;
        }

        // Only a publication that reached the sink commits the cache, and it always does: the cache must
        // mirror what the sink last received, otherwise a newer request equal to a stale cache would be
        // suppressed as a duplicate and leave the host showing a status that is no longer true. Clearing
        // the retry flag is the one thing that belongs to the newest request alone.
        lock (_stateLock)
        {
          _lastPublished = status;
          _lastDeliveredAt = _time.GetUtcNow().UtcDateTime;
          _lastDeliveredTimestamp = _time.GetTimestamp();
          if (sequence == _newestRequested)
            _retryPending = false;
        }

        return true;
      }
      finally
      {
        _gate.Release();
      }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      return false;
    }
    finally
    {
      lock (_stateLock)
      {
        if (--_inFlight == 0 && _idleSource is not null)
        {
          var waiter = _idleSource;
          _idleSource = null;
          waiter.TrySetResult();
        }
      }
    }
  }
}
