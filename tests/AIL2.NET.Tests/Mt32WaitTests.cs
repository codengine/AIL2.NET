using AIL2.Rendering;
using Xunit;

namespace AIL2.Tests;

/// <summary>Pins that the host ends each MT-32 wait and the driver stamps its later messages there.</summary>
public sealed class Mt32WaitTests
{
    /// <summary>A unit length other than the nominal one, so a stamp taken from the nominal length shows.</summary>
    private static readonly TimeSpan UnitLength = TimeSpan.FromMilliseconds(20);

    /// <summary>The driver start's waits reach the host as unit counts, and each message after one goes out at its end.</summary>
    [Fact]
    public void MessagesAfterAWaitGoOutWhereTheHostEndsIt()
    {
        var host = new PacedOutput(UnitLength);
        using var session = new AILSession(MusicProfile.Mt32, midiOutput: host);

        // MT32.INC: reset_synth waits 12 units after the reset and 4 after the channel map, init_synth 4 and 4.
        Assert.Equal([12, 4, 4, 4], host.Log.OfType<WaitEntry>().Take(4).Select(wait => wait.Units));
        AssertStampedAtEnds(host);
    }

    /// <summary>The renderer takes each wait's end from its MIDI observer and reports it.</summary>
    [Fact]
    public void TheRendererEndsWaitsWhereItsObserverDoes()
    {
        var host = new PacedOutput(UnitLength);
        var delays = new List<(TimeSpan Time, TimeSpan Duration)>();
        using var renderer = new AILRenderer(MusicProfile.Mt32, midiObserver: host);
        renderer.MidiDelay += (time, duration) => delays.Add((time, duration));

        // MT32.INC write_display waits 4 units after the text; the second text goes out at the first one's end.
        renderer.Session.WriteDisplay("RELICC");
        renderer.Session.WriteDisplay("AIL2");

        var waits = host.Log.OfType<WaitEntry>().TakeLast(2).Select(wait => (wait.Time, wait.End - wait.Time));
        Assert.Equal(waits, delays);
        AssertStampedAtEnds(host);
    }

    /// <summary>A host that ends a wait before its start breaks the contract, and the driver rejects it.</summary>
    [Fact]
    public void AWaitEndingBeforeItsStartIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => new AILSession(MusicProfile.Mt32, midiOutput: new PacedOutput(-UnitLength)));
    }

    /// <summary>Checks that each wait starts, and each message goes out, at the latest end the host returned.</summary>
    /// <param name="host">The host's log, all of it written at session time zero.</param>
    private static void AssertStampedAtEnds(PacedOutput host)
    {
        Assert.Contains(host.Log, entry => entry is WaitEntry);
        var end = TimeSpan.Zero;
        foreach (var entry in host.Log)
        {
            Assert.Equal(end, entry.Time);
            if (entry is WaitEntry wait)
            {
                end = wait.End;
            }
        }
    }

    /// <summary>One output call in the order the host received it.</summary>
    /// <param name="Time">The call's logical time.</param>
    private abstract record Entry(TimeSpan Time);

    /// <summary>A message the driver sent.</summary>
    /// <param name="Time">Its stamp.</param>
    private sealed record MessageEntry(TimeSpan Time) : Entry(Time);

    /// <summary>A wait the driver asked for and where the host ended it.</summary>
    /// <param name="Time">The wait's start.</param>
    /// <param name="Units">The units it waits.</param>
    /// <param name="End">The end the host returned.</param>
    private sealed record WaitEntry(TimeSpan Time, int Units, TimeSpan End) : Entry(Time);

    /// <summary>A host whose wait units each last <paramref name="unitLength" />.</summary>
    /// <param name="unitLength">The length of a unit; a negative one ends waits before they start.</param>
    private sealed class PacedOutput(TimeSpan unitLength) : IMidiOutput
    {
        /// <summary>Gets the calls in order.</summary>
        public List<Entry> Log { get; } = [];

        /// <inheritdoc />
        public void SendMessage(TimeSpan time, ReadOnlySpan<byte> message)
        {
            Log.Add(new MessageEntry(time));
        }

        /// <inheritdoc />
        public TimeSpan Wait(TimeSpan time, int units)
        {
            var end = time + (unitLength * units);
            Log.Add(new WaitEntry(time, units, end));
            return end;
        }
    }
}
