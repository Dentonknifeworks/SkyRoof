using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
using SkyRoof.Satellites;
using SGPdotNET.Observation;
using VE3NEA;
using VE3NEA.Clock;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Imaging;
using VE3NEA.SkyTlm.Imaging.RawJpeg;
using VE3NEA.SkyTlm.Imaging.Ssdv;

namespace SkyRoof
{
  public partial class TelemetryPanel
  {
    private TelemetryDatabase? TelemetryDb;
    private bool RestoringView;
    private int InsertsSinceMaintenance;
    private TelemetrySkyHeatmapForm? SkyHeatmapForm;

    private sealed class RestoredImageInfo : IImageNodeInfo
    {
      public Bitmap? Bitmap
      {
        get
        {
          EnsureLoaded();
          return bitmap;
        }
      }
      public string? Text { get; }
      public string? SavedPath { get; }
      public TelemetryEntryRecord Entry { get; }
      public string Describe() => Detail;
      public string SaveFilter { get; }
      public string SaveFileName { get; }
      public bool CanSave => !string.IsNullOrEmpty(SavedPath) && File.Exists(SavedPath) || Bitmap != null;
      private readonly string Detail;
      private Bitmap? bitmap;
      private bool loaded;

      public RestoredImageInfo(TelemetryEntryRecord entry)
      {
        Entry = entry;
        SavedPath = entry.FilePath;
        Detail = entry.DetailText ?? "";
        Text = entry.Kind == TelemetryEntryKind.Ssdv && string.IsNullOrEmpty(entry.FilePath)
          && !string.IsNullOrEmpty(entry.DetailText) ? entry.DetailText : null;
        SaveFilter = entry.Kind == TelemetryEntryKind.Sstv ? "PNG Image|*.png" : "JPEG Image|*.jpg";
        SaveFileName = Path.GetFileName(entry.FilePath ?? "image");
      }

      public void SaveAs(string path)
      {
        if (!string.IsNullOrEmpty(SavedPath) && File.Exists(SavedPath)) File.Copy(SavedPath, path, true);
        else Bitmap?.Save(path);
      }

      public void ReleaseBitmap()
      {
        bitmap?.Dispose();
        bitmap = null;
        loaded = false;
      }

      private void EnsureLoaded()
      {
        if (loaded) return;
        loaded = true;
        if (string.IsNullOrEmpty(SavedPath) || !File.Exists(SavedPath)) return;
        try
        {
          // copy the pixels so the PNG/JPEG is not left locked by GDI+
          using var stream = new FileStream(SavedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
          using var tmp = new Bitmap(stream);
          bitmap = new Bitmap(tmp);
        }
        catch (Exception e) { Log.Warning(e, "Failed to load telemetry image {Path}", SavedPath); }
      }
    }

    private sealed class RestoredVoiceInfo
    {
      public readonly TelemetryEntryRecord Entry;
      public RestoredVoiceInfo(TelemetryEntryRecord entry) { Entry = entry; }
      public string Describe() => Entry.DetailText ?? "";
    }

    private void PlayRestoredVoice(RestoredVoiceInfo info)
    {
      string? path = info.Entry.FilePath;
      if (path == null || !File.Exists(path)) return;
      try
      {
        var wav = File.ReadAllBytes(path);
        if (wav.Length <= WavHeaderBytes) return;
        var pcm = new float[(wav.Length - WavHeaderBytes) / 2];
        for (int i = 0; i < pcm.Length; i++)
          pcm[i] = BitConverter.ToInt16(wav, WavHeaderBytes + 2 * i) / 32768f;
        int sampleRate = 8000;
        string? meta = info.Entry.MediaMetaJson ?? TelemetryDb?.GetEntry(info.Entry.Id)?.MediaMetaJson;
        if (!string.IsNullOrEmpty(meta))
        {
          try { sampleRate = (int?)JObject.Parse(meta)["SampleRate"] ?? 8000; }
          catch { }
        }
        PlayAudioClip(pcm, sampleRate);
      }
      catch (Exception e)
      {
        Log.Error(e, "Failed to play restored voice message");
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           database
    // ----------------------------------------------------------------------------------------------------
    private void OpenTelemetryDatabase()
    {
      try
      {
        TelemetryDb = new TelemetryDatabase();
        ApplyDatabaseMaintenance();
      }
      catch (Exception e)
      {
        Log.Error(e, "Failed to open the telemetry database");
        TelemetryDb = null;
      }
    }

    internal void ApplyDatabaseMaintenance()
    {
      if (TelemetryDb == null) return;
      try
      {
        var sett = ctx.Settings.Telemetry;
        if (sett.AutoPrune && sett.TelemetryPruneDays > 0)
          TelemetryDb.PruneOlderThan(sett.TelemetryPruneDays, deleteFiles: true);
        if (sett.TelemetryDatabaseMaxSizeMb > 0)
          TelemetryDb.PruneToMaxSize(sett.TelemetryDatabaseMaxSizeMb, deleteFiles: true);
      }
      catch (Exception e)
      {
        Log.Error(e, "Telemetry database maintenance failed");
      }
    }

    private void MaybeMaintainDatabase()
    {
      if (++InsertsSinceMaintenance < 100) return;
      InsertsSinceMaintenance = 0;
      ApplyDatabaseMaintenance();
    }

    private void CloseTelemetryDatabase()
    {
      TelemetryDb?.Dispose();
      TelemetryDb = null;
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           view settings
    // ----------------------------------------------------------------------------------------------------
    private void InitViewControls()
    {
      RestoringView = true;
      try
      {
        ViewModeCombo.Items.Clear();
        ViewModeCombo.Items.Add("View by date");
        ViewModeCombo.Items.Add("View by satellite");
        ViewModeCombo.SelectedIndex = ctx.Settings.Telemetry.ViewMode == TelemetryViewMode.Satellite ? 1 : 0;

        ViewAgeCombo.Items.Clear();
        ViewAgeCombo.Items.Add("1 day");
        ViewAgeCombo.Items.Add("7 days");
        ViewAgeCombo.Items.Add("14 days");
        ViewAgeCombo.Items.Add("30 days");
        ViewAgeCombo.Items.Add("All");
        ViewAgeCombo.SelectedIndex = ctx.Settings.Telemetry.ViewAgeFilter switch
        {
          TelemetryAgeFilter.Day1 => 0,
          TelemetryAgeFilter.Days14 => 2,
          TelemetryAgeFilter.Days30 => 3,
          TelemetryAgeFilter.All => 4,
          _ => 1
        };

        RefreshSatelliteCombo();
        ViewSatCombo.Enabled = ViewModeCombo.SelectedIndex == 1;
      }
      finally { RestoringView = false; }
    }

    private void RefreshSatelliteCombo()
    {
      string? keep = ctx.Settings.Telemetry.ViewSatelliteId;
      if (ViewSatCombo.SelectedItem is TelemetrySatChoice current) keep = current.Key;

      bool restore = RestoringView;
      RestoringView = true;
      try
      {
        ViewSatCombo.Items.Clear();
        if (TelemetryDb == null) return;
        foreach (var sat in TelemetryDb.ListSatellites())
          ViewSatCombo.Items.Add(sat);

        if (ViewSatCombo.Items.Count == 0) return;
        int index = 0;
        for (int i = 0; i < ViewSatCombo.Items.Count; i++)
          if (ViewSatCombo.Items[i] is TelemetrySatChoice c && c.Key == keep) { index = i; break; }
        ViewSatCombo.SelectedIndex = index;
      }
      finally { RestoringView = restore; }
    }

    private void SaveViewSettings()
    {
      ctx.Settings.Telemetry.ViewMode = ViewModeCombo.SelectedIndex == 1
        ? TelemetryViewMode.Satellite : TelemetryViewMode.Date;
      ctx.Settings.Telemetry.ViewAgeFilter = ViewAgeCombo.SelectedIndex switch
      {
        0 => TelemetryAgeFilter.Day1,
        2 => TelemetryAgeFilter.Days14,
        3 => TelemetryAgeFilter.Days30,
        4 => TelemetryAgeFilter.All,
        _ => TelemetryAgeFilter.Days7
      };
      if (ViewSatCombo.SelectedItem is TelemetrySatChoice sat)
        ctx.Settings.Telemetry.ViewSatelliteId = sat.Key;
      ctx.Settings.SaveToFile();
    }

    private DateTime? ViewSinceUtc()
    {
      int days = (int)ctx.Settings.Telemetry.ViewAgeFilter;
      return days <= 0 ? null : DateTime.UtcNow.AddDays(-days);
    }

    private string? ViewSatKey()
    {
      if (ctx.Settings.Telemetry.ViewMode != TelemetryViewMode.Satellite) return null;
      return string.IsNullOrEmpty(ctx.Settings.Telemetry.ViewSatelliteId)
        ? null : ctx.Settings.Telemetry.ViewSatelliteId;
    }

    private bool MatchesCurrentView(DecodeSnapshot snapshot, DateTime utc)
    {
      var since = ViewSinceUtc();
      if (since is DateTime t && utc < t) return false;
      string? satKey = ViewSatKey();
      if (satKey == null) return true;
      if (satKey == "terrestrial") return snapshot.Transmitter == null;
      string? key = SatKey(snapshot.Satellite, snapshot.Transmitter);
      return key == satKey;
    }

    private void ViewModeCombo_SelectedIndexChanged(object? sender, EventArgs e)
    {
      if (RestoringView) return;
      ViewSatCombo.Enabled = ViewModeCombo.SelectedIndex == 1;
      SaveViewSettings();
      RebuildTreeFromDatabase();
    }

    private void ViewSatCombo_SelectedIndexChanged(object? sender, EventArgs e)
    {
      if (RestoringView) return;
      SaveViewSettings();
      if (ViewModeCombo.SelectedIndex == 1) RebuildTreeFromDatabase();
    }

    private void ViewAgeCombo_SelectedIndexChanged(object? sender, EventArgs e)
    {
      if (RestoringView) return;
      SaveViewSettings();
      RebuildTreeFromDatabase();
    }

    private void SkyHeatBtn_Click(object? sender, EventArgs e)
    {
      if (TelemetryDb == null) return;
      RunWithWaitCursor(ShowSkyHeatmap);
    }

    private void ShowSkyHeatmap()
    {
      var visible = CollectVisibleFrameIds();
      var points = new List<(double AzimuthDeg, double ElevationDeg)>();
      int visibleFrames = 0;
      int missingSky = 0;
      foreach (var row in TelemetryDb!.LoadFrameSkyInfo(ViewSinceUtc(), ViewSatKey()))
      {
        if (!visible.Contains(row.Id)) continue;
        visibleFrames++;
        if (!IsSuccessfulFrame(row.CrcValid, row.Crc)) continue;
        if (row.AzimuthDeg is double az && row.ElevationDeg is double el && el >= 0 && el <= 90)
          points.Add((az, el));
        else
          missingSky++;
      }

      if (SkyHeatmapForm == null || SkyHeatmapForm.IsDisposed)
        SkyHeatmapForm = new TelemetrySkyHeatmapForm();
      SkyHeatmapForm.ShowPoints(points, visibleFrames, missingSky);
      if (!SkyHeatmapForm.Visible) SkyHeatmapForm.Show(this);
      else SkyHeatmapForm.BringToFront();
    }

    private static bool IsSuccessfulFrame(int? crcValid, string? crc) =>
      crcValid == 1 || (crcValid == null && !string.Equals(crc, "FAIL", StringComparison.OrdinalIgnoreCase));

    private HashSet<long> CollectVisibleFrameIds()
    {
      var ids = new HashSet<long>();
      foreach (var pass in PassRoots)
      {
        if (pass.TreeView == null) continue;
        if (pass.Tag is TxPassInfo info && info.PendingEntries != null)
        {
          foreach (var entry in info.PendingEntries)
            if (entry.Kind == TelemetryEntryKind.Frame) ids.Add(entry.Id);
          continue;
        }
        CollectVisibleEntryIds(pass, ids);
      }
      return ids;
    }

    private static void CollectVisibleEntryIds(TreeNode node, HashSet<long> ids)
    {
      foreach (TreeNode child in node.Nodes)
      {
        if (child.TreeView == null) continue;
        if (long.TryParse(child.Name, out long id)) ids.Add(id);
        CollectVisibleEntryIds(child, ids);
      }
    }

    private void RunWithWaitCursor(Action action)
    {
      bool previous = UseWaitCursor;
      bool previousApp = Application.UseWaitCursor;
      UseWaitCursor = true;
      Application.UseWaitCursor = true;
      Cursor.Current = Cursors.WaitCursor;
      ViewModeCombo.Enabled = false;
      ViewSatCombo.Enabled = false;
      ViewAgeCombo.Enabled = false;
      Update();
      try { action(); }
      finally
      {
        ViewModeCombo.Enabled = true;
        ViewAgeCombo.Enabled = true;
        ViewSatCombo.Enabled = ViewModeCombo.SelectedIndex == 1;
        UseWaitCursor = previous;
        Application.UseWaitCursor = previousApp;
        Cursor.Current = Cursors.Default;
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           rebuild tree
    // ----------------------------------------------------------------------------------------------------
    private void RebuildTreeFromDatabase()
    {
      if (TelemetryDb == null) return;
      RunWithWaitCursor(RebuildTreeFromDatabaseCore);
    }

    private void RebuildTreeFromDatabaseCore()
    {
      treeView1.BeginUpdate();
      try
      {
        Current = null;
        ReleaseRestoredImages();
        HiddenNodes.Clear();
        PassRoots.Clear();
        treeView1.Nodes.Clear();
        ShowTelemetryText();
        ImageBox.Image = null;
        richTextBox1.Clear();

        var since = ViewSinceUtc();
        var satKey = ViewSatKey();
        var passes = TelemetryDb.LoadPasses(since, satKey);
        var entries = TelemetryDb.LoadTreeEntries(since, satKey);
        var entriesByPass = entries.GroupBy(e => e.PassId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var pass in passes)
        {
          if (!entriesByPass.TryGetValue(pass.Id, out var passEntries) || passEntries.Count == 0)
            continue;
          var node = BuildPassNode(pass, passEntries);
          PassRoots.Add(node);
          treeView1.Nodes.Add(node);
        }

        if (FilterActive) ApplyTreeFilter();
      }
      finally { treeView1.EndUpdate(); }

      RefreshSatelliteCombo();
    }

    private TreeNode BuildPassNode(TelemetryPassRecord pass, List<TelemetryEntryRecord> entries)
    {
      var sat = FindSatellite(pass.SatId, pass.Norad);
      var tx = FindTransmitter(sat, entries.Select(e => e.TransmitterUuid).FirstOrDefault(u => !string.IsNullOrEmpty(u)));
      var info = new TxPassInfo(sat, tx, pass.Orbit, pass.TerrestrialHz, null,
        pass.MaxElevationDeg ?? double.NaN)
      {
        StartTime = pass.StartUtc,
        BurstCount = pass.BurstCount,
        FrameCount = pass.FrameCount,
        ImageCount = pass.ImageCount,
        MaxSnrDb = pass.MaxSnrDb ?? double.NaN,
        HasValidFrame = true,
        Discovered = pass.Discovered,
        DbPassId = pass.Id,
        PendingEntries = entries,
        ChildrenLoaded = false
      };
      RestoreSources(info, pass.SourcesJson, sat);

      string name = pass.TerrestrialHz > 0 ? DescribeTerrestrial(pass.TerrestrialHz)
        : pass.SatName ?? sat?.name ?? "Unknown";
      var passNode = new TreeNode(FormatPassTitle(info, name)) { Tag = info, Name = pass.Id.ToString() };
      // a dummy child keeps the expand glyph until the real frames are filled in
      passNode.Nodes.Add(new TreeNode());
      return passNode;
    }

    private void MaterializeAllPasses()
    {
      foreach (var root in PassRoots)
        if (root.Tag is TxPassInfo info)
          MaterializePassChildren(root, info);
      foreach (var hidden in HiddenNodes)
        if (hidden.Node.Tag is TxPassInfo info)
          MaterializePassChildren(hidden.Node, info);
    }

    private void MaterializePassChildren(TreeNode passNode, TxPassInfo info)
    {
      if (info.ChildrenLoaded) return;
      info.ChildrenLoaded = true;
      var entries = info.PendingEntries;
      info.PendingEntries = null;
      passNode.Nodes.Clear();
      if (entries == null || entries.Count == 0) return;

      var nodesById = new Dictionary<long, TreeNode>();
      foreach (var entry in entries.Where(e => e.ParentId == null))
      {
        var leaf = BuildEntryNode(entry);
        passNode.Nodes.Add(leaf);
        nodesById[entry.Id] = leaf;
        NoteRestoredMedia(info, leaf, entry.Kind);
      }
      foreach (var entry in entries.Where(e => e.ParentId != null))
      {
        var leaf = BuildEntryNode(entry);
        if (entry.ParentId is long parentId && nodesById.TryGetValue(parentId, out var parent))
          parent.Nodes.Add(leaf);
        else
          passNode.Nodes.Add(leaf);
        nodesById[entry.Id] = leaf;
        NoteRestoredMedia(info, leaf, entry.Kind);
      }
    }

    private static void NoteRestoredMedia(TxPassInfo info, TreeNode node, TelemetryEntryKind kind)
    {
      if (kind == TelemetryEntryKind.Ssdv) info.LastImageNode = node;
      else if (kind == TelemetryEntryKind.Voice) info.LastVoiceNode = node;
    }

    private TreeNode BuildEntryNode(TelemetryEntryRecord entry)
    {
      var node = new TreeNode(entry.NodeText ?? entry.Kind.ToString())
      {
        Name = entry.Id.ToString(),
        Tag = entry
      };

      if (entry.Kind == TelemetryEntryKind.Ssdv)
      {
        node.Tag = new RestoredImageInfo(entry);
        node.ContextMenuStrip = ImageMenu;
      }
      else if (entry.Kind == TelemetryEntryKind.Sstv)
      {
        node.Tag = new RestoredImageInfo(entry);
        node.ContextMenuStrip = ImageMenu;
      }
      else if (entry.Kind == TelemetryEntryKind.Voice)
      {
        node.Tag = new RestoredVoiceInfo(entry);
        node.ContextMenuStrip = VoiceMenu;
      }
      else if (entry.Kind == TelemetryEntryKind.Fm)
        node.Tag = entry.DetailText ?? "";

      return node;
    }

    private string BuildStoredFrameText(TelemetryEntryRecord entry)
    {
      if (!string.IsNullOrEmpty(entry.DetailText) && entry.Imported)
        return entry.DetailText;

      var raw = entry.RawBytes ?? entry.PayloadBytes ?? [];
      var payload = entry.AddressLen > 0 && raw.Length >= entry.AddressLen
        ? raw.Skip(entry.AddressLen).ToArray()
        : entry.PayloadBytes ?? raw;

      string tlm = "";
      var fields = new List<string>();
      if (!string.IsNullOrEmpty(entry.Address)) fields.Add($"  Address: {entry.Address}");
      if (!string.IsNullOrEmpty(entry.DecodedFieldsJson))
      {
        try
        {
          var obj = JObject.Parse(entry.DecodedFieldsJson);
          foreach (var p in obj.Properties())
            fields.Add($"  {p.Name}: {p.Value}");
        }
        catch { }
      }
      if (fields.Count > 0) tlm = "PAYLOAD:\n" + string.Join("\n", fields) + "\n\n";

      string chars = new string(payload.Select(b => b >= 0x20 && b < 0x7f ? (char)b : '.').ToArray());
      string asc = "ASCII:\n";
      for (int i = 0; i < chars.Length; i += 28)
        asc += "  " + chars.Substring(i, Math.Min(28, chars.Length - i)) + "\n";
      asc += "\n";

      string hex = "HEX:\n";
      for (int i = 0; i < payload.Length; i += 8)
        hex += $"  {i:X3}  " + string.Join(" ", payload.Skip(i).Take(8).Select(b => b.ToString("X2"))) + "\n";
      hex += "\n";

      string rawHex = "RAW:\n";
      for (int i = 0; i < raw.Length; i += 8)
        rawHex += $"  {i:X3}  " + string.Join(" ", raw.Skip(i).Take(8).Select(b => b.ToString("X2"))) + "\n";
      rawHex += "\n";

      string meta = "META:\n" +
        $"  Time: {ClockWidget.Stamp(entry.Utc, "yyyy-MM-dd HH:mm:ss")}\n" +
        (entry.Orbit > 0 ? $"  Orbit: {entry.Orbit}\n" : "") +
        (entry.ElevationDeg is double el ? $"  Elevation: {el:F1}°\n" : "") +
        (entry.AzimuthDeg is double az ? $"  Azimuth: {az:F1}°\n" : "") +
        $"  Bytes: {entry.ByteLength ?? raw.Length}\n" +
        (entry.CfoHz is double cfo ? $"  CFO: {cfo:F1} Hz\n" : "") +
        (entry.SnrDb is double snr ? $"  SNR: {snr:F1} dB\n" : "") +
        $"  CRC: {entry.Crc ?? "n/a"}\n" +
        (entry.CorrectedBits is int corr ? $"  Corrections: {corr}\n" : "") +
        (entry.ErasedBytes is int erasures ? $"  Erasures: {erasures}\n" : "") +
        (string.IsNullOrEmpty(entry.FrameNote) ? "" : $"  Note: {entry.FrameNote}\n") +
        "\n" +
        (string.IsNullOrEmpty(entry.Modulation) ? "" : $"  Modulation: {entry.Modulation}\n") +
        (string.IsNullOrEmpty(entry.Framing) ? "" : $"  Framing: {entry.Framing}\n") +
        (entry.Baud is double baud ? $"  Baud rate: {baud}\n" : "") +
        (entry.DeviationHz is double dev ? $"  Deviation, Hz: {dev}\n" : "") +
        (entry.AfCarrierHz is double af ? $"  AF carrier, Hz: {af}\n" : "") +
        (entry.Manchester is bool man ? $"  Manchester: {(man ? "On" : "Off")}\n" : "") +
        (entry.Differential is bool diff ? $"  Precoding (diff.): {(diff ? "On" : "Off")}\n" : "") +
        (string.IsNullOrEmpty(entry.TelemetryFormat) ? "" : $"  Telemetry format: {entry.TelemetryFormat}\n");

      return tlm + asc + hex + rawHex + meta;
    }

    private string StoredFrameDetail(TelemetryEntryRecord entry)
    {
      if (!string.IsNullOrEmpty(entry.DetailText)) return entry.DetailText;
      var full = TelemetryDb?.GetEntry(entry.Id) ?? entry;
      return BuildStoredFrameText(full);
    }

    private void EnsureStoredNodeReady(TreeNode node)
    {
      if (node.Tag is TelemetryEntryRecord stored && stored.Kind == TelemetryEntryKind.Frame)
      {
        node.Tag = StoredFrameDetail(stored);
        return;
      }

      if (node.Tag is not RestoredImageInfo restored || restored.Entry.Kind != TelemetryEntryKind.Ssdv)
        return;

      var entry = restored.Entry;
      if ((string.IsNullOrEmpty(entry.SidecarPath) || !File.Exists(entry.SidecarPath))
        && TelemetryDb?.GetEntry(entry.Id) is { } full)
        entry = full;
      if (RestoreSsdvImage(entry) is { } ssdv)
        node.Tag = ssdv;
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           persist
    // ----------------------------------------------------------------------------------------------------
    private long PersistPass(TxPassInfo info)
    {
      if (TelemetryDb == null) return 0;
      var sat = info.Satellite ?? info.Transmitter?.Satellite;
      var rec = new TelemetryPassRecord
      {
        Id = info.DbPassId,
        StartUtc = info.StartTime,
        SatId = sat?.sat_id,
        Norad = sat?.norad_cat_id,
        SatName = sat?.name ?? (info.Transmitter == null ? DescribeTerrestrial(info.TerrestrialHz) : null),
        Orbit = info.Orbit,
        MaxElevationDeg = double.IsNaN(info.MaxElevationDeg) ? null : info.MaxElevationDeg,
        TerrestrialHz = info.TerrestrialHz,
        Discovered = info.Discovered,
        BurstCount = info.BurstCount,
        FrameCount = info.FrameCount,
        ImageCount = info.ImageCount,
        MaxSnrDb = double.IsNaN(info.MaxSnrDb) ? null : info.MaxSnrDb,
        SourcesJson = TelemetryDatabase.SourcesJson(info.Sources.Select(s =>
          (s.Tx?.uuid, s.Tx?.description, s.Params == null ? null : DescribeSignalParamsOrUnknown(s.Params))))
      };
      string key = TelemetryDatabase.PassKey(rec.SatId, rec.Orbit, rec.TerrestrialHz, rec.StartUtc);
      info.DbPassId = TelemetryDb.UpsertPass(rec, key);
      return info.DbPassId;
    }

    private void PersistPassStats(TxPassInfo info)
    {
      if (TelemetryDb == null || info.DbPassId <= 0) return;
      var sat = info.Satellite ?? info.Transmitter?.Satellite;
      string key = TelemetryDatabase.PassKey(sat?.sat_id, info.Orbit, info.TerrestrialHz, info.StartTime);
      TelemetryDb.UpdatePassStats(info.DbPassId, info.BurstCount, info.FrameCount, info.ImageCount,
        double.IsNaN(info.MaxSnrDb) ? null : info.MaxSnrDb,
        double.IsNaN(info.MaxElevationDeg) ? null : info.MaxElevationDeg,
        info.Orbit, info.Discovered,
        TelemetryDatabase.SourcesJson(info.Sources.Select(s =>
          (s.Tx?.uuid, s.Tx?.description, s.Params == null ? null : DescribeSignalParamsOrUnknown(s.Params)))),
        key);
    }

    private long PersistFrame(Frame frame, DecodeSnapshot snapshot, TxPassInfo pass, TreeNode frameNode,
      string addr, int addrLen, string frameText, FrameRouting routing, ImagePacketCheck? imageCheck,
      long? parentId)
    {
      if (TelemetryDb == null) return 0;
      PersistPass(pass);

      var obs = ObserveNow(snapshot.Satellite ?? snapshot.Transmitter?.Satellite);
      var raw = frame.Bytes ?? [];
      var payload = addrLen > 0 && raw.Length >= addrLen ? raw.Skip(addrLen).ToArray() : raw;
      var sat = snapshot.Satellite ?? snapshot.Transmitter?.Satellite;
      var p = snapshot.SignalParams;

      string? fieldsJson = null;
      var def = FormatFor(snapshot);
      if (def != null)
      {
        var record = VE3NEA.SkyTlm.Telemetry.TelemetryParser.Parse(def, raw);
        if (record != null)
          fieldsJson = JsonConvert.SerializeObject(record.Fields.ToDictionary(f => f.Name, f =>
            f.Units.Length > 0 ? $"{f.Value} {f.Units}" : f.Value?.ToString() ?? ""));
      }

      var entry = new TelemetryEntryRecord
      {
        PassId = pass.DbPassId,
        ParentId = parentId,
        Kind = TelemetryEntryKind.Frame,
        Utc = DateTime.UtcNow,
        SatId = sat?.sat_id,
        Norad = sat?.norad_cat_id,
        SatName = sat?.name ?? (snapshot.Transmitter == null ? DescribeTerrestrial(snapshot.TerrestrialHz) : null),
        TransmitterUuid = snapshot.Transmitter?.uuid,
        TransmitterDesc = snapshot.Transmitter?.description,
        Orbit = pass.Orbit,
        ElevationDeg = obs.Elevation,
        AzimuthDeg = obs.Azimuth,
        TerrestrialHz = snapshot.TerrestrialHz,
        ByteLength = frame.Length,
        Address = string.IsNullOrEmpty(addr) ? null : addr,
        AddressLen = addrLen,
        RawBytes = raw,
        PayloadBytes = payload,
        Hex = frame.Hex,
        Ascii = frame.Ascii,
        CfoHz = frame.CfoHz,
        SnrDb = frame.SnrDb,
        Crc = frame.CrcValid switch { true => "OK", false => "FAIL", null => "n/a" },
        CrcValid = frame.CrcValid is bool ok ? (ok ? 1 : 0) : null,
        Fcs = frame.Fcs,
        CorrectedBits = frame.CorrectedBits,
        ErasedBytes = frame.ErasedBytes,
        FrameNote = string.IsNullOrEmpty(frame.Note) ? null : frame.Note,
        BurstIndex = frame.BurstIndex,
        TimeSeconds = frame.TimeSeconds,
        SoftBitOffset = frame.SoftBitOffset,
        SoftBitEnd = frame.SoftBitEnd,
        FrameFraming = frame.Framing.ToString(),
        Modulation = p.Modulation.ToString(),
        Framing = p.Framing.ToString(),
        Baud = p.ResolvedBaud ?? p.Baud,
        DeviationHz = p.ResolvedDeviation ?? p.Deviation,
        AfCarrierHz = p.AfCarrier,
        Manchester = p.Manchester,
        Differential = p.Differential,
        TelemetryFormat = def?.Id,
        DecodedFieldsJson = fieldsJson,
        FragmentOutcome = DescribeFragmentOutcome(routing, imageCheck).Trim(),
        NodeText = frameNode.Text,
        DetailText = frameText
      };
      long id = TelemetryDb.InsertEntry(entry);
      frameNode.Name = id.ToString();
      MaybeMaintainDatabase();
      RefreshSatelliteComboIfNew(entry.SatId, entry.SatName);
      return id;
    }

    private long PersistMedia(TelemetryEntryKind kind, DecodeSnapshot snapshot, TxPassInfo pass, TreeNode node,
      DateTime utc, string? filePath, string? sidecarPath, string detail, object meta, long? existingId = null)
    {
      if (TelemetryDb == null) return existingId ?? 0;
      PersistPass(pass);
      var obs = ObserveNow(snapshot.Satellite ?? snapshot.Transmitter?.Satellite);
      var sat = snapshot.Satellite ?? snapshot.Transmitter?.Satellite;
      var entry = new TelemetryEntryRecord
      {
        Id = existingId ?? 0,
        PassId = pass.DbPassId,
        Kind = kind,
        Utc = utc,
        SatId = sat?.sat_id,
        Norad = sat?.norad_cat_id,
        SatName = sat?.name ?? (snapshot.Transmitter == null ? DescribeTerrestrial(snapshot.TerrestrialHz) : null),
        TransmitterUuid = snapshot.Transmitter?.uuid,
        TransmitterDesc = snapshot.Transmitter?.description,
        Orbit = pass.Orbit,
        ElevationDeg = obs.Elevation,
        AzimuthDeg = obs.Azimuth,
        TerrestrialHz = snapshot.TerrestrialHz,
        NodeText = node.Text,
        DetailText = detail,
        FilePath = filePath,
        SidecarPath = sidecarPath,
        MediaMetaJson = JsonConvert.SerializeObject(meta)
      };
      if (entry.Id > 0) TelemetryDb.UpdateEntry(entry);
      else entry.Id = TelemetryDb.InsertEntry(entry);
      node.Name = entry.Id.ToString();
      MaybeMaintainDatabase();
      RefreshSatelliteComboIfNew(entry.SatId, entry.SatName);
      return entry.Id;
    }

    private void RefreshSatelliteComboIfNew(string? satId, string? satName)
    {
      string key = string.IsNullOrEmpty(satId) ? "terrestrial" : satId;
      foreach (var item in ViewSatCombo.Items)
        if (item is TelemetrySatChoice c && c.Key == key) return;
      RefreshSatelliteCombo();
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           delete
    // ----------------------------------------------------------------------------------------------------
    private void MenuStrip_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
      DeleteMNU.Enabled = treeView1.SelectedNode != null;
    }

    private void DeleteMNU_Click(object? sender, EventArgs e)
    {
      var node = treeView1.SelectedNode;
      if (node == null) return;
      DeleteTreeNode(node);
    }

    private void DeleteTreeNode(TreeNode node)
    {
      if (TelemetryDb == null) return;
      if (MessageBox.Show("Delete the selected telemetry?", "SkyRoof",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

      RunWithWaitCursor(() =>
      {
        ReleaseDisplayedMedia(node);
        try
        {
          if (node.Level == 0 && long.TryParse(node.Name, out long passId))
            TelemetryDb.DeletePass(passId, deleteFiles: true);
          else if (long.TryParse(node.Name, out long entryId))
            TelemetryDb.DeleteEntry(entryId, deleteFiles: true);
        }
        catch (Exception ex)
        {
          Log.Error(ex, "Failed to delete telemetry");
        }

        RemoveDeletedNode(node);
        RefreshSatelliteCombo();
      });
    }

    private void ReleaseDisplayedMedia(TreeNode node)
    {
      ImageBox.Image = null;
      ShowTelemetryText();
      richTextBox1.Clear();
      ReleaseRestoredImages(node);
    }

    private void ReleaseRestoredImages()
    {
      foreach (var root in PassRoots) ReleaseRestoredImages(root);
      foreach (var hidden in HiddenNodes) ReleaseRestoredImages(hidden.Node);
    }

    private static void ReleaseRestoredImages(TreeNode node)
    {
      if (node.Tag is RestoredImageInfo image) image.ReleaseBitmap();
      else if (node.Tag is SsdvImageInfo ssdv)
      {
        ssdv.Bitmap?.Dispose();
        ssdv.Bitmap = null;
      }
      foreach (TreeNode child in node.Nodes) ReleaseRestoredImages(child);
    }

    private void RemoveDeletedNode(TreeNode node)
    {
      var pass = node.Level == 0 ? node : node.Parent;
      if (node.Level == 0)
      {
        PassRoots.Remove(node);
        HiddenNodes.RemoveAll(h => h.Node == node || h.Parent == node);
      }
      else
        HiddenNodes.RemoveAll(h => h.Node == node || h.Parent == node);

      node.Remove();
      if (pass != null && pass.Level == 0 && pass.Nodes.Count == 0 && !HiddenNodes.Any(h => h.Parent == pass))
      {
        PassRoots.Remove(pass);
        HiddenNodes.RemoveAll(h => h.Node == pass);
        pass.Remove();
      }

      Current = null;
      ShowTelemetryText();
      ImageBox.Image = null;
      richTextBox1.Clear();
    }


    // ----------------------------------------------------------------------------------------------------
    //                                           lookup
    // ----------------------------------------------------------------------------------------------------
    private (double? Elevation, double? Azimuth) ObserveNow(SatnogsDbSatellite? sat)
    {
      if (sat == null) return (null, null);
      TopocentricObservation? obs = ctx.SdrPasses?.ObserveSatellite(sat, DateTime.UtcNow);
      if (obs == null) return (null, null);
      double el = obs.Elevation.Degrees;
      double az = obs.Azimuth.Degrees;
      return (double.IsNaN(el) ? null : el, double.IsNaN(az) ? null : az);
    }

    // rebuild the live SSDV node from the sidecar so Combine and Repair still have the fragments
    private SsdvImageInfo? RestoreSsdvImage(TelemetryEntryRecord entry)
    {
      try
      {
        JObject? json = null;
        if (!string.IsNullOrEmpty(entry.SidecarPath) && File.Exists(entry.SidecarPath))
          json = JObject.Parse(File.ReadAllText(entry.SidecarPath));
        else
        {
          string? meta = entry.MediaMetaJson ?? TelemetryDb?.GetEntry(entry.Id)?.MediaMetaJson;
          if (!string.IsNullOrEmpty(meta)) json = JObject.Parse(meta);
        }
        if (json == null) return null;
        if ((int?)json["Format"] != SidecarFormat) return null;
        string? format = (string?)json["Variant"];
        if (string.IsNullOrEmpty(format) || json["Packets"] is not JArray packets || packets.Count == 0)
          return null;

        var fragments = new List<ImageFragment>(packets.Count);
        foreach (var p in packets)
          fragments.Add(new ImageFragment(
            (int)p["Id"]!, Convert.FromBase64String((string)p["Data"]!), (int)p["Corrected"]!));

        int imageId = (int?)json["ImageId"] ?? 0;
        string? source = (string?)json["Source"];
        var receptions = new List<IReadOnlyList<ImageFragment>> { fragments };
        var product = format == RawJpegMerge.Format
          ? RawJpegMerge.Build(receptions, format, imageId, source)
          : format == Arica2ImageAssembler.Format
            ? Arica2ImageAssembler.Combine(receptions, imageId, source)
            : SsdvMerge.Build(receptions, format, source);

        var sat = FindSatellite(entry.SatId, entry.Norad ?? (int?)json["Norad"]);
        var tx = FindTransmitter(sat, entry.TransmitterUuid ?? (string?)json["TransmitterUuid"]);
        var signal = (tx != null ? SignalParamsResolver.Resolve(tx) : null)
          ?? new SignalParams(0, Modulation.FSK, Framing.Unknown, 48000, null);
        var snapshot = new DecodeSnapshot(sat, tx, signal, entry.Orbit, entry.TerrestrialHz);
        var info = new SsdvImageInfo(snapshot, product)
        {
          Final = true,
          SavedPath = entry.FilePath,
          SidecarPath = entry.SidecarPath
        };
        RenderImage(info, keepOnFailure: false);
        return info;
      }
      catch (Exception e)
      {
        Log.Warning(e, "Failed to restore SSDV image {Id} from its sidecar", entry.Id);
        return null;
      }
    }

    private SatnogsDbSatellite? FindSatellite(string? satId, int? norad)
    {
      if (!string.IsNullOrEmpty(satId) && satId != "terrestrial")
      {
        var sat = ctx.SatnogsDb.GetSatellite(satId);
        if (sat != null) return sat;
      }
      if (norad is int n)
        return ctx.SatnogsDb.Satellites.FirstOrDefault(s => s.norad_cat_id == n);
      return null;
    }

    private static SatnogsDbTransmitter? FindTransmitter(SatnogsDbSatellite? sat, string? uuid)
    {
      if (sat == null || string.IsNullOrEmpty(uuid)) return sat?.Transmitters.FirstOrDefault();
      return sat.Transmitters.FirstOrDefault(tx => tx.uuid == uuid) ?? sat.Transmitters.FirstOrDefault();
    }

    private void RestoreSources(TxPassInfo info, string? sourcesJson, SatnogsDbSatellite? sat)
    {
      if (string.IsNullOrEmpty(sourcesJson)) return;
      try
      {
        var arr = JArray.Parse(sourcesJson);
        foreach (var item in arr)
        {
          string? uuid = (string?)item["Uuid"];
          var tx = FindTransmitter(sat, uuid);
          info.NoteSource(tx, null);
        }
      }
      catch { }
    }

    private static long? NodeDbId(TreeNode? node) =>
      node != null && long.TryParse(node.Name, out long id) ? id : null;

    private static bool NodeDetached(TreeNode? node) =>
      node != null && node.TreeView == null && node.Parent == null;

    private static void RemoveNodeNamed(TreeNode parent, string name)
    {
      foreach (TreeNode child in parent.Nodes)
      {
        if (child.Name == name) { child.Remove(); return; }
        RemoveNodeNamed(child, name);
      }
    }
  }
}
