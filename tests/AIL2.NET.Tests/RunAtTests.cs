using AIL2.Formats;
using AIL2.Parity;
using Xunit;

namespace AIL2.Tests;

/// <summary>Pins calls a host makes at a logical time past the session's, without the services due by then.</summary>
public sealed class RunAtTests
{
    /// <summary>The 121st music service's deadline, which an advance to it runs.</summary>
    private static readonly TimeSpan Start = TimeSpan.FromTicks(121 * 83330L);

    /// <summary>
    ///     A call time past the MIDI-effect grid point 10,100,000 and before the next music service at 10,166,260, so an
    ///     advance from <see cref="Start" /> to it runs no service.
    /// </summary>
    private static readonly TimeSpan CallTime = TimeSpan.FromTicks(10_120_000);

    /// <summary>Where the comparisons stop, after every block, wait and effect service the calls start.</summary>
    private static readonly TimeSpan End = TimeSpan.FromMilliseconds(1300);

    /// <summary>A note on channel 1 with a program the authored banks define for every profile.</summary>
    private static readonly byte[][] Note = [[0xc1, 68], [0x91, 60, 100]];

    /// <summary>A call's FM writes carry its time, as after an advance to it.</summary>
    [Fact]
    public void FmOutputCarriesTheCallTime()
    {
        AssertCallMatchesAdvance(trace => WithBank(new AILSession(MusicProfile.AdLib, oplOutput: trace), MusicProfile.AdLib),
            PlayNote);
    }

    /// <summary>A call's MT-32 messages and waits start at its time and its pacing carries into later output.</summary>
    [Fact]
    public void Mt32PacingCountsFromTheCall()
    {
        // No bank: its uploads' waits would run past the call and stamp both sessions alike.
        AssertCallMatchesAdvance(trace => new AILSession(MusicProfile.Mt32, midiOutput: trace),
            session =>
            {
                session.WriteDisplay("RELICC");
                PlayNote(session);
            });
    }

    /// <summary>A call's speaker writes carry its time.</summary>
    [Fact]
    public void SpeakerOutputCarriesTheCallTime()
    {
        AssertCallMatchesAdvance(trace => new AILSession(MusicProfile.PcSpeaker, speakerOutput: trace), PlayNote);
    }

    /// <summary>A sample a call starts begins at its time and completes its blocks counted from it.</summary>
    [Fact]
    public void SampleBlocksCountFromTheCall()
    {
        AssertCallMatchesAdvance(trace => new AILSession(digitalProfile: DigitalProfile.SoundBlasterPro, sampleOutput: trace),
            session => session.CreateSample(TwoBlocks()).Play());
    }

    /// <summary>
    ///     Calls that pause, resume and stop a sample carry their times, and the paused block's remainder counts from the
    ///     pause's call, as after advances to them.
    /// </summary>
    [Fact]
    public void SampleControlsCarryTheCallTimes()
    {
        var called = new Trace();
        var advanced = new Trace();
        using var callSession = new AILSession(digitalProfile: DigitalProfile.SoundBlasterPro, sampleOutput: called);
        using var advanceSession = new AILSession(digitalProfile: DigitalProfile.SoundBlasterPro, sampleOutput: advanced);
        callSession.AdvanceTo(Start);
        advanceSession.AdvanceTo(Start);
        var callSample = callSession.CreateSample(TwoBlocks());
        var advanceSample = advanceSession.CreateSample(TwoBlocks());
        callSample.Play();
        advanceSample.Play();
        var calledFrom = called.Events.Count;
        var advancedFrom = advanced.Events.Count;

        // The first block ends 45 ms after the start, so it is paused with 41.3 ms left. The resumed block ends 41.3 ms
        // after the resume, before the advance to 1,090 ms; the stop comes while the second block plays.
        var resume = CallTime + TimeSpan.FromMilliseconds(30);
        var stop = TimeSpan.FromMilliseconds(1100);
        Control(CallTime, callSample.Pause, advanceSample.Pause);
        Control(resume, callSample.Resume, advanceSample.Resume);
        callSession.AdvanceTo(TimeSpan.FromMilliseconds(1090));
        Control(stop, callSample.Stop, advanceSample.Stop);
        callSession.AdvanceTo(End);
        advanceSession.AdvanceTo(End);

        var expected = advanced.Events.Skip(advancedFrom).ToList();
        Assert.Contains(expected, item => item.Kind == "sample");
        Assert.Equal(expected, called.Events.Skip(calledFrom).ToList());
        return;

        void Control(TimeSpan time, Action call, Action advanceCall)
        {
            callSession.RunAt(time, call);
            advanceSession.AdvanceTo(time);
            advanceCall();
        }
    }

    /// <summary>
    ///     A call past a block's end that pauses the sample leaves nothing of the block, so the block ends at the resume
    ///     instead of before the session's time.
    /// </summary>
    [Fact]
    public void APausePastABlockEndEndsTheBlockAtTheResume()
    {
        var trace = new Trace();
        using var session = new AILSession(digitalProfile: DigitalProfile.SoundBlasterPro, sampleOutput: trace);
        session.AdvanceTo(Start);
        var sample = session.CreateSample(TwoBlocks());
        sample.Play();

        // The first block ends 45 ms after the start.
        session.RunAt(Start + TimeSpan.FromMilliseconds(60), sample.Pause);
        var resume = Start + TimeSpan.FromMilliseconds(100);
        session.AdvanceTo(resume);
        var before = trace.Events.Count;
        sample.Resume();
        session.AdvanceTo(End);

        var after = trace.Events.Skip(before).ToList();
        Assert.All(after, item => Assert.True(item.Ticks >= resume.Ticks, $"An event after the resume was stamped {item.Ticks}."));
        Assert.Equal(resume.Ticks, after.First(item => item.Kind == "sample").Ticks);
    }

    /// <summary>
    ///     An effect a call starts after the running effects' service has come due leaves their service where it was:
    ///     a playing effect ends as it does without the call.
    /// </summary>
    [Fact]
    public void ACallPastADueEffectServiceKeepsTheRunningEffects()
    {
        var called = new Trace();
        var plain = new Trace();
        using var callSession = new AILSession(MusicProfile.Mt32, midiOutput: called);
        using var plainSession = new AILSession(MusicProfile.Mt32, midiOutput: plain);
        foreach (var session in new[] { callSession, plainSession })
        {
            session.AdvanceTo(Start);
            session.PlayEffect(68, 60, 100, 64, TimeSpan.FromMilliseconds(20));
        }

        var plainFrom = plain.Events.Count;
        var callFrom = called.Events.Count;

        // The running effects' service is due at 10,100,000, before the call.
        callSession.RunAt(CallTime, () => callSession.PlayEffect(69, 64, 100, 64, TimeSpan.FromMilliseconds(20)));
        var afterCall = called.Events.Count;
        Assert.NotEqual(callFrom, afterCall);
        callSession.AdvanceTo(End);
        plainSession.AdvanceTo(End);

        // The first output after the call is the running effect's end.
        var expected = plain.Events.Skip(plainFrom).ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(expected[0].Ticks, called.Events.Skip(afterCall).First().Ticks);
    }

    /// <summary>A MIDI effect a call starts takes the service grid after the call, not after the session's time.</summary>
    [Fact]
    public void EffectServiceCountsFromTheCall()
    {
        AssertCallMatchesAdvance(trace => new AILSession(MusicProfile.Mt32, midiOutput: trace),
            session => session.PlayEffect(68, 60, 100, 64, TimeSpan.FromMilliseconds(20)));
    }

    /// <summary>
    ///     The call runs no service due by its time and leaves the session's time; those services run at the next advance
    ///     at their own deadlines, before the call's stamp.
    /// </summary>
    [Fact]
    public void DueServicesWaitForTheNextAdvance()
    {
        var trace = new Trace();
        using var session = new AILSession(MusicProfile.Mt32, midiOutput: trace);
        using var sequence = session.CreateSequence(XmidiFile.Load(Fixtures.Xmi(
            [0xc1, 68, 0x91, 60, 100, 50, 2, 0x91, 64, 100, 5, 8, 0xff, 0x2f, 0])));
        session.AdvanceTo(Start);
        sequence.Start();
        var later = Start + TimeSpan.FromMilliseconds(100);
        var before = trace.Events.Count;

        session.RunAt(later, () => session.SendChannelMessage(0xb1, 7, 100));

        Assert.Equal(Start, session.Time);
        var call = trace.Events.Skip(before).ToList();
        Assert.NotEmpty(call);
        Assert.All(call, item => Assert.Equal(later.Ticks, item.Ticks));
        var afterCall = trace.Events.Count;
        session.AdvanceTo(later);
        var services = trace.Events.Skip(afterCall).ToList();
        Assert.NotEmpty(services);
        Assert.True(services[0].Ticks < later.Ticks, $"The first due service was stamped {services[0].Ticks}.");
    }

    /// <summary>A call before the session's time, a null call and a call that advances are rejected.</summary>
    [Fact]
    public void RejectsBackwardTimeNullCallsAndAdvancing()
    {
        using var session = new AILSession(MusicProfile.Mt32, midiOutput: new Trace());
        session.AdvanceTo(Start);

        Assert.Throws<ArgumentOutOfRangeException>(() => session.RunAt(Start - TimeSpan.FromTicks(1), static () => { }));
        Assert.Throws<ArgumentNullException>(() => session.RunAt(CallTime, null!));
        Assert.Throws<InvalidOperationException>(() => session.RunAt(CallTime, () => session.AdvanceTo(CallTime)));
        Assert.Throws<InvalidOperationException>(() => session.RunAt(CallTime, () => session.RunAt(CallTime, static () => { })));
        Assert.Equal(Start, session.Time);
    }

    /// <summary>A call from inside an advance, such as from a trigger, is rejected, and the advance reports it.</summary>
    [Fact]
    public void RejectsCallsFromInsideAnAdvance()
    {
        using var session = WithBank(new AILSession(MusicProfile.AdLib, oplOutput: new Trace()), MusicProfile.AdLib);
        using var sequence = session.CreateSequence(XmidiFile.Load(Fixtures.Xmi(
            [0xc1, 68, 0x91, 60, 100, 50, 2, 0xb1, 119, 23, 0x91, 64, 100, 5, 8, 0xff, 0x2f, 0])));
        session.Trigger += (_, _) => session.RunAt(session.Time, static () => { });
        sequence.Start();

        Assert.Throws<InvalidOperationException>(() => session.AdvanceTo(End));
    }

    /// <summary>
    ///     Runs the call through <see cref="AILSession.RunAt" /> on one session and after an advance to the call's time on
    ///     another, then compares everything both emit from the call to <see cref="End" />.
    /// </summary>
    /// <param name="create">Creates a session on the given trace.</param>
    /// <param name="call">The session operations of the call.</param>
    private static void AssertCallMatchesAdvance(Func<Trace, AILSession> create, Action<AILSession> call)
    {
        var called = new Trace();
        var advanced = new Trace();
        using var callSession = create(called);
        using var advanceSession = create(advanced);
        callSession.AdvanceTo(Start);
        advanceSession.AdvanceTo(Start);
        var calledFrom = called.Events.Count;
        var advancedFrom = advanced.Events.Count;

        callSession.RunAt(CallTime, () => call(callSession));
        Assert.Equal(Start, callSession.Time);
        advanceSession.AdvanceTo(CallTime);
        call(advanceSession);
        callSession.AdvanceTo(End);
        advanceSession.AdvanceTo(End);

        var expected = advanced.Events.Skip(advancedFrom).ToList();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, called.Events.Skip(calledFrom).ToList());
    }

    /// <summary>Gives a VOC sample of two blocks of 1,000 silent frames at 22,222 Hz, 45 ms each.</summary>
    /// <returns>The loaded sample.</returns>
    private static VocFile TwoBlocks()
    {
        var block = new byte[1002];
        block[0] = 211;
        block.AsSpan(2).Fill(0x80);
        return VocFile.Load(Fixtures.Voc((1, block), (1, block), (0, [])));
    }

    /// <summary>Sends <see cref="Note" />.</summary>
    /// <param name="session">The session to send it to.</param>
    private static void PlayNote(AILSession session)
    {
        foreach (var message in Note)
        {
            session.SendChannelMessage(message[0], message[1], message.Length > 2 ? message[2] : (byte)0);
        }
    }

    /// <summary>Preloads the authored bank of a profile.</summary>
    /// <param name="session">The new session.</param>
    /// <param name="profile">The profile whose bank it loads.</param>
    /// <returns>The session.</returns>
    private static AILSession WithBank(AILSession session, MusicProfile profile)
    {
        session.LoadTimbreBank(Fixtures.Bank(profile));
        return session;
    }
}
