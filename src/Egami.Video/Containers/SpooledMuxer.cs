namespace Egami.Video.Containers;

/// <summary>
/// The asynchronous half of Egami's muxers (V11 Design Q3). A muxer writes synchronously, as it always did; the first
/// asynchronous call puts a <see cref="MuxSpool"/> in place of its output, and each asynchronous call then runs the
/// synchronous code into the spool and awaits the spool's drain. Synchronous calls after that reach the output through the
/// spool. A failed or cancelled asynchronous call that had started writing leaves the muxer refusing every further call,
/// as a cancelled job's muxer does.
/// </summary>
internal abstract class SpooledMuxer : IMuxer
{
    private MuxSpools? _spools;
    private bool _broken;
    private bool _completed;

    public abstract IReadOnlyList<TrackInfo> Tracks { get; }

    public void WritePacket(EncodedPacket packet)
    {
        ThrowIfBroken();
        MuxSpools? spools = _spools;
        if (spools is null)
        {
            Add(packet);
            return;
        }

        spools.EnterDirect();
        try
        {
            Add(packet);
        }
        finally
        {
            spools.ExitDirect();
        }
    }

    /// <summary>Writes a packet, refusing one whose time is beyond what the container's time base holds.</summary>
    private void Add(EncodedPacket packet)
    {
        try
        {
            Write(packet);
        }
        catch (OverflowException e)
        {
            throw new ArgumentException($"Track {packet.TrackNumber}'s packet at {packet.Timestamp} is beyond the times the container holds.", nameof(packet), e);
        }
    }

    public async ValueTask WritePacketAsync(EncodedPacket packet, CancellationToken cancellationToken = default)
    {
        ThrowIfBroken();
        cancellationToken.ThrowIfCancellationRequested();
        MuxSpools spools = await SpoolsAsync(cancellationToken).ConfigureAwait(false);
        long written = spools.Written;
        try
        {
            Add(packet);
        }
        catch when (spools.Written == written)
        {
            // Refused before anything was written: the muxer stays as it was.
            throw;
        }
        catch
        {
            _broken = true;
            throw;
        }

        try
        {
            await spools.DrainAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            throw;
        }
    }

    public void Finish()
    {
        ThrowIfBroken();
        if (_completed)
        {
            return;
        }

        MuxSpools? spools = _spools;
        if (spools is null)
        {
            Complete();
        }
        else
        {
            spools.EnterDirect();
            try
            {
                Complete();
            }
            finally
            {
                spools.ExitDirect();
            }
        }

        _completed = true;
    }

    public async ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfBroken();
        if (_completed)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        MuxSpools spools = await SpoolsAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await CompleteAsync(spools, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            throw;
        }

        _completed = true;
    }

    public void Dispose()
    {
        try
        {
            if (!_broken)
            {
                Finish();
            }
        }
        finally
        {
            Close();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_broken)
            {
                await FinishAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Close();
        }
    }

    /// <summary>Writes a packet: the muxer's <see cref="IMuxer.WritePacket"/>.</summary>
    protected abstract void Write(EncodedPacket packet);

    /// <summary>Finishes the file: the muxer's <see cref="IMuxer.Finish"/>. Called at most once to its end.</summary>
    protected abstract void Complete();

    /// <summary>Releases the output and what else the muxer holds, without finishing.</summary>
    protected abstract void Close();

    /// <summary>Puts spools in place of the muxer's outputs, with <see cref="MuxSpools.AddAsync"/>; called once.</summary>
    protected abstract ValueTask SpoolAsync(MuxSpools spools, CancellationToken cancellationToken);

    /// <summary>
    /// Finishes the file asynchronously. By default <see cref="Complete"/> writes into the spools, which are then written out;
    /// a muxer that reads its output back or copies a temporary file overrides it.
    /// </summary>
    protected virtual async ValueTask CompleteAsync(MuxSpools spools, CancellationToken cancellationToken)
    {
        Complete();
        await spools.FinishAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<MuxSpools> SpoolsAsync(CancellationToken cancellationToken)
    {
        if (_spools is { } spools)
        {
            return spools;
        }

        spools = new MuxSpools();
        try
        {
            await SpoolAsync(spools, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            throw;
        }

        _spools = spools;
        return spools;
    }

    private void ThrowIfBroken()
    {
        if (_broken)
        {
            throw new InvalidOperationException("An asynchronous call to the muxer failed or was cancelled; the output is part-written.");
        }
    }
}
