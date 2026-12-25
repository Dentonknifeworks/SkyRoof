using MathNet.Numerics;
using Serilog;
using SkyRoof.Satellites;
using VE3NEA;
using VE3NEA.SkyTlm.Audio;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Discovery;

namespace SkyRoof
{
  /// <summary>
  /// Extra Doppler-tracked 48 kHz channels for in-band satellites that are not the UI selection.
  /// The selected transmitter stays on the main <see cref="Slicer"/>; this only demodulates the others
  /// already sitting in the current SDR passband.
  /// </summary>
  internal sealed class BackgroundTelemetryMonitor : IDisposable
  {
    // each channel is a full mix/decimate thread on the SDR rate; the cap is Telemetry settings
    private const double DefaultProbeBaud = 4800;
    private const double StrongBurstSnrDb = 6;
    private const int StrongBurstNeed = 2;

    private readonly Context ctx;
    private readonly Action<TelemetryDecocder, SatnogsDbSatellite, SatnogsDbTransmitter, SignalParams, int> bind;
    private readonly Func<(string? SatId, string? TransmitterUuid)> foreground;
    private readonly object gate = new();
    private readonly Dictionary<string, Channel> channels = new();
    private bool disposed;
    // band the probes were last reconciled on. A change drops every quiet search; the samples belong to the old one.
    private string? discoveryBand;
    // set when the band changes, so the sync that noticed it does not immediately start a search on stale IQ
    private bool discoveryHold;

    internal int ChannelCount
    {
      get { lock (gate) return channels.Count; }
    }

    // Probe channels that are searching for a format are discovery, so they stay out of the decoder total.
    internal int DecodingChannelCount
    {
      get { lock (gate) return channels.Values.Count(c => c.Discovery == null || !c.Probe); }
    }

    internal int DiscoveryChannelCount
    {
      get { lock (gate) return channels.Values.Count(c => c.Probe && c.Discovery != null); }
    }

    /// <summary>
    /// True when a background decode channel is mixing this satellite at this nominal downlink.
    /// Probe channels on unsupported rows are excluded — they paint red/yellow, not green.
    /// Other frequencies of the same sat stay unmatched — one bird can have several labels.
    /// </summary>
    internal bool IsDecoding(string satId, long frequencyHz)
    {
      lock (gate)
      {
        foreach (var channel in channels.Values)
          if (!channel.Probe && channel.Satellite.sat_id == satId && channel.Transmitter.DownlinkLow == frequencyHz)
            return true;
      }
      return false;
    }

    /// <summary>
    /// True when a probe on this downlink is searching for the signal format.
    /// </summary>
    internal bool IsDiscovering(string satId, long frequencyHz)
    {
      lock (gate)
      {
        foreach (var channel in channels.Values)
          if (channel.Probe && channel.Discovery != null
              && channel.Satellite.sat_id == satId && channel.Transmitter.DownlinkLow == frequencyHz)
            return true;
      }
      return false;
    }

    /// <summary>
    /// True when a probe on this unsupported downlink has heard more than two bursts above 6 dB.
    /// </summary>
    internal bool HasHeardActivity(string satId, long frequencyHz)
    {
      lock (gate)
      {
        foreach (var channel in channels.Values)
          if (channel.Probe && channel.Satellite.sat_id == satId && channel.Transmitter.DownlinkLow == frequencyHz
            && Volatile.Read(ref channel.StrongBursts) > StrongBurstNeed)
            return true;
      }
      return false;
    }

    public BackgroundTelemetryMonitor(
      Context ctx,
      Func<(string? SatId, string? TransmitterUuid)> foreground,
      Action<TelemetryDecocder, SatnogsDbSatellite, SatnogsDbTransmitter, SignalParams, int> bind)
    {
      this.ctx = ctx;
      this.foreground = foreground;
      this.bind = bind;
    }

    public void ProcessWidebandIq(DataEventArgs<Complex32> e)
    {
      Channel[] snapshot;
      lock (gate)
      {
        if (disposed || channels.Count == 0) return;
        snapshot = channels.Values.ToArray();
      }

      foreach (var channel in snapshot)
        channel.Slicer.StartProcessing(e);
    }

    /// <summary>Refresh mix offsets from the latest SGP4 observation (a few times per second).</summary>
    public void TickDoppler()
    {
      if (!disposed) NoteReceiverBand();

      Channel[] snapshot;
      lock (gate)
      {
        if (disposed || channels.Count == 0) return;
        snapshot = channels.Values.ToArray();
      }

      var engine = PassEngine();
      double sdrHz = ctx.Sdr?.Frequency ?? 0;
      bool xverter = ctx.Settings.Transverter.SdrOffsetEnabled;

      foreach (var channel in snapshot)
      {
        if (!TryCorrectedRf(channel, engine, out double rf, out double rate)) continue;
        if (!TrySlicerOffset(rf, sdrHz, xverter, out double offset)) continue;
        channel.Slicer.SetOffset(offset, rate);
      }
    }

    /// <summary>
    /// Create/drop channels so the set matches sats currently above the horizon whose downlinks
    /// fall in the SDR passband, excluding the transmitter the main decoder already owns.
    /// </summary>
    public void Sync()
    {
      if (disposed) return;

      NoteReceiverBand();
      // the sync that observed the change only cancels. The next one starts clean searches on the new band.
      bool skipDiscovery = discoveryHold || !ctx.Settings.Telemetry.AutoDetectTelemetry;
      if (discoveryHold) discoveryHold = false;

      var wanted = ListWanted();
      var wantedIds = new HashSet<string>(wanted.Select(w => w.Tx.uuid));

      List<Channel> removed = new();
      List<Target> toStart = new();
      lock (gate)
      {
        if (disposed) return;

        foreach (var id in channels.Keys.ToArray())
          if (!wantedIds.Contains(id))
          {
            removed.Add(channels[id]);
            channels.Remove(id);
          }

        foreach (var target in wanted)
          if (!channels.ContainsKey(target.Tx.uuid)) toStart.Add(target);
      }

      foreach (var channel in removed)
      {
        Log.Information("Background telemetry: stop {Sat} {Tx}", channel.Satellite.name, channel.Transmitter.description);
        channel.Dispose();
      }

      foreach (var target in toStart)
      {
        var channel = CreateChannel(target);
        if (channel == null) continue;
        lock (gate)
        {
          if (disposed || !wantedIds.Contains(target.Tx.uuid) || channels.ContainsKey(target.Tx.uuid))
          {
            channel.Dispose();
            continue;
          }
          channels.Add(target.Tx.uuid, channel);
        }
      }

      if (skipDiscovery) CancelAllDiscovery();
      else AttachAllDiscovery();
    }

    // Called a few times a second, ahead of the status tick, so a band change stops a search before the next burst.
    private void NoteReceiverBand()
    {
      string band = ctx.FrequencyControl?.ReceiverBandKey() ?? "";
      if (discoveryBand != null && band != discoveryBand)
      {
        bool searching;
        lock (gate) searching = channels.Values.Any(c => c.Discovery != null);
        if (searching) Log.Information("Auto telemetry detect cancelled: radio changed bands");
        CancelAllDiscovery();
        discoveryHold = true;
      }
      discoveryBand = band;
    }

    public void Clear()
    {
      List<Channel> removed;
      lock (gate)
      {
        removed = channels.Values.ToList();
        channels.Clear();
      }
      foreach (var channel in removed) channel.Dispose();
    }

    public void Dispose()
    {
      disposed = true;
      Clear();
    }

    private Channel? CreateChannel(Target target)
    {
      double rate = ctx.Sdr!.Info.SampleRate;
      if (rate <= 0) return null;

      var slicer = new Slicer(rate, 0, Slicer.Mode.FM_D);
      slicer.Enabled = true;
      bool telemetry = !target.Probe && SignalParamsResolver.IsTelemetryDecodable(target.Params);
      var decoder = target.Probe
        ? new TelemetryDecocder(target.Params, target.Sat.norad_cat_id, telemetry: false, sstv: false,
            fmEngine: null, detectParams: target.Params)
        : new TelemetryDecocder(target.Params, target.Sat.norad_cat_id, telemetry, target.Sstv,
            fmEngine: null);

      var channel = new Channel(target.Sat, target.Tx, target.Params, target.NominalHz, target.Orbit, slicer, decoder,
        target.Probe);
      slicer.IqDataAvailable += (_, iq) => decoder.StartProcessing(iq);
      if (target.Probe)
      {
        if (decoder.Detector != null)
          decoder.Detector.BurstDecoded += report =>
          {
            NoteProbeBurst(channel, report);
            OfferAutoDiscovery(channel, report);
          };
      }
      else
        bind(decoder, target.Sat, target.Tx, target.Params, target.Orbit);

      var engine = PassEngine();
      double sdrHz = ctx.Sdr.Frequency;
      bool xverter = ctx.Settings.Transverter.SdrOffsetEnabled;
      if (TryCorrectedRf(channel, engine, out double rf, out double dopplerRate)
        && TrySlicerOffset(rf, sdrHz, xverter, out double offset))
        slicer.SetOffset(offset, dopplerRate);

      Log.Information(target.Probe
        ? "Background telemetry: probe {Sat} {Tx} @ {Hz:F0} Hz"
        : "Background telemetry: start {Sat} {Tx} @ {Hz:F0} Hz",
        target.Sat.name, target.Tx.description, target.NominalHz);
      return channel;
    }

    private List<Target> ListWanted()
    {
      var decode = new List<Target>();
      var probes = new List<Target>();
      if (!ctx.Settings.Telemetry.BackgroundDecode) return decode;
      if (ctx.Sdr?.Info == null) return decode;

      var skip = foreground();
      var engine = PassEngine();
      double sdrHz = ctx.Sdr.Frequency;
      bool xverter = ctx.Settings.Transverter.SdrOffsetEnabled;
      var now = DateTime.UtcNow;

      foreach (var pass in engine.GetPassesSnapshot())
      {
        if (!pass.IsAboveHorizon()) continue;
        // the selected sat is already on the main slicer; a second pipeline on the same bird
        // double-files every frame under that pass node
        if (skip.SatId != null && pass.Satellite.sat_id == skip.SatId) continue;
        if (skip.SatId == null && skip.TransmitterUuid != null
          && pass.Satellite.Transmitters.Any(t => t.uuid == skip.TransmitterUuid)) continue;

        double elevation = pass.GetObservationAt(now)?.Elevation.Degrees ?? 0;

        foreach (var group in pass.Satellite.Transmitters
          .Where(tx => tx.downlink_low != null)
          .GroupBy(tx => tx.DownlinkLow))
        {
          var tx = PickTelemetryTransmitter(pass.Satellite, group);
          bool probe = false;
          bool sstv = false;
          SignalParams? parameters;
          if (tx != null)
          {
            // 144.390 MHz is terrestrial APRS. NO-44 lists a backup there; once that row resolved as
            // AFSK AX.25 the background decoder filed ground stations as the satellite.
            if (SignalParamsResolver.ExcludesAutomaticOverride(tx)) continue;
            parameters = SignalParamsResolver.Resolve(tx);
            if (!SignalParamsResolver.IsTelemetryDecodable(parameters)) continue;
            sstv = group.Any(SignalParamsResolver.HasSstv);
          }
          else if (PickSstvTransmitter(group) is SatnogsDbTransmitter sstvTx)
          {
            tx = sstvTx;
            sstv = true;
            parameters = SignalParamsResolver.Resolve(tx)
              ?? new SignalParams(0, Modulation.SSTV, Framing.Unknown, 48000, null);
          }
          else
          {
            tx = PickProbeTransmitter(group);
            if (tx == null) continue;
            probe = true;
            parameters = ProbeParams(SignalParamsResolver.Resolve(tx));
          }

          if (tx.uuid == skip.TransmitterUuid) continue;
          if (AutoRecorder.NeedsWidebandIq(tx)) continue;
          if (IsLinearTransponder(tx)) continue;

          double nominal = tx.DownlinkLow;
          var observation = engine.ObserveSatellite(pass.Satellite, now);
          double rf = observation == null ? nominal : nominal * (1 - observation.RangeRate / 3e5);
          rf = ApplyManualDownlinkCorrection(pass.Satellite, rf);
          if (!TrySlicerOffset(rf, sdrHz, xverter, out _)) continue;

          var target = new Target(pass.Satellite, tx, parameters!, nominal, pass.OrbitNumber, elevation, probe, sstv);
          (probe ? probes : decode).Add(target);
        }
      }

      int limit = BackgroundChannelLimit();
      var chosen = decode
        .OrderByDescending(t => t.Elevation)
        .ThenByDescending(t => t.Tx.alive)
        .ThenByDescending(t => t.Params.Baud)
        .Take(limit)
        .ToList();
      int leftover = limit - chosen.Count;
      if (leftover > 0)
        chosen.AddRange(probes
          .OrderByDescending(t => t.Elevation)
          .ThenByDescending(t => t.Tx.alive)
          .Take(leftover));
      return chosen;
    }

    private void NoteProbeBurst(Channel channel, StreamingBurstReport report)
    {
      if (double.IsNaN(report.Burst.SnrDb) || report.Burst.SnrDb <= StrongBurstSnrDb) return;
      int n = Interlocked.Increment(ref channel.StrongBursts);
      if (n == StrongBurstNeed + 1)
        Log.Information("Background telemetry: activity on {Sat} {Tx} ({N} bursts > {Snr:0} dB)",
          channel.Satellite.name, channel.Transmitter.description, n, StrongBurstSnrDb);
    }

    private void AttachAllDiscovery()
    {
      Channel[] snapshot;
      lock (gate) snapshot = channels.Values.ToArray();
      foreach (var channel in snapshot) AttachAutoDiscovery(channel);
    }

    private void CancelAllDiscovery()
    {
      Channel[] snapshot;
      lock (gate) snapshot = channels.Values.ToArray();
      foreach (var channel in snapshot) channel.CancelDiscovery();
    }

    private void AttachAutoDiscovery(Channel channel)
    {
      if (channel.Discovery != null || channel.DiscoveryDone || !channel.Probe) return;
      if (!ctx.Settings.Telemetry.AutoDetectTelemetry) return;
      if (!SignalParamsResolver.IsAutoDiscoverCandidate(channel.Transmitter)) return;

      var baseline = SignalParamsResolver.Resolve(channel.Transmitter)
        ?? new SignalParams(0, Modulation.Unknown, Framing.Unknown, 48000, null);
      string satName = $"{channel.Satellite.name} {channel.Transmitter.description}";
      var options = new DiscoveryOptions
      {
        GenesisFamily = satName.Contains("HADES", StringComparison.OrdinalIgnoreCase)
          || satName.Contains("GENESIS", StringComparison.OrdinalIgnoreCase)
      };
      var session = new DiscoverySession(baseline, () => CoChannelOf(channel), options);
      session.Found += found => OnProbeDiscovered(channel, found);
      channel.Discovery = session;
      Log.Information("Auto telemetry detect: {Sat} {Tx}", channel.Satellite.name, channel.Transmitter.description);
    }

    private static IEnumerable<SignalParams> CoChannelOf(Channel channel)
    {
      foreach (var tx in channel.Satellite.Transmitters)
      {
        if (ReferenceEquals(tx, channel.Transmitter) || tx.downlink_low != channel.Transmitter.downlink_low) continue;
        if (SignalParamsResolver.Resolve(tx) is { Baud: > 0 } p) yield return p;
      }
    }

    private void OfferAutoDiscovery(Channel channel, StreamingBurstReport report)
    {
      if (discoveryHold) return;
      string band = ctx.FrequencyControl?.ReceiverBandKey() ?? "";
      if (discoveryBand != null && band != discoveryBand) return;
      var session = channel.Discovery;
      if (session == null || !session.IsRunning) return;
      if (report.Segment is not { Length: > 0 }) return;
      session.Offer(report);
    }

    // A checksum-valid find is saved even if the band changed a moment later: the burst was already decoded.
    // DiscoveryDone keeps a second find, or a find from a session we have since replaced, from writing again.
    private void OnProbeDiscovered(Channel channel, DiscoveryCandidate found)
    {
      void Apply()
      {
        // DiscoveryDone, not the session still being installed: a band change may already have dropped it,
        // and the burst that produced this answer was received before that.
        if (disposed) return;

        var sat = channel.Satellite;
        var tx = channel.Transmitter;
        if (TelemetryPanel.IsAllZeroDiscovery(found))
        {
          int corrections = found.Frames.Count > 0 ? found.Frames[0].CorrectedBits : 0;
          Log.Information("Auto telemetry detect: {Sat} / {Tx} ignored an all-zero frame ({Corrections} corrections)",
            sat.name, tx.description, corrections);
          channel.CancelDiscovery();
          return;
        }

        if (channel.DiscoveryDone) return;
        channel.DiscoveryDone = true;

        var baseline = SignalParamsResolver.Resolve(tx)
          ?? new SignalParams(0, Modulation.Unknown, Framing.Unknown, 48000, null);
        var applied = SignalParamsResolver.WithDiscovered(baseline, found.Params);
        channel.CancelDiscovery();

        if (SignalParamsResolver.CoChannelTwin(sat, tx, found.Params) is { } twin)
        {
          Log.Information("Auto telemetry detect: {Sat} matches {Twin}; left unsaved", sat.name, twin.description);
          return;
        }

        var inView = SignalParamsResolver.SatellitesAboveHorizon(ctx.HamPasses, ctx.SdrPasses);
        if (SignalParamsResolver.InViewSameSignal(inView, sat, tx, found.Params) is { } other)
        {
          Log.Information("Auto telemetry detect: {Sat} / {Tx} left unsaved; matches {OtherSat} / {OtherTx} on {Hz} Hz",
            sat.name, tx.description, other.Satellite?.name, other.description, tx.DownlinkLow);
          return;
        }

        if (SignalParamsResolver.ExcludesAutomaticOverride(tx))
        {
          Log.Information("Auto telemetry detect: {Sat} / {Tx} left unsaved; {Hz} Hz is a shared terrestrial frequency",
            sat.name, tx.description, tx.DownlinkLow);
          return;
        }

        RemoveChannel(channel);
        ctx.TelemetryPanel?.NoteAutoDiscovered(sat, tx, applied, found);
      }

      var form = ctx.MainForm;
      if (form == null || form.IsDisposed) return;
      if (form.InvokeRequired) form.BeginInvoke(Apply);
      else Apply();
    }

    private void RemoveChannel(Channel channel)
    {
      lock (gate)
      {
        if (channels.TryGetValue(channel.Transmitter.uuid, out var current) && ReferenceEquals(current, channel))
          channels.Remove(channel.Transmitter.uuid);
      }
      channel.Dispose();
    }

    private static SignalParams ProbeParams(SignalParams? resolved)
    {
      var current = resolved ?? new SignalParams(0, Modulation.Unknown, Framing.Unknown, 48000, null);
      bool digital = current.Modulation is Modulation.FSK or Modulation.GFSK or Modulation.GMSK
        or Modulation.BPSK or Modulation.AFSK;
      return current with
      {
        Modulation = digital ? current.Modulation : Modulation.FSK,
        Baud = current.Baud > 0 ? current.Baud : DefaultProbeBaud,
        Deviation = null,
        AfCarrier = null,
        Manchester = null,
        Framing = Framing.Unknown,
        ResolvedBaud = null,
        ResolvedDeviation = null
      };
    }

    private int BackgroundChannelLimit()
    {
      return Math.Clamp(ctx.Settings.Telemetry.BackgroundDecoderLimit,
        TelemetrySettings.MinBackgroundDecoderLimit,
        TelemetrySettings.MaxBackgroundDecoderLimit);
    }

    private SatellitePasses PassEngine()
    {
      bool ham = ctx.Sdr == null || SatnogsDbTransmitter.IsHamFrequency(ctx.FrequencyControl.GetSdrRfCenter());
      return ham ? ctx.HamPasses : ctx.SdrPasses;
    }

    internal static SatnogsDbTransmitter? PickTelemetryTransmitter(
      SatnogsDbSatellite satellite, IEnumerable<SatnogsDbTransmitter> sameFrequency)
    {
      return sameFrequency
        .Select(tx => (Tx: tx, Params: SignalParamsResolver.Resolve(tx)))
        .Where(c => SignalParamsResolver.IsTelemetryDecodable(c.Params)
          && !AutoRecorder.NeedsWidebandIq(c.Tx)
          && !IsLinearTransponder(c.Tx))
        .OrderByDescending(c => c.Tx.alive)
        .ThenByDescending(c => c.Params!.Baud)
        .Select(c => c.Tx)
        .FirstOrDefault();
    }

    internal static SatnogsDbTransmitter? PickSstvTransmitter(IEnumerable<SatnogsDbTransmitter> sameFrequency)
    {
      return sameFrequency
        .Where(tx => !AutoRecorder.NeedsWidebandIq(tx) && !IsLinearTransponder(tx))
        .Where(tx => SignalParamsResolver.HasSstv(tx)
          || SignalParamsResolver.Resolve(tx)?.Modulation == Modulation.SSTV)
        .OrderByDescending(tx => tx.alive)
        .FirstOrDefault();
    }

    internal static SatnogsDbTransmitter? PickProbeTransmitter(IEnumerable<SatnogsDbTransmitter> sameFrequency)
    {
      var transmitters = sameFrequency.ToList();
      if (!SignalParamsResolver.FrequencyHasTelemetrySettingsGap(transmitters)) return null;
      return transmitters
        .Where(tx => !AutoRecorder.NeedsWidebandIq(tx) && !IsLinearTransponder(tx))
        .Select(tx => (Tx: tx, Params: SignalParamsResolver.Resolve(tx)))
        .Where(c => !SignalParamsResolver.IsTelemetryDecodable(c.Params)
          && !SignalParamsResolver.HasSstv(c.Tx)
          && !SignalParamsResolver.HasCw(c.Tx)
          && c.Params?.Modulation is not (Modulation.CW or Modulation.FM or Modulation.SSTV))
        .OrderByDescending(c => c.Tx.alive)
        .Select(c => c.Tx)
        .FirstOrDefault();
    }

    internal static bool IsLinearTransponder(SatnogsDbTransmitter tx)
    {
      if (tx.type == "Transponder") return true;
      return tx.downlink_high.HasValue && tx.downlink_high != tx.downlink_low
        && tx.uplink_low.HasValue && tx.uplink_high.HasValue;
    }

    private bool TryCorrectedRf(Channel channel, SatellitePasses engine, out double rfHz, out double rateHzPerSec)
    {
      var now = DateTime.UtcNow;
      var observation = engine.ObserveSatellite(channel.Satellite, now);
      if (observation == null)
      {
        rfHz = channel.NominalHz;
        rateHzPerSec = 0;
        channel.Doppler.Update(0, false, channel.Satellite, now);
        return false;
      }

      double factor = observation.RangeRate / 3e5;
      channel.Doppler.Update(factor, true, channel.Satellite, now);
      rfHz = ApplyManualDownlinkCorrection(channel.Satellite, channel.NominalHz * (1 - factor));
      rateHzPerSec = -channel.NominalHz * channel.Doppler.FactorRate;
      return true;
    }

    // same per-sat Hz offset the main RadioLink / waterfall labels use; RIT stays selected-sat only
    private double ApplyManualDownlinkCorrection(SatnogsDbSatellite sat, double rfHz)
    {
      if (ctx.Settings.Satellites.SatelliteCustomizations.TryGetValue(sat.sat_id, out var cust)
        && cust.DownlinkManualCorrectionEnabled)
        rfHz += cust.DownlinkManualCorrection;
      return rfHz;
    }

    private bool TrySlicerOffset(double rfHz, double sdrHz, bool xverter, out double offsetHz)
    {
      offsetHz = 0;
      if (ctx.Sdr?.Info == null) return false;

      double ifHz = rfHz;
      if (xverter)
      {
        var band = ctx.Settings.Transverter.GetSdrBand(rfHz);
        if (band != null) ifHz = rfHz - band.LoOffset;
      }

      double wing = ctx.Sdr.Info.MaxBandwidth / 2;
      if (ifHz < sdrHz - wing || ifHz > sdrHz + wing) return false;
      offsetHz = ifHz - sdrHz;
      return true;
    }

    private readonly record struct Target(
      SatnogsDbSatellite Sat,
      SatnogsDbTransmitter Tx,
      SignalParams Params,
      double NominalHz,
      int Orbit,
      double Elevation,
      bool Probe,
      bool Sstv);

    private sealed class Channel : IDisposable
    {
      public readonly SatnogsDbSatellite Satellite;
      public readonly SatnogsDbTransmitter Transmitter;
      public readonly SignalParams Params;
      public readonly double NominalHz;
      public readonly int Orbit;
      public readonly Slicer Slicer;
      public readonly TelemetryDecocder Decoder;
      public readonly DopplerRateEstimator Doppler = new();
      public readonly bool Probe;
      public int StrongBursts;
      public DiscoverySession? Discovery;
      public bool DiscoveryDone;
      private bool disposedChannel;

      public Channel(SatnogsDbSatellite satellite, SatnogsDbTransmitter transmitter, SignalParams signalParams,
        double nominalHz, int orbit, Slicer slicer, TelemetryDecocder decoder, bool probe)
      {
        Satellite = satellite;
        Transmitter = transmitter;
        Params = signalParams;
        NominalHz = nominalHz;
        Orbit = orbit;
        Slicer = slicer;
        Decoder = decoder;
        Probe = probe;
      }

      public void CancelDiscovery()
      {
        var session = Discovery;
        Discovery = null;
        session?.Dispose();
      }

      public void Dispose()
      {
        CancelDiscovery();
        if (disposedChannel) return;
        disposedChannel = true;
        Slicer.Enabled = false;
        Slicer.Dispose();
        Decoder.Purge();
        Decoder.Dispose();
      }
    }
  }
}
