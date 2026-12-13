using System.Text.RegularExpressions;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Satellites
{
  internal class SignalParamsResolver
  {
    private const double AudioSampleRate = 48000;

    public static SignalParams? Resolve(SatnogsDbTransmitter tx)
    {
      if (tx == null) return null;

      // Ordered resolution layers, highest priority first. Each layer is a partial GrSatsInfo. manual (the
      // override file) is authoritative; je9pel (mined from the JE9PEL Mode text) fills gaps below the curated
      // satyaml layer; satnogs is the base DB. The value fields below take the first layer that supplies a
      // non-null value (Field); modulation and framing instead give manual priority and then classify the
      // remaining sources as a single string (see ResolveModulation/ResolveFraming).
      // the JE9PEL Mode text is per-satellite, not per-transmitter, so it is ambiguous once a satellite
      // carries more than one transmitter — skip that layer entirely in the multi-transmitter case
      var je9pel = tx.Satellite?.Transmitters.Count > 1 ? null : Je9pelParser.BuildJe9pelLayer(tx);
      var layers = new List<GrSatsInfo?> { tx.manual, tx.gr_sats, je9pel, BuildSatnogsLayer(tx) };

      // Baud: prefer the curated satyaml baudrate, then the SatNOGS DB field,
      // then a token parsed from the description (e.g. "GMSK 9k6")
      double baud = Field(layers, l => l.baudrate) ?? 0;

      Modulation mod = ResolveModulation(tx, je9pel);
      Framing framing = ResolveFraming(tx, je9pel);

      double? devOverride = mod == Modulation.GMSK ? null : Field(layers, l => l.deviation);
      // AFSK (Bell-202 audio subcarrier over FM, e.g. 1k2 telemetry): the demod's "deviation" is the audio tone
      // half-spacing (1200/2200 → 500 Hz), NOT the RF-FM deviation the DB/je9pel layers report. Pin the Bell-202
      // value (the universal 1200 Bd amateur standard, and gr-satellites' curated value); the audio subcarrier
      // centre (AfCarrier below) is pinned to 1700 Hz the same way.
      if (mod == Modulation.AFSK) devOverride = 500;

      // Differential (PSK only): taken from the satyaml precoding — unlike the DB's unreliable
      // BPSK/DBPSK labels, satyaml states it explicitly (e.g. ASRTU-1 "precoding: differential").
      // Default to coherent: every off-air PSK signal in the corpus (TEVEL2-1, Eaglet-1) is coherent,
      // so we resolve coherent unless precoding explicitly says "differential".
      bool? differential = null;
      if (mod == Modulation.BPSK || mod == Modulation.QPSK)
      {
        string? precoding = Field(layers, l => l.precoding);
        differential = precoding != null && precoding.Contains("differential", StringComparison.OrdinalIgnoreCase);
      }

      var sp = new SignalParams(baud, mod, framing, AudioSampleRate, devOverride)
      {
        Manchester = IsManchester(tx.manual?.modulation, tx.gr_sats?.modulation, tx.description),
        Differential = differential,
        RsBasis = Field(layers, l => l.rs_basis),
        FrameSize = Field(layers, l => l.frame_size),
        // Bell-202 audio subcarrier centre; only AFSK consumes it (1700 Hz standard for 1200 Bd telemetry).
        AfCarrier = mod == Modulation.AFSK ? 1700 : null
      };
      // CCSDS carry-through facts (block variant, scrambler, precoding, convolutional, interleaving) are a
      // satyaml concept expressed as structured fields, so they resolve over the structured layers only —
      // manual over gr_sats. The base satnogs/je9pel layers store only raw DB text and must never be scanned
      // for these tokens, so they are excluded here. With no manual override present this is byte-identical
      // to reading gr_sats alone (the P1 safety property).
      return framing == Framing.CCSDS
        ? ApplyCcsdsOptions(sp, new List<GrSatsInfo?> { tx.manual, tx.gr_sats })
        : sp;
    }


    // Wrap today's SatNOGS DB fields into a GrSatsInfo so the base case is just "the lowest layer",
    // keeping Resolve a single uniform loop. The DB carries no deviation/precoding/RS, so those stay null.
    // modulation/framing hold the raw DB free text (not a pre-classified enum name): the field resolver
    // runs the shared extractors on every layer uniformly, and keeping the raw text avoids a lossy enum
    // round-trip (e.g. ExtractFraming("AX100RS") would collapse to AX100ASM).
    private static GrSatsInfo BuildSatnogsLayer(SatnogsDbTransmitter tx)
    {
      string freeText = $"{tx.description} {tx.mode} {tx.DownlinkMode}";
      return new GrSatsInfo
      {
        baudrate = (double?)tx.baud ?? ParseBaud(tx.description),
        modulation = freeText,
        framing = freeText
      };
    }

    // first non-null value of a value-type field across the layers (null layers skipped)
    private static T? Field<T>(IEnumerable<GrSatsInfo?> layers, Func<GrSatsInfo, T?> selector) where T : struct
    {
      foreach (var layer in layers)
        if (layer != null && selector(layer) is T value) return value;
      return null;
    }

    // first non-null value of a reference-type field across the layers (null layers skipped)
    private static string? Field(IEnumerable<GrSatsInfo?> layers, Func<GrSatsInfo, string?> selector)
    {
      foreach (var layer in layers)
        if (layer != null && selector(layer) is string value) return value;
      return null;
    }

    // Modulation: the manual override is authoritative; below it, gr_sats + je9pel + the DB free text are
    // classified as ONE combined string so ExtractyModulation's specificity order (GMSK/GFSK before the
    // generic FSK they contain) wins across sources — a generic gr_sats "FSK" must not shadow a DB "GMSK".
    private static Modulation ResolveModulation(SatnogsDbTransmitter tx, GrSatsInfo? je9pel)
    {
      Modulation manual = ExtractyModulation(tx.manual?.modulation);
      if (manual != Modulation.Unknown) return manual;
      string modeString = $"{tx.gr_sats?.modulation} {je9pel?.modulation} {tx.description} {tx.mode} {tx.DownlinkMode}";
      return ExtractyModulation(modeString);
    }

    // Framing: same discipline as modulation — manual wins, otherwise one combined string over gr_sats +
    // je9pel + the DB free text, classified by ExtractFraming's fixed keyword order.
    private static Framing ResolveFraming(SatnogsDbTransmitter tx, GrSatsInfo? je9pel)
    {
      Framing manual = ExtractFraming(tx.manual?.framing);
      if (manual != Framing.Unknown) return manual;
      string framingString = $"{tx.gr_sats?.framing} {je9pel?.framing} {tx.description} {tx.mode} {tx.DownlinkMode}";
      return ExtractFraming(framingString);
    }

    // Modulations the telemetry pipeline can demodulate. Anything else (CW, SSTV, FM, QPSK) resolves to a
    // valid SignalParams but builds no pipeline.
    private readonly static Modulation[] SupportedModulations = {
      Modulation.FSK,
      Modulation.GFSK,
      Modulation.GMSK,
      Modulation.BPSK,
      Modulation.AFSK
    };

    /// <summary>True if a resolved parameter set is complete enough, and its modulation supported, to build a
    /// telemetry pipeline. One predicate shared by the panel's status ladder and the co-channel sibling ranker
    /// (<see cref="CoChannel.RankedTelemetrySibling"/>), so both agree on what "decodable" means.</summary>
    public static bool IsTelemetryDecodable(SignalParams? signalParams)
    {
      if (signalParams == null) return false;
      if (signalParams.Framing == Framing.Unknown || signalParams.Modulation == Modulation.Unknown || signalParams.Baud == 0) return false;
      return SupportedModulations.Contains(signalParams.Modulation);
    }

    // SatNOGS modes the telemetry search cannot turn into a pipeline. CW, FM, and SSTV are also excluded
    // by the callers, but a mode_id is the reliable signal when the free text is vague.
    private static readonly HashSet<int> UndecodableModeIds = new()
    {
      1, 7,          // FM, FMN
      6,             // CW
      9, 20,         // USB, LSB
      17, 45, 53,    // AHRPT, HRPT, LRPT
      19,            // AM
      40, 41, 42, 43, // PSK31, PSK63, QPSK31, QPSK63
      44,            // APT
      57, 58,        // DSTAR, DUV
      59,            // CERTO
      69, 72, 80,    // QPSK, DQPSK, OQPSK
      76,            // MFSK
      79,            // OFDM
      81,            // WSJT
      83             // LoRa
    };

    // Nominal downlinks shared with a terrestrial service. A checksum-valid frame on one of these is
    // that service, not the satellite. No telemetry decoder is started, and automatic discovery does not
    // search the channel or write it into transmitters-override.json. A manual Save from Signal Details
    // is unaffected. Match within 500 Hz of the listed channel.
    private static readonly long[] AutomaticOverrideExcludedHz =
    [
      // North American terrestrial APRS. NO-44 lists a backup transmitter on this channel, and a search
      // there saved ground stations' 1200 baud AFSK as the satellite's format.
      144_390_000,
    ];

    /// <summary>
    /// True when this downlink is on a frequency shared with a terrestrial service. The telemetry
    /// decoder is not started, and automatic discovery neither searches it nor saves an override for it.
    /// </summary>
    public static bool ExcludesAutomaticOverride(SatnogsDbTransmitter? tx)
    {
      if (tx?.downlink_low is not long hz) return false;
      foreach (long excluded in AutomaticOverrideExcludedHz)
        if (Math.Abs(hz - excluded) <= 500) return true;
      return false;
    }

    /// <summary>
    /// True when this downlink is a red settings-gap label and this transmitter is a mode SkyRoof can
    /// learn (FSK, GFSK, GMSK, AFSK, BPSK, or an unknown row that does not name LoRa, CW, QPSK, and the
    /// rest). Already-decodable rows, and modes the search cannot succeed on, are false.
    /// </summary>
    public static bool IsAutoDiscoverCandidate(SatnogsDbTransmitter? tx)
    {
      if (tx?.Satellite == null || tx.downlink_low == null) return false;
      if (ExcludesAutomaticOverride(tx)) return false;
      var onFrequency = tx.Satellite.Transmitters.Where(t => t.downlink_low == tx.downlink_low);
      if (!FrequencyHasTelemetrySettingsGap(onFrequency)) return false;
      if (IsNonTelemetryDownlink(tx) || HasCw(tx) || NamesUndecodableMode(tx)) return false;

      var p = Resolve(tx);
      if (IsTelemetryDecodable(p)) return false;
      if (p?.Modulation is Modulation.CW or Modulation.FM or Modulation.SSTV or Modulation.QPSK)
        return false;
      // an empty or unrecognized row is worth a search unless it is already an SSTV downlink
      if (p == null || p.Modulation == Modulation.Unknown) return !HasSstv(tx);
      return SupportedModulations.Contains(p.Modulation);
    }

    private static bool NamesUndecodableMode(SatnogsDbTransmitter tx)
    {
      if (tx.mode_id is int id && UndecodableModeIds.Contains(id)) return true;
      string s = $"{tx.mode} {tx.DownlinkMode} {tx.description} {tx.gr_sats?.modulation}".ToUpperInvariant();
      string[] tokens = ["LORA", "OFDM", "MFSK", "OQPSK", "DQPSK", "QPSK", "HRPT", "LRPT", "DSTAR", "D-STAR", "WSJT", "CERTO"];
      foreach (var token in tokens)
        if (s.Contains(token, StringComparison.Ordinal)) return true;
      return false;
    }

    /// <summary>The demod fields a discovery result replaces. The rest of <paramref name="baseline"/> is kept.</summary>
    public static SignalParams WithDiscovered(SignalParams baseline, SignalParams found) =>
      baseline with
      {
        Modulation = found.Modulation,
        Framing = found.Framing,
        Baud = found.Baud,
        Deviation = found.ResolvedDeviation ?? found.Deviation
      };

    /// <summary>
    /// The co-channel sibling whose own database parameters <paramref name="found"/> reproduces, or null.
    /// Saving that set onto the row that was searched would file the frames under the wrong transmitter.
    /// </summary>
    public static SatnogsDbTransmitter? CoChannelTwin(SatnogsDbSatellite? satellite, SatnogsDbTransmitter? transmitter, SignalParams found)
    {
      if (satellite == null || transmitter == null) return null;
      return satellite.Transmitters.FirstOrDefault(tx =>
        !ReferenceEquals(tx, transmitter) && tx.downlink_low == transmitter.downlink_low
        && DescribesSameSignal(Resolve(tx), found));
    }

    /// <summary>The two sets describe the same signal, after the rounding the override file records.</summary>
    public static bool DescribesSameSignal(SignalParams? db, SignalParams found)
    {
      if (db == null) return false;
      if (db.Modulation != found.Modulation || db.Framing != found.Framing) return false;
      if (RoundToStandard(db.ResolvedBaud ?? db.Baud)
        != RoundToStandard(found.ResolvedBaud ?? found.Baud)) return false;
      return RoundToStandard(db.ResolvedDeviation ?? db.Deviation)
        == RoundToStandard(found.ResolvedDeviation ?? found.Deviation);
    }

    /// <summary>Satellites whose pass is in progress, from either pass engine, without duplicates.</summary>
    public static List<SatnogsDbSatellite> SatellitesAboveHorizon(params SatellitePasses?[] engines)
    {
      var list = new List<SatnogsDbSatellite>();
      var seen = new HashSet<string>();
      foreach (var engine in engines)
      {
        if (engine == null) continue;
        foreach (var pass in engine.GetPassesSnapshot())
        {
          if (!pass.IsAboveHorizon()) continue;
          var sat = pass.Satellite;
          if (sat?.sat_id == null || !seen.Add(sat.sat_id)) continue;
          list.Add(sat);
        }
      }
      return list;
    }

    /// <summary>
    /// A transmitter on a different satellite, currently above the horizon, that could have sent
    /// <paramref name="found"/>. Saving the find onto the searched row would file that bird's traffic
    /// under the wrong uuid. On the same frequency, modulation and baud must match, and a catalog
    /// framing that is still unknown still matches. A neighbor inside the FM channel counts only when
    /// its framing is known and matches: GUARANISAT-2's probe at 437.355 MHz demodulated Sakhacube's
    /// GMSK USP at 437.350 MHz and the search reported it as FSK. FSK, GFSK, and GMSK are one family
    /// here, because that search labels a GMSK signal FSK. A known framing or deviation that differs
    /// is a different signal, so the find can still be saved.
    /// </summary>
    public static SatnogsDbTransmitter? InViewSameSignal(
      IEnumerable<SatnogsDbSatellite> inView,
      SatnogsDbSatellite? self,
      SatnogsDbTransmitter? transmitter,
      SignalParams found)
    {
      if (self == null || transmitter?.downlink_low is not long hz) return null;
      // half the digital-FM slicer width: a downlink inside it is demodulated along with this one
      long channelHz = Slicer.GetBandwidth(Slicer.Mode.FM_D) / 2;
      foreach (var sat in inView)
      {
        if (sat.sat_id == self.sat_id) continue;
        foreach (var tx in sat.Transmitters)
        {
          if (tx.type == "Transponder") continue;
          if (tx.downlink_low is not long other) continue;
          long apart = Math.Abs(other - hz);
          if (apart > channelHz) continue;
          var resolved = Resolve(tx);
          if (apart <= 500 && CouldBeSameSignal(resolved, found)) return tx;
          if (SameKnownSignal(resolved, found)) return tx;
        }
      }
      return null;
    }

    // modulation and baud agree, and nothing the catalog does know contradicts the find
    private static bool CouldBeSameSignal(SignalParams? db, SignalParams found)
    {
      if (!BaudMatches(db, found) || !SameModulationFamily(db!.Modulation, found.Modulation))
        return false;
      if (db.Framing != Framing.Unknown && db.Framing != found.Framing) return false;
      return !DeviationContradicts(db, found);
    }

    // a neighbor whose catalog already names this framing and baud. Unknown framing does not count:
    // the wider channel match is only for a signal SkyRoof can already decode as someone else.
    private static bool SameKnownSignal(SignalParams? db, SignalParams found)
    {
      if (!BaudMatches(db, found) || !SameModulationFamily(db!.Modulation, found.Modulation))
        return false;
      if (db.Framing == Framing.Unknown || db.Framing != found.Framing) return false;
      return !DeviationContradicts(db, found);
    }

    private static bool BaudMatches(SignalParams? db, SignalParams found)
    {
      if (db == null || db.Modulation == Modulation.Unknown) return false;
      double dbBaud = RoundToStandard(db.ResolvedBaud ?? db.Baud);
      double foundBaud = RoundToStandard(found.ResolvedBaud ?? found.Baud);
      if (dbBaud <= 0 || foundBaud <= 0) return false;
      if (dbBaud == foundBaud) return true;
      // 1176 Bd is a measured 1200. The 1% snap leaves it, and ITAMSAT's probe 3 kHz from
      // ISS's 437.825 APRS saved that rate as ITAMSAT's format. A few percent still cannot
      // confuse 1200 with 2400, or 9600 with 19200.
      double scale = Math.Max(dbBaud, foundBaud);
      return Math.Abs(dbBaud - foundBaud) <= 0.03 * scale;
    }

    // the search reports FSK for a GMSK downlink. GFSK sits in the same family.
    private static bool SameModulationFamily(Modulation db, Modulation found)
    {
      if (db == found) return true;
      static bool fskFamily(Modulation m) => m is Modulation.FSK or Modulation.GFSK or Modulation.GMSK;
      return fskFamily(db) && fskFamily(found);
    }

    private static bool DeviationContradicts(SignalParams db, SignalParams found)
    {
      double? dbDev = db.ResolvedDeviation ?? db.Deviation;
      double? foundDev = found.ResolvedDeviation ?? found.Deviation;
      return dbDev is double d && foundDev is double f && RoundToStandard(d) != RoundToStandard(f);
    }

    /// <summary>
    /// True when this downlink has a digital telemetry row whose resolved params cannot build a pipeline
    /// (unknown baud/framing/modulation, or an unsupported format), and no co-channel sibling that can.
    /// Analog CW/FM, SSTV-only, linear transponders and LRPT/HRPT are not settings gaps.
    /// </summary>
    public static bool FrequencyHasTelemetrySettingsGap(IEnumerable<SatnogsDbTransmitter> transmitters)
    {
      bool gap = false;
      foreach (var tx in transmitters)
      {
        if (IsNonTelemetryDownlink(tx)) continue;
        var p = Resolve(tx);
        if (IsTelemetryDecodable(p)) return false;
        if (HasSstv(tx) || HasCw(tx)) continue;
        if (p?.Modulation is Modulation.CW or Modulation.FM or Modulation.SSTV) continue;
        gap = true;
      }
      return gap;
    }

    private static bool IsNonTelemetryDownlink(SatnogsDbTransmitter tx)
    {
      if (tx.type == "Transponder") return true;
      if (tx.downlink_high.HasValue && tx.downlink_high != tx.downlink_low
        && tx.uplink_low.HasValue && tx.uplink_high.HasValue) return true;
      return AutoRecorder.NeedsWidebandIq(tx);
    }

    /// <summary>True if the transmitter advertises SSTV anywhere in its mode/description strings. A mixed
    /// transmitter (e.g. UmKA-1 alternating FSK telemetry and SSTV in one pass) classifies as
    /// FSK in <see cref="ExtractyModulation"/>, so the SSTV capability is surfaced separately and the
    /// SSTV decoder runs concurrently with the telemetry pipeline, each self-gating on its own signal.</summary>
    public static bool HasSstv(SatnogsDbTransmitter? tx)
    {
      if (tx == null) return false;
      string s = $"{tx.gr_sats?.modulation} {tx.description} {tx.mode} {tx.DownlinkMode}";
      return s.Contains("SSTV", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True if this SatNOGS transmitter is CW (beacon or CW telemetry). Uses the transmitter's own
    /// mode_id / mode / description, not the satellite-level JE9PEL line — those often read
    /// "GFSK CW" and would otherwise classify the CW row as incomplete GFSK.
    /// </summary>
    public static bool HasCw(SatnogsDbTransmitter? tx)
    {
      if (tx == null) return false;
      if (tx.mode_id == 6) return true;
      string s = $"{tx.description} {tx.mode} {tx.DownlinkMode}";
      return s.Contains("CW", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True if the transmitter advertises SSDV. Unlike every other mode string this is not a
    /// transmitter at all but a payload type carried inside a telemetry stream: HADES-SA's "SSDV" row and
    /// its "FSK 800 bps 1600 Hz separation" row are the same 436.875 MHz signal, and the image packets
    /// arrive interleaved with the telemetry frames. So an SSDV row resolves to
    /// <see cref="Modulation.Unknown"/> and can never build a pipeline on its own — it decodes by pairing
    /// with the co-channel telemetry sibling that actually carries it
    /// (<see cref="CoChannel.RankedTelemetrySibling"/>), exactly as an SSTV selection does.</summary>
    public static bool HasSsdv(SatnogsDbTransmitter? tx)
    {
      if (tx == null) return false;
      string s = $"{tx.gr_sats?.modulation} {tx.description} {tx.mode} {tx.DownlinkMode}";
      return s.Contains("SSDV", StringComparison.OrdinalIgnoreCase);
    }


    /// <summary>Apply CCSDS-specific carry-through facts (block variant + satyaml overrides) to the
    /// already-classified <see cref="SignalParams"/>, resolving each fact first-non-null over the structured
    /// layers (manual over gr_sats). Mirrors <c>ParamResolver.ApplyCcsdsOptions</c>.</summary>
    private static SignalParams ApplyCcsdsOptions(SignalParams signalParams, IEnumerable<GrSatsInfo?> structuredLayers)
    {
      string framingText = Field(structuredLayers, l => l.framing) ?? "";
      bool uncoded = framingText.Contains("Uncoded", StringComparison.OrdinalIgnoreCase);
      bool concatenated = framingText.Contains("Concatenated", StringComparison.OrdinalIgnoreCase);
      bool? scrambler = Field(structuredLayers, l => l.scrambler) is string sc ?
        !sc.Equals("none", StringComparison.OrdinalIgnoreCase) : null;
      bool? precoding = Field(structuredLayers, l => l.precoding) is string pc ?
        pc.Contains("differential", StringComparison.OrdinalIgnoreCase) : null;

      return signalParams with
      {
        RsEnabled = !uncoded,
        Convolutional = concatenated ? Field(structuredLayers, l => l.convolutional) ?? "CCSDS" : null,
        RsInterleaving = Field(structuredLayers, l => l.rs_interleaving),
        Scrambler = scrambler,
        Differential = precoding ?? signalParams.Differential
      };
    }

    /// <summary>Parse a baud token: <c>9k6→9600</c>, <c>2k4→2400</c>, plain <c>800/600/300</c>.</summary>
    private static readonly Regex BaudTokenRegex = new(
  @"(?<a>\d{1,2})k(?<b>\d)|(?<plain>\d{3,5})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static double? ParseBaud(string? text)
    {
      if (string.IsNullOrEmpty(text)) return null;
      foreach (Match m in BaudTokenRegex.Matches(text))
      {
        if (m.Groups["a"].Success)
          return int.Parse(m.Groups["a"].Value) * 1000 + int.Parse(m.Groups["b"].Value) * 100;
        if (m.Groups["plain"].Success)
        {
          int v = int.Parse(m.Groups["plain"].Value);
          if (v is 300 or 600 or 800 or 1200 or 2400 or 4800 or 9600 or 19200 or 38400) return v;
        }
      }
      return null;
    }

    /// <summary>Snap a measured baud rate or deviation to the round value it plainly approximates:
    /// 9600.832 -> 9600. The pipeline reports what it measured, but what the operator reads - and what the
    /// override file records - is a rate, so the digits that carry only measurement noise are dropped. The
    /// step is a tenth of the value's magnitude (100 for a four-digit rate) and the snap is taken only
    /// within 1% of it, so a genuinely odd rate such as 1250 Bd survives unchanged.</summary>
    public static double RoundToStandard(double value)
    {
      if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return value;
      double step = Math.Pow(10, Math.Floor(Math.Log10(value)) - 1);
      double rounded = Math.Round(value / step) * step;
      return Math.Abs(rounded - value) <= 0.01 * value ? rounded : value;
    }

    public static double? RoundToStandard(double? value) => value is double v ? RoundToStandard(v) : null;

    /// <summary>Map one DB <c>mode</c> / <c>description</c> / satyaml string to a deframing flavor.</summary>
    public static Framing ExtractFraming(string? text)
    {
      string s = text ?? "";

      // GOMspace AX100: satyaml framing strings "AX100 ASM+Golay" / "AX100 Reed Solomon", or DB
      // descriptions like "GMSK 4k8 AX.100 Mode 5". Mode 5 = ASM+Golay, Mode 6 = the RS framing; plain
      // "AX100" defaults to ASM+Golay (the overwhelmingly common flavor in the wild). "AX100RS" is the
      // enum's own name — accepted so the round-trip is not lossy (Je9pelParser stores Framing.ToString(),
      // and without this the name collapses to AX100ASM, which is the hazard BuildSatnogsLayer warns about).
      if (s.Contains("AX100", StringComparison.OrdinalIgnoreCase) ||
          s.Contains("AX.100", StringComparison.OrdinalIgnoreCase))
      {
        bool rs = s.Contains("Reed", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("Mode 6", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("AX100RS", StringComparison.OrdinalIgnoreCase);
        return rs ? Framing.AX100RS : Framing.AX100ASM;
      }

      if (s.Contains("CCSDS", StringComparison.OrdinalIgnoreCase))
        return Framing.CCSDS;

      if (s.Contains("USP", StringComparison.OrdinalIgnoreCase))
        return Framing.USP;

      // Geoscan/Sputnix CC1125 framing (satyaml "GEOSCAN", and the DB spells it out as "(Geoscan framing)").
      // MUST precede the AX.25 test: all 14 of these transmitters are described as "AX.25 Beacon and
      // Telemetry (Geoscan framing)", because an AX.25 UI frame rides *inside* the Geoscan frame — so the
      // AX.25 label is true but at the wrong layer, and matching it first would deframe the outer link with
      // the wrong framing and yield nothing.
      if (s.Contains("GEOSCAN", StringComparison.OrdinalIgnoreCase))
        return Framing.GEOSCAN;

      // AO-40 FEC (satyaml "AO-40 FEC"; the DB never names it, so this resolves off the satyaml layer).
      // Only the plain long-frame variant is implemented, so the variants that are NOT are excluded rather
      // than silently mis-deframed: "AO-40 FEC short" (SMOG-P/ATL-1: 52-bit syncword, 51x52 interleaver,
      // RS depth 1) and "AO-40 FEC CRC-16-ARC" (SMOG-1: adds an inner CRC that is kept in the frame, so the
      // frame contents would differ even though the outer chain matches). "AO-40 uncoded" (AO-40, QO-100) is
      // a different deframer entirely and does not contain "FEC", so it falls through on its own.
      // "AO40FEC" is the enum's own name, which Je9pelParser stores as its layer's framing string — accept it
      // so that round-trip is not lossy (compare the BuildSatnogsLayer note about "AX100RS" collapsing).
      if (s.Contains("AO40FEC", StringComparison.OrdinalIgnoreCase) ||
          (s.Contains("AO-40 FEC", StringComparison.OrdinalIgnoreCase) &&
           !s.Contains("AO-40 FEC short", StringComparison.OrdinalIgnoreCase) &&
           !s.Contains("AO-40 FEC CRC-16-ARC", StringComparison.OrdinalIgnoreCase)))
        return Framing.AO40FEC;

      // AX.25, plain or G3RUH-scrambled — one enum value because Ax25G3ruhDeframer runs both chains and
      // FCS-gates them. The dotless "AX25" spelling is accepted too: it is the enum's own name
      // ("AX25G3RUH", closing the same lossy-round-trip hole as the AX100RS and AO40FEC cases) and 11
      // transmitters write it that way in the DB free text ("9k6 FSK AX25", "Mode U - AFSK 1k2 AX25").
      // Safe against the more specific framings that carry AX.25 inside them (GEOSCAN) or name it in their
      // own labels (AX100, USP) — every one of those is tested above and returns first.
      // The exception is a framing satyaml names that we do NOT implement: there the DB's looser "AX25"
      // text must not override it, or an active satellite gets confidently mislabelled and decoded with the
      // wrong chain. Unknown is the honest answer. Only two such names collide today — verified by sweeping
      // the cached DB — but the list is the weak spot here: it grows whenever gr-satellites adds a custom
      // framing whose SatNOGS description also says AX25. The structural fix is layer-aware resolution
      // (satyaml's framing field outranking the DB free text) rather than one combined string.
      // "APRS" is an AX.25 UI frame. ISS decodes because its satyaml row says AX.25; SONATE-2's
      // 145.825 digipeater has no satyaml entry and the catalog text says only "APRS".
      if (!s.Contains("ESEO", StringComparison.OrdinalIgnoreCase) &&
          !s.Contains("YUSAT", StringComparison.OrdinalIgnoreCase) &&
          (s.Contains("AX.25", StringComparison.OrdinalIgnoreCase) ||
           s.Contains("AX25", StringComparison.OrdinalIgnoreCase) ||
           s.Contains("G3RUH", StringComparison.OrdinalIgnoreCase) ||
           s.Contains("APRS", StringComparison.OrdinalIgnoreCase)))
        return Framing.AX25G3RUH;

      // AMSAT-EA GENESIS family (HADES-SA SpinnyONE et al.): SatNOGS labels these "GENESIS FSK"/HADES.
      if (s.Contains("GENESIS", StringComparison.OrdinalIgnoreCase) ||
          s.Contains("HADES", StringComparison.OrdinalIgnoreCase))
        return Framing.HADES;

      return Framing.Unknown;
    }

    /// <summary>
    /// Classify modulation from one DB <c>mode</c> / <c>description</c> string. Order matters:
    /// GMSK/GFSK are checked before the generic "FSK" substring they contain. AFSK is its own family
    /// (Bell-202 audio subcarrier over FM) — the demodulator discriminates the RF to audio, then runs the
    /// FSK engine on the recovered tones; keeping it distinct also selects carrier-symmetry CFO.
    /// </summary>
    public static Modulation ExtractyModulation(string? text)
    {
      string s = (text ?? "").ToUpperInvariant();
      if (s.Contains("GMSK")) return Modulation.GMSK;
      if (s.Contains("GFSK")) return Modulation.GFSK;
      if (s.Contains("AFSK")) return Modulation.AFSK;
      if (s.Contains("MSK")) return Modulation.FSK;
      if (s.Contains("FSK")) return Modulation.FSK;

      // PSK constellation order only: any QPSK flavor (incl. OQPSK / DQPSK) → Qpsk, everything else PSK → Bpsk.
      // The differential-vs-coherent distinction is deliberately NOT taken from the label — the DB's
      // "BPSK"/"DBPSK" tags proved unreliable — it comes from the gr_sats precoding field instead
      // (see Resolve), defaulting to coherent.
      if (s.Contains("QPSK")) return Modulation.QPSK;
      if (s.Contains("BPSK")) return Modulation.BPSK;
      if (s.Contains("PSK")) return Modulation.BPSK;

      if (s.Contains("SSTV")) return Modulation.SSTV;
      if (s.Contains("CW")) return Modulation.CW;
      // analog FM last: "FM"/"FMN" are the only mode tokens containing "FM" (OFDM/MFSK/FFSK do not)
      if (s.Contains("FM")) return Modulation.FM;
      return Modulation.Unknown;
    }

    /// <summary>
    /// True if any of the supplied mode/description/modulation strings declares Manchester (bi-phase-L) line
    /// coding — the <c>DBPSK Manchester</c> AMSAT/FUNcube case. Drives <see cref="SignalParams.Manchester"/> so
    /// the demodulator combines chip pairs into data symbols.
    /// </summary>
    public static bool? IsManchester(params string?[] texts)
    {
      foreach (var t in texts)
        if (!string.IsNullOrEmpty(t) && t.Contains("MANCHESTER", StringComparison.OrdinalIgnoreCase)) return true;
      return null;
    }
  }
}
