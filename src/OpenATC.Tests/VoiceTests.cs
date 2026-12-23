using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OpenATC.Server;
using OpenATC.Server.Services;
using OpenATC.Server.Voice;

namespace OpenATC.Tests;

internal sealed class FakeTts : ITtsProvider
{
    public BlockingCollection<(string Text, ControllerVoice Voice)> Spoken { get; } = [];
    public string Name => "Fake";
    public IReadOnlyList<string> InstalledVoices => ["fake"];

    /// <summary>Set to hold back everything after the first part of a transmission.</summary>
    public ManualResetEventSlim? RestMayFollow { get; set; }

    public IEnumerable<AudioClip>? Synthesize(string text, IEnumerable<ControllerVoice> voices)
    {
        if (text != "Radio check") Spoken.Add((text, voices.First()));
        return Parts();

        IEnumerable<AudioClip> Parts()
        {
            yield return new(new float[2205], 22050);
            if (RestMayFollow is not { } rest) yield break;
            if (!rest.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException();
            yield return new(new float[2205], 22050);
        }
    }
}

internal sealed class FakeAudio : IAudioOutput
{
    /// <summary>Whole transmissions.</summary>
    public BlockingCollection<AudioClip> Played { get; } = [];
    /// <summary>Parts, as soon as they arrive.</summary>
    public BlockingCollection<AudioClip> Heard { get; } = [];
    public IReadOnlyList<string> Devices => [];
    public async Task PlayAsync(IAsyncEnumerable<AudioClip> parts, CancellationToken cancellationToken)
    {
        var all = new List<AudioClip>();
        await foreach (var part in parts.WithCancellation(cancellationToken))
        {
            all.Add(part);
            Heard.Add(part, cancellationToken);
        }
        Played.Add(AudioClip.Join(all), cancellationToken);
    }
}

public sealed class RadioSpeechNormalizerTests
{
    [Theory]
    [InlineData("contact Warsaw Tower 118.305", "contact Warsaw Tower one one eight decimal three zero five")]
    [InlineData("contact Warsaw Ground 121.900.", "contact Warsaw Ground one two one decimal niner.")]
    [InlineData("runway 29, runway 05L, runway 9R", "runway two niner, runway zero five left, runway niner right")]
    [InlineData("hold short of runway 15/33", "hold short of runway one five three three")]
    [InlineData("climb FL360", "climb flight level three six zero")]
    [InlineData("climb flight level 90", "climb flight level niner zero")]
    [InlineData("QNH 1011, squawk 2341", "Q N H one zero one one, squawk two three four one")]
    [InlineData("squawk 7000", "squawk seven zero zero zero")]
    [InlineData("climb altitude 5000 feet", "climb altitude five thousand feet")]
    [InlineData("descend to 12,000 ft", "descend to one two thousand feet")]
    [InlineData("climb and maintain 4500", "climb and maintain four thousand five hundred")]
    [InlineData("800 feet above", "eight hundred feet above")]
    [InlineData("9000 feet", "nine thousand feet")]
    [InlineData("taxi via A1, C1, B3, KB, hold short of A", "taxi via Alpha one, Charlie one, Bravo three, Kilo Bravo, hold short of Alpha")]
    [InlineData("wind 280 degrees 9 knots", "wind two eight zero degrees niner knots")]
    [InlineData("wind 280°/8 kt", "wind two eight zero at eight knots")]
    [InlineData("wind 280/8", "wind two eight zero at eight")]
    [InlineData("traffic, 2 o'clock, 5 miles, A320, 1000 feet below", "traffic, two o'clock, five miles, A three twenty, one thousand feet below")]
    [InlineData("traffic, 11 o'clock, B738, B777", "traffic, eleven o'clock, Bravo seven three eight, Boeing seven seven seven")]
    [InlineData("A320neo on 2.5 mile final", "A three twenty neo on two decimal five mile final")]
    [InlineData("cleared to EDDF via SOXER7G", "cleared to Echo Delta Delta Foxtrot via Soxer seven Golf")]
    [InlineData("cleared ILS approach runway 33", "cleared I L S approach runway three three")]
    [InlineData("**Say again**, I have no plan. A vehicle is on the runway.", "Say again, I have no plan. A vehicle is on the runway.")]
    [InlineData("information B, time 1430Z", "information Bravo, time one four three zero Zulu")]
    [InlineData("HOLD POSITION", "hold Position")]
    [InlineData("taxi to stand 32", "taxi to stand three two")]
    public void SaysNumbersAndCodesTheIcaoWay(string written, string spoken) =>
        Assert.Equal(spoken, RadioSpeechNormalizer.Normalize(written, PhraseologyStyle.ICAO));

    [Theory]
    [InlineData("contact Kennedy Tower 119.1", "contact Kennedy Tower one one niner point one")]
    [InlineData("altimeter 29.92", "altimeter two niner niner two")]
    [InlineData("altimeter 30.05", "altimeter three zero zero five")]
    public void SaysPointInTheUnitedStates(string written, string spoken) =>
        Assert.Equal(spoken, RadioSpeechNormalizer.Normalize(written, PhraseologyStyle.FAA));

    [Theory]
    [InlineData("LOT 123", "LOT 123, taxi", "Lot one two three, taxi")]
    [InlineData("LOT123", "LOT 123, taxi", "Lot one two three, taxi")]
    [InlineData("DLH4AB", "DLH4AB, taxi", "Lufthansa four Alpha Bravo, taxi")]
    [InlineData("Speedbird 12L", "Speedbird 12L, runway 12L", "Speedbird one two Lima, runway one two left")]
    [InlineData("Wizz Air 3000", "Wizz Air 3000 climb 3000 feet", "Wizz Air three zero zero zero climb three thousand feet")]
    [InlineData("Ryanair 118 Heavy", "Ryanair 118 Heavy, roger", "Ryanair one one eight Heavy, roger")]
    [InlineData("SP-ABC", "SP-ABC, taxi", "Sierra Papa Alpha Bravo Charlie, taxi")]
    [InlineData("N123AB", "N123AB, taxi", "November one two three Alpha Bravo, taxi")]
    [InlineData(null, "RYR8AP, KLM 1023, stand by", "Ryanair eight Alpha Papa, K L M one zero two three, stand by")]
    public void SaysCallsigns(string? callsign, string written, string spoken) =>
        Assert.Equal(spoken, RadioSpeechNormalizer.Normalize(written, PhraseologyStyle.ICAO, callsign));
}

public sealed class VhfRadioFilterTests
{
    private const int Rate = 22050;

    private static AudioClip Tone(double hz) =>
        new([.. Enumerable.Range(0, Rate).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / Rate)))], Rate);

    private static AudioClip Transmission(params AudioClip[] voice) => AudioClip.Join([.. VhfRadioFilter.Transmission(voice, new Random(1))]);

    /// <summary>Loudness of one frequency, in the middle of the transmission.</summary>
    private static double Level(AudioClip clip, double hz)
    {
        var part = clip.Samples.AsSpan(Rate / 2, Rate / 4);
        double re = 0, im = 0;
        for (var i = 0; i < part.Length; i++)
        {
            re += part[i] * Math.Cos(2 * Math.PI * hz * i / Rate);
            im += part[i] * Math.Sin(2 * Math.PI * hz * i / Rate);
        }
        return 2 * Math.Sqrt(re * re + im * im) / part.Length;
    }

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    [Fact]
    public void KeepsOnlyTheVoiceBand()
    {
        // Both tones together, so the gain control treats them alike.
        double Kept(double hz)
        {
            var mix = new AudioClip([.. Tone(1000).Samples.Zip(Tone(hz).Samples, (a, b) => a + b)], Rate);
            var heard = Transmission(mix);
            return 20 * Math.Log10(Level(heard, hz) / Level(heard, 1000));
        }

        Assert.InRange(Kept(2000), -3, 3);
        Assert.True(Kept(100) < -30, $"100 Hz: {Kept(100):0} dB");
        Assert.True(Kept(6000) < -20, $"6 kHz: {Kept(6000):0} dB");
    }

    [Fact]
    public void FramesTheVoiceWithClickHissAndSquelchTail()
    {
        var heard = Transmission(Tone(1000));
        var s = heard.Samples.AsSpan();
        Assert.Equal(Rate + Rate * (120 + 80 + 40) / 1000, s.Length, 3.0);
        Assert.All(heard.Samples, x => Assert.InRange(x, -1, 1));

        var click = Rms(s[..(Rate * 3 / 1000)]);
        var hiss = Rms(s[(Rate * 60 / 1000)..(Rate * 110 / 1000)]);
        var voice = Rms(s[(Rate / 2)..(Rate * 3 / 4)]);
        var tail = Rms(s[^(Rate * 30 / 1000)..]);
        Assert.True(click > 10 * hiss && voice > 30 * hiss && tail > 5 * hiss && hiss > 0, $"{click} {hiss} {voice} {tail}");
    }

    [Fact]
    public void PartsJoinWithoutASeam()
    {
        var whole = Tone(1000).Samples;
        // Uneven parts, cut in the middle of a wave.
        var joined = Transmission(new(whole[..7001], Rate), new(whole[7001..15013], Rate), new(whole[15013..], Rate));
        var once = Transmission(Tone(1000));
        Assert.Equal(once.Samples.Length, joined.Samples.Length);
        // Loudness is evened out for each part, which moves it by a fraction of a decibel. A click would be ten times this.
        Assert.InRange(once.Samples.Zip(joined.Samples, (a, b) => Math.Abs(a - b)).Max(), 0, 0.05f);
        Assert.Empty(VhfRadioFilter.Transmission([]));
    }

    [Fact]
    public void QuietAndLoudVoicesComeOutAlike()
    {
        var quiet = new AudioClip([.. Tone(1000).Samples.Select(x => x * 0.05f)], Rate);
        Assert.Equal(Level(Transmission(Tone(1000)), 1000), Level(Transmission(quiet), 1000), 0.02);
        Assert.All(Transmission(new AudioClip(new float[100], Rate)).Samples, x => Assert.True(float.IsFinite(x)));
    }
}

public sealed class VoiceCatalogTests
{
    private readonly VoiceCatalog _catalog = VoiceCatalog.Load();
    private static readonly ControllerRole[] Positions = [ControllerRole.Delivery, ControllerRole.Ground, ControllerRole.Tower, ControllerRole.Departure, ControllerRole.Center, ControllerRole.Approach];

    [Theory]
    [InlineData("KJFK", "en_US")]
    [InlineData("CYYZ", "en_US")]
    [InlineData("EPWA", "pl_PL")]
    [InlineData("LFPG", "en_GB")]
    [InlineData(null, "en_GB")]
    public void AccentFollowsTheAirport(string? airport, string voice) =>
        Assert.Contains(voice, _catalog.For(ControllerRole.Ground, airport, regionalAccents: true).First().Model);

    [Theory]
    [InlineData("KJFK")]
    [InlineData("EPWA")]
    [InlineData("EDDF")]
    [InlineData("EGLL")]
    public void EveryPositionIsADifferentPerson(string airport) =>
        Assert.Equal(Positions.Length, Positions.Select(p => _catalog.For(p, airport, true).First()).Distinct().Count());

    [Fact]
    public void FallsBackToBritishVoices()
    {
        Assert.Contains("en_GB", _catalog.For(ControllerRole.Tower, "EPWA", true).ElementAt(1).Model);
        Assert.Contains("en_GB", _catalog.For(ControllerRole.Tower, "EPWA", regionalAccents: false).First().Model);
        Assert.Contains("en_US", _catalog.For(ControllerRole.Tower, "KJFK", regionalAccents: false).First().Model);
        Assert.NotEmpty(_catalog.For(ControllerRole.Unknown, null, true));
    }

    [Fact]
    public void ForeignVoiceIsSwitchedToEnglishOnce()
    {
        var folder = Directory.CreateTempSubdirectory("openatc-voice").FullName;
        try
        {
            var model = Path.Combine(folder, "voice.onnx");
            var tokens = Path.Combine(folder, "tokens.txt");
            File.WriteAllBytes(model, [1, 2, .. "\n\u0005voice\u0012\u0002pl"u8, 9, .. "\n\u0005voice\u0012\u0002pl"u8]);
            File.WriteAllText(tokens, "  3\nr 7\nɹ 8\nː 9\nt 10\n");
            var accent = new VoiceAccent("pl", new() { ["ɹ"] = "r", ["ː"] = "" });

            for (var i = 0; i < 2; i++)
            {
                Assert.Equal("  3\nr 7\nɹ 7\nt 10\n", File.ReadAllText(EnglishAccent.Prepare(model, tokens, accent)));
                Assert.Equal([1, 2, .. "\n\u0005voice\u0012\u0002en"u8, 9, .. "\n\u0005voice\u0012\u0002en"u8], File.ReadAllBytes(model));
            }

            File.WriteAllText(model, "no language");
            File.Delete(Path.Combine(folder, "tokens.english.txt"));
            Assert.Throws<InvalidDataException>(() => EnglishAccent.Prepare(model, tokens, accent));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed class PhraseTests
{
    [Fact]
    public void LongTransmissionsAreReadInShortPhrasesWithoutLosingAWord()
    {
        const string clearance = "Lot one two three, cleared to Frankfurt, runway two niner, climb altitude five thousand feet, squawk two three four one.";
        var phrases = PiperTts.Phrases(clearance);
        // The callsign goes first by itself, so that it is on the air while the rest is made.
        Assert.Equal(["Lot one two three,", "cleared to Frankfurt, runway two niner,"], phrases[..2]);
        Assert.Equal(clearance, string.Join(' ', phrases));

        var endless = string.Join(' ', Enumerable.Repeat("niner", 60));
        Assert.Equal(endless, string.Join(' ', PiperTts.Phrases(endless)));
        Assert.All(PiperTts.Phrases(endless), p => Assert.True(p.Length <= 60));
        Assert.Empty(PiperTts.Phrases(""));
    }
}

public sealed class QueuedWaveTests
{
    [Fact]
    public void PlaysPartsBackToBackWaitsForLateOnesAndEnds()
    {
        static AudioClip Part(params float[] samples) => new(samples, 22050);
        var wave = new QueuedWave(22050);
        var buffer = new byte[8];
        short[] Heard(int bytes)
        {
            Array.Fill(buffer, (byte)7);
            Assert.Equal(bytes, wave.Read(buffer, 0, buffer.Length));
            return [.. Enumerable.Range(0, bytes / 2).Select(i => BitConverter.ToInt16(buffer, i * 2))];
        }

        const short full = short.MaxValue;
        wave.Add(Part(1, 1, 1), 1);
        wave.Add(Part(-1, -1), 1);
        Assert.Equal([full, full, full, -full], Heard(8));
        Assert.Equal([-full, 0, 0, 0], Heard(8));
        // Nothing has been added in time, which is a pause and not the end.
        Assert.Equal([0, 0, 0, 0], Heard(8));
        wave.Add(Part(1), 1);
        wave.Complete();
        Assert.Equal([full], Heard(2));
        Assert.Empty(Heard(0));
    }
}

public sealed class RadioVoiceTests
{
    private readonly FakeSim _sim = new();
    private readonly AtcStateMachine _atc;
    private readonly FakeTts _tts = new();
    private readonly FakeAudio _audio = new();
    private readonly RadioVoice _voice;

    public RadioVoiceTests()
    {
        _atc = _sim.StateMachine();
        _voice = new(_atc, _sim.Airports, VoiceCatalog.Load(), [_tts], _audio, new OpenAtcOptions(), NullLogger<RadioVoice>.Instance);
    }

    private static string Event(string type, string data) => $$$"""{"id":"e","type":"session.{{{type}}}","data":{"sessionID":"s1",{{{data}}}}}""";

    [Fact]
    public void HandoffIsSpokenByTheControllerStillTuned()
    {
        _atc.Apply(new AtcUpdate { Controller = "Warsaw Delivery", Origin = "EPWA", Callsign = "LOT 123" });
        Assert.Equal(ControllerRole.Delivery, _voice.CurrentSpeaker().Role);
        Assert.True(_atc.Apply(new AtcUpdate { HandoffController = "Warsaw Ground", HandoffFrequencyMhz = 121.905 }).Applied);

        var speaker = _voice.CurrentSpeaker();
        Assert.Equal((RadioStatus.WRONG_PREVIOUS, ControllerRole.Delivery, "EPWA", "LOT 123"), (speaker.Status, speaker.Role, speaker.Airport, speaker.Callsign));
        _sim.TuneCom1(121_905);
        Assert.Equal(ControllerRole.Ground, _voice.CurrentSpeaker().Role);
    }

    [Fact]
    public async Task PlaysRepliesInOrderAndStaticWhenNobodyAnswers()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await _voice.StartAsync(stop.Token);
        var tower = new Speaker(RadioStatus.OK, ControllerRole.Tower, "KJFK", PhraseologyStyle.FAA, null);

        Assert.True(_voice.Transmit("runway 9R, line up and wait", tower));
        Assert.True(_voice.Transmit("[static - no response on 122.800]", tower with { Status = RadioStatus.NO_RESPONSE }));
        Assert.False(_voice.Transmit("ATC is unavailable.", tower with { Status = RadioStatus.SIM_DISCONNECTED }));
        Assert.False(_voice.Transmit(" ", tower));

        _audio.Played.Take(stop.Token);
        Assert.Equal(0.6, _audio.Played.Take(stop.Token).Duration.TotalSeconds, 0.01);
        var (text, voice) = Assert.Single(_tts.Spoken);
        Assert.Equal("runway niner right, line up and wait", text);
        Assert.Contains("en_US", voice.Model);
        await _voice.StopAsync(stop.Token);
    }

    [Fact]
    public async Task StartsPlayingWhileTheRestIsStillBeingMade()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var rest = _tts.RestMayFollow = new();
        var speaking = _voice.SpeakAsync("LOT 123, taxi via A", new(RadioStatus.OK, ControllerRole.Ground, "EPWA", PhraseologyStyle.ICAO, null), stop.Token);

        _audio.Heard.Take(stop.Token);
        Assert.False(speaking.IsCompleted);
        Assert.Empty(_audio.Played);
        rest.Set();
        Assert.True(await speaking);
        // Lead-in, two parts of a tenth of a second, and the squelch tail.
        Assert.Equal(0.12 + 0.2 + 0.12, _audio.Played.Take(stop.Token).Duration.TotalSeconds, 0.01);
    }

    [Fact]
    public async Task AVoiceThatBreaksDownDoesNotStopTheNextCall()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var voice = new RadioVoice(_atc, _sim.Airports, VoiceCatalog.Load(), [new BrokenTts()], _audio, new OpenAtcOptions(), NullLogger<RadioVoice>.Instance);
        await voice.StartAsync(stop.Token);
        var tower = new Speaker(RadioStatus.OK, ControllerRole.Tower, "EPWA", PhraseologyStyle.ICAO, null);
        voice.Transmit("LOT 123, line up", tower);
        voice.Transmit("[static]", tower);
        Assert.Equal(0.6, _audio.Played.Take(stop.Token).Duration.TotalSeconds, 0.01);
        await voice.StopAsync(stop.Token);
    }

    private sealed class BrokenTts : ITtsProvider
    {
        public string Name => "Broken";
        public IReadOnlyList<string> InstalledVoices => [];
        public IEnumerable<AudioClip>? Synthesize(string text, IEnumerable<ControllerVoice> voices) => throw new InvalidOperationException("broken");
    }

    [Fact]
    public void AReplyHandedOverTwiceIsSpokenOnce()
    {
        _atc.Apply(new AtcUpdate { Controller = "Warsaw Delivery" });
        var clock = new ManualClock();
        var replies = new HandedOverReplies(_voice, clock);
        var queued = 0;
        void Speak(string text, int expected)
        {
            Assert.True(replies.Speak(text));
            queued += expected;
            Assert.Equal(queued, _voice.Waiting);
        }

        Speak("LOT 123, start-up approved.", 1);
        Speak("LOT 123 start-up approved", 0);
        Speak("LOT 123, contact Ground 121.905", 1);
        // "Say again": the pilot called in between, so the same words are due once more.
        replies.PilotCalled();
        Speak("LOT 123, contact Ground 121.905", 1);
        Speak("LOT 123, contact Ground 121.905", 0);
        clock.Now += TimeSpan.FromMinutes(2);
        Speak("LOT 123, contact Ground 121.905", 1);
        Assert.False(replies.Speak(" "));
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(0, 2, 4)]
    [InlineData(1, 1, 1)]
    public void ThreadsAreConfigurable(int configured, int least, int most) =>
        Assert.InRange(new VoiceOptions { Threads = configured }.ThreadsToUse, least, most);

    [Fact]
    public void ReadsOnlyTheFinalReplyOfTheAtcAgent()
    {
        var speakers = new Queue<ControllerRole>([ControllerRole.Delivery, ControllerRole.Ground]);
        var reader = new ReplyReader(() => _voice.CurrentSpeaker() with { Role = speakers.Dequeue() });

        Assert.Null(reader.Read("""{"type":"server.connected","data":{"stream":"x"}}"""));
        Assert.Null(reader.Read(Event("step.started", "\"agent\":\"atc\"")));
        Assert.Null(reader.Read(Event("text.ended", "\"text\":\"Let me check.\"")));
        Assert.Null(reader.Read(Event("step.ended", "\"finish\":\"tool-calls\"")));
        Assert.Null(reader.Read(Event("step.started", "\"agent\":\"atc\"")));
        Assert.Null(reader.Read(Event("text.ended", "\"text\":\"Taxi via A.\"")));
        var reply = reader.Read(Event("step.ended", "\"finish\":\"stop\""));
        Assert.Equal(("Taxi via A.", ControllerRole.Ground), (reply!.Value.Text, reply.Value.Speaker.Role));
        // Ended means ended: nothing is spoken twice.
        Assert.Null(reader.Read(Event("step.ended", "\"finish\":\"stop\"")));
    }

    [Fact]
    public void ReadsATransmissionWrittenBesideTheLastToolCallAndIgnoresOtherAgents()
    {
        var reader = new ReplyReader(_voice.CurrentSpeaker);
        reader.Read(Event("step.started", "\"agent\":\"atc\""));
        reader.Read(Event("text.ended", "\"text\":\"Cleared to land.\""));
        reader.Read(Event("step.ended", "\"finish\":\"tool-calls\""));
        reader.Read(Event("step.started", "\"agent\":\"atc\""));
        Assert.Equal("Cleared to land.", reader.Read(Event("step.ended", "\"finish\":\"stop\""))?.Text);

        reader.Read(Event("step.started", "\"agent\":\"build\""));
        reader.Read(Event("text.ended", "\"text\":\"Here is your code.\""));
        Assert.Null(reader.Read(Event("step.ended", "\"finish\":\"stop\"")));
    }
}
