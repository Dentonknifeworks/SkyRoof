using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Serilog;
using VE3NEA;

namespace SkyRoof
{
  // one-shot import of the text archives and image/voice sidecars that existed before the database.
  // the daily frame logs never stored orbit, azimuth, or the AX.25 address bytes, so imported rows keep
  // what the files still have and leave those columns empty
  public static class TelemetryArchiveImport
  {
    private static readonly Regex HeaderRx = new(
      @"^(?<utc>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})Z\s+\([^)]+\)\s+(?:Sat: (?<sat>.+?)\s+Tx: ""(?<tx>.*)""\s+Uuid: (?<uuid>\S+)|(?<terr>Terrestrial .+?))\s+Frame: (?<len>\d+) bytes(?:\s+Addr: (?<addr>.+))?$",
      RegexOptions.Compiled);

    public static void ImportIfNeeded(TelemetryDatabase db, SatnogsDb? satDb)
    {
      if (db.GetMeta("archive_imported") != "1")
      {
        db.BeginBulk();
        try
        {
          int frames = ImportFrameLogs(db, satDb);
          int media = ImportMedia(db, satDb);
          db.SetMeta("archive_imported", "1");
          db.CommitBulk();
          Log.Information("Imported {Frames} archived telemetry frames and {Media} media records into the telemetry database",
            frames, media);
        }
        catch (Exception e)
        {
          db.RollbackBulk();
          Log.Error(e, "Failed to import archived telemetry into the database");
        }
      }

      int removed = db.PurgeImportedSstvWithoutImage();
      if (removed > 0)
        Log.Information("Removed {Count} imported SSTV entries that have no image file", removed);
    }

    private static int ImportFrameLogs(TelemetryDatabase db, SatnogsDb? satDb)
    {
      string folder = Path.Combine(Utils.GetUserDataFolder(), "TelemetryDecodes");
      if (!Directory.Exists(folder)) return 0;

      int count = 0;
      var passIds = new Dictionary<string, (long Id, DateTime Start, int Frames)>();

      foreach (string file in Directory.EnumerateFiles(folder, "frames_*.txt").OrderBy(f => f))
      {
        foreach (var record in ReadFrameRecords(file))
        {
          var sat = FindSatellite(satDb, record.SatName, record.Uuid);
          string satId = sat?.sat_id ?? record.SatName ?? (record.TerrestrialHz > 0 ? "terrestrial" : "unknown");
          string passKey = satId + "|import|" + record.Utc.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
          if (!passIds.TryGetValue(passKey, out var pass))
          {
            var passRec = new TelemetryPassRecord
            {
              StartUtc = record.Utc,
              SatId = sat?.sat_id ?? (record.TerrestrialHz > 0 ? null : satId),
              Norad = sat?.norad_cat_id,
              SatName = sat?.name ?? record.SatName ?? record.TerrestrialLabel,
              Orbit = 0,
              TerrestrialHz = record.TerrestrialHz,
              FrameCount = 0
            };
            pass.Id = db.UpsertPass(passRec, passKey);
            pass.Start = record.Utc;
            pass.Frames = 0;
          }

          byte[]? payload = ParseHexDump(record.Hex);
          byte[]? raw = ParseHexDump(record.RawHex) ?? payload;
          int addrLen = raw != null && payload != null && raw.Length > payload.Length ? raw.Length - payload.Length : 0;
          var entry = new TelemetryEntryRecord
          {
            PassId = pass.Id,
            Kind = TelemetryEntryKind.Frame,
            Utc = record.Utc,
            SatId = sat?.sat_id,
            Norad = sat?.norad_cat_id,
            SatName = sat?.name ?? record.SatName ?? record.TerrestrialLabel,
            TransmitterUuid = record.Uuid,
            TransmitterDesc = record.Tx,
            Orbit = record.Orbit,
            ElevationDeg = record.ElevationDeg,
            AzimuthDeg = record.AzimuthDeg,
            TerrestrialHz = record.TerrestrialHz,
            ByteLength = record.Length,
            Address = record.Address,
            AddressLen = addrLen,
            RawBytes = raw,
            PayloadBytes = payload,
            Hex = payload == null ? record.Hex : Convert.ToHexString(payload),
            Ascii = payload == null ? record.Ascii : ToAscii(payload),
            CfoHz = record.CfoHz,
            SnrDb = record.SnrDb,
            Crc = record.Crc,
            CrcValid = record.Crc == "OK" ? 1 : record.Crc == "FAIL" ? 0 : null,
            CorrectedBits = record.Corrections,
            ErasedBytes = record.Erasures,
            Modulation = record.Modulation,
            Framing = record.Framing,
            Baud = record.Baud,
            DeviationHz = record.Deviation,
            AfCarrierHz = record.AfCarrier,
            Manchester = record.Manchester,
            Differential = record.Differential,
            TelemetryFormat = record.Format,
            DecodedFieldsJson = record.PayloadFields.Count == 0 ? null : Newtonsoft.Json.JsonConvert.SerializeObject(record.PayloadFields),
            NodeText = $"{record.Utc:HH:mm:ss}  {record.Length} bytes  {record.Address}".Trim(),
            DetailText = record.DetailText,
            Imported = true
          };
          db.InsertEntry(entry);
          pass.Frames++;
          passIds[passKey] = pass;
          db.UpdatePassStats(pass.Id, 0, pass.Frames, 0, null, null, 0, false, null, passKey);
          count++;
        }
      }

      return count;
    }

    private static int ImportMedia(TelemetryDatabase db, SatnogsDb? satDb)
    {
      int count = 0;
      count += ImportSidecarFolder(db, satDb, "SstvImages", TelemetryEntryKind.Sstv, "*.json");
      count += ImportSidecarFolder(db, satDb, "SsdvImages", TelemetryEntryKind.Ssdv, "*.json");
      count += ImportSidecarFolder(db, satDb, "Codec2Voice", TelemetryEntryKind.Voice, "*.json");
      return count;
    }

    private static int ImportSidecarFolder(TelemetryDatabase db, SatnogsDb? satDb, string folderName,
      TelemetryEntryKind kind, string pattern)
    {
      string folder = Path.Combine(Utils.GetUserDataFolder(), folderName);
      if (!Directory.Exists(folder)) return 0;

      int count = 0;
      foreach (string sidecar in Directory.EnumerateFiles(folder, pattern))
      {
        try
        {
          var json = JObject.Parse(File.ReadAllText(sidecar));
          string? mediaPath = FindMediaFile(sidecar, kind);
          // sidecar JSON can outlive the PNG; those records have nothing to show
          if (kind == TelemetryEntryKind.Sstv && (mediaPath == null || ((int?)json["ValidRows"] ?? 0) <= 0))
            continue;

          DateTime utc = ReadUtc(json);
          string? satName = (string?)json["Satellite"];
          int? norad = (int?)json["Norad"];
          string? uuid = (string?)json["TransmitterUuid"];
          var sat = FindSatellite(satDb, satName, uuid) ?? FindSatelliteByNorad(satDb, norad);
          string satId = sat?.sat_id ?? satName ?? "unknown";
          string passKey = satId + "|import|" + utc.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);

          var passRec = new TelemetryPassRecord
          {
            StartUtc = utc,
            SatId = sat?.sat_id,
            Norad = sat?.norad_cat_id ?? norad,
            SatName = sat?.name ?? satName,
            Orbit = 0
          };
          long passId = db.UpsertPass(passRec, passKey);
          double? elevation = (double?)json["ElevationDeg"];
          string node = kind switch
          {
            TelemetryEntryKind.Sstv => $"{utc:HH:mm:ss}  {(string?)json["Mode"]}  {(int?)json["ValidRows"]}/{(int?)json["Height"]} rows",
            TelemetryEntryKind.Voice => $"{utc:HH:mm:ss}  Voice  {(int?)json["SubFramesReceived"]} sub-frames, {(double?)json["DurationSeconds"]:0.0} s",
            _ => $"{utc:HH:mm:ss}  Image {(int?)json["ImageId"]}  {(int?)json["FragmentsReceived"]}/{(int?)json["FragmentsExpected"]} fragments"
          };

          db.InsertEntry(new TelemetryEntryRecord
          {
            PassId = passId,
            Kind = kind,
            Utc = utc,
            SatId = sat?.sat_id,
            Norad = sat?.norad_cat_id ?? norad,
            SatName = sat?.name ?? satName,
            TransmitterUuid = uuid,
            TransmitterDesc = (string?)json["Transmitter"],
            ElevationDeg = elevation,
            NodeText = node,
            DetailText = BuildMediaDetail(kind, json, mediaPath, sidecar),
            FilePath = mediaPath,
            SidecarPath = sidecar,
            MediaMetaJson = json.ToString(Newtonsoft.Json.Formatting.None),
            Imported = true
          });
          count++;
        }
        catch (Exception e)
        {
          Log.Warning(e, "Failed to import telemetry sidecar {File}", sidecar);
        }
      }
      return count;
    }

    private static string? FindMediaFile(string sidecar, TelemetryEntryKind kind)
    {
      string stem = Path.ChangeExtension(sidecar, null)!;
      string[] extensions = kind switch
      {
        TelemetryEntryKind.Sstv => [".png"],
        TelemetryEntryKind.Voice => [".wav"],
        _ => [".jpg", ".jpeg"]
      };
      foreach (string ext in extensions)
      {
        string path = stem + ext;
        if (File.Exists(path)) return path;
      }
      return null;
    }

    private static string BuildMediaDetail(TelemetryEntryKind kind, JObject json, string? mediaPath, string sidecar)
    {
      var sb = new StringBuilder();
      sb.AppendLine($"Sat: {(string?)json["Satellite"] ?? "Unknown"}");
      sb.AppendLine($"Tx: {(string?)json["Transmitter"]}");
      if (kind == TelemetryEntryKind.Sstv)
      {
        sb.AppendLine($"Mode: {(string?)json["Mode"]}");
        sb.AppendLine($"VIS: {((bool?)json["FromVis"] == true ? "decoded" : "not decoded, mode from sync cadence")}");
        sb.AppendLine($"Rows: {(int?)json["ValidRows"]} of {(int?)json["Height"]}");
        if ((double?)json["ElevationDeg"] is double el) sb.AppendLine($"Elevation: {el:F0}°");
        sb.AppendLine("Status: complete");
      }
      else if (kind == TelemetryEntryKind.Voice)
      {
        sb.AppendLine($"Duration: {(double?)json["DurationSeconds"]:0.0} s");
        sb.AppendLine($"Sub-frames: {(int?)json["SubFramesReceived"]} received, {(int?)json["SubFramesExpected"]} spanned");
        sb.AppendLine($"Numbered: {(int?)json["FirstNumber"]}..{(int?)json["LastNumber"]}");
        sb.AppendLine("Status: complete");
      }
      else
      {
        sb.AppendLine($"Image: {(int?)json["ImageId"]}");
        sb.AppendLine($"Fragments: {(int?)json["FragmentsReceived"]} of {(int?)json["FragmentsExpected"]}");
        sb.AppendLine($"Size: {(int?)json["Width"]}x{(int?)json["Height"]}");
        sb.AppendLine($"Status: {((bool?)json["Complete"] == true ? "complete" : "incomplete")}");
      }
      if (mediaPath != null) sb.AppendLine($"Saved: {mediaPath}");
      else sb.AppendLine($"Saved: {sidecar}");
      return sb.ToString();
    }

    private static DateTime ReadUtc(JObject json)
    {
      var token = json["Utc"];
      if (token == null) return DateTime.UtcNow;
      if (token.Type == JTokenType.Date) return token.Value<DateTime>().ToUniversalTime();
      return TelemetryDatabase.ParseUtc(token.ToString());
    }

    private static SatnogsDbSatellite? FindSatellite(SatnogsDb? satDb, string? name, string? uuid)
    {
      if (satDb == null) return null;
      if (!string.IsNullOrEmpty(uuid))
      {
        foreach (var sat in satDb.Satellites)
          if (sat.Transmitters.Any(tx => tx.uuid == uuid)) return sat;
      }
      if (string.IsNullOrEmpty(name)) return null;
      return satDb.Satellites.FirstOrDefault(s =>
        string.Equals(s.name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static SatnogsDbSatellite? FindSatelliteByNorad(SatnogsDb? satDb, int? norad)
    {
      if (satDb == null || norad == null) return null;
      return satDb.Satellites.FirstOrDefault(s => s.norad_cat_id == norad);
    }

    private sealed class ArchiveFrame
    {
      public DateTime Utc;
      public string? SatName;
      public string? Tx;
      public string? Uuid;
      public string? Address;
      public string? TerrestrialLabel;
      public double TerrestrialHz;
      public int Length;
      public string Hex = "";
      public string RawHex = "";
      public string Ascii = "";
      public string DetailText = "";
      public int Orbit;
      public double? ElevationDeg;
      public double? AzimuthDeg;
      public double? CfoHz;
      public double? SnrDb;
      public string? Crc;
      public int? Corrections;
      public int? Erasures;
      public string? Modulation;
      public string? Framing;
      public double? Baud;
      public double? Deviation;
      public double? AfCarrier;
      public bool? Manchester;
      public bool? Differential;
      public string? Format;
      public Dictionary<string, string> PayloadFields = new();
    }

    private static IEnumerable<ArchiveFrame> ReadFrameRecords(string file)
    {
      ArchiveFrame? current = null;
      var body = new StringBuilder();
      string section = "";

      using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
      using var reader = new StreamReader(stream);
      string? line;
      while ((line = reader.ReadLine()) != null)
      {
        var match = HeaderRx.Match(line);
        if (match.Success)
        {
          if (current != null)
          {
            FinishRecord(current, body.ToString());
            yield return current;
          }
          current = ParseHeader(match);
          body.Clear();
          section = "";
          continue;
        }

        if (current == null) continue;
        body.AppendLine(line);
        ParseBodyLine(current, line, ref section);
      }

      if (current != null)
      {
        FinishRecord(current, body.ToString());
        yield return current;
      }
    }

    private static ArchiveFrame ParseHeader(Match match)
    {
      var rec = new ArchiveFrame
      {
        Utc = DateTime.ParseExact(match.Groups["utc"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
          DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        Length = int.Parse(match.Groups["len"].Value, CultureInfo.InvariantCulture),
        Address = match.Groups["addr"].Success ? match.Groups["addr"].Value : null
      };
      if (match.Groups["sat"].Success)
      {
        rec.SatName = match.Groups["sat"].Value;
        rec.Tx = match.Groups["tx"].Value;
        rec.Uuid = match.Groups["uuid"].Value;
      }
      else
      {
        rec.TerrestrialLabel = match.Groups["terr"].Value;
        var hz = Regex.Match(rec.TerrestrialLabel, @"([\d.]+)\s*MHz");
        if (hz.Success) rec.TerrestrialHz = double.Parse(hz.Groups[1].Value, CultureInfo.InvariantCulture) * 1e6;
      }
      return rec;
    }

    private static void ParseBodyLine(ArchiveFrame rec, string line, ref string section)
    {
      if (line.StartsWith("PAYLOAD:")) { section = "PAYLOAD"; return; }
      if (line.StartsWith("ASCII:")) { section = "ASCII"; return; }
      if (line.StartsWith("HEX:")) { section = "HEX"; return; }
      if (line.StartsWith("RAW:")) { section = "RAW"; return; }
      if (line.StartsWith("META:")) { section = "META"; return; }

      if (section == "HEX" && line.StartsWith("  "))
        rec.Hex += line.Trim() + "\n";
      else if (section == "RAW" && line.StartsWith("  "))
        rec.RawHex += line.Trim() + "\n";
      else if (section == "ASCII" && line.StartsWith("  "))
        rec.Ascii += line.Substring(2);
      else if (section == "PAYLOAD" && line.StartsWith("  ") && line.Contains(':'))
      {
        int colon = line.IndexOf(':');
        rec.PayloadFields[line.Substring(2, colon - 2).Trim()] = line.Substring(colon + 1).Trim();
      }
      else if (section == "META")
      {
        string t = line.Trim();
        if (t.StartsWith("CFO:")) rec.CfoHz = ParseNumber(t, "CFO:", "Hz");
        else if (t.StartsWith("SNR:")) rec.SnrDb = ParseNumber(t, "SNR:", "dB");
        else if (t.StartsWith("CRC:")) rec.Crc = t.Substring(4).Trim();
        else if (t.StartsWith("Orbit:")) rec.Orbit = (int?)ParseNumber(t, "Orbit:", "") ?? 0;
        else if (t.StartsWith("Elevation:")) rec.ElevationDeg = ParseNumber(t, "Elevation:", "°");
        else if (t.StartsWith("Azimuth:")) rec.AzimuthDeg = ParseNumber(t, "Azimuth:", "°");
        else if (t.StartsWith("Corrections:")) rec.Corrections = (int?)ParseNumber(t, "Corrections:", "");
        else if (t.StartsWith("Erasures:")) rec.Erasures = (int?)ParseNumber(t, "Erasures:", "");
        else if (t.StartsWith("Modulation:")) rec.Modulation = t.Substring(11).Trim().TrimEnd('*').Trim();
        else if (t.StartsWith("Framing:")) rec.Framing = t.Substring(8).Trim().TrimEnd('*').Trim();
        else if (t.StartsWith("Baud rate:")) rec.Baud = ParseNumber(t, "Baud rate:", "");
        else if (t.StartsWith("Deviation, Hz:")) rec.Deviation = ParseNumber(t, "Deviation, Hz:", "");
        else if (t.StartsWith("AF carrier, Hz:")) rec.AfCarrier = ParseNumber(t, "AF carrier, Hz:", "");
        else if (t.StartsWith("Manchester:")) rec.Manchester = t.Contains("On");
        else if (t.StartsWith("Precoding (diff.):")) rec.Differential = t.Contains("On");
        else if (t.StartsWith("Telemetry format:")) rec.Format = t.Substring(17).Trim().TrimEnd('*').Trim();
      }
    }

    private static void FinishRecord(ArchiveFrame rec, string body)
    {
      rec.DetailText = body.TrimEnd() + "\n";
    }

    private static double? ParseNumber(string line, string prefix, string suffix)
    {
      string text = line.Substring(prefix.Length).Trim();
      if (suffix.Length > 0 && text.EndsWith(suffix)) text = text.Substring(0, text.Length - suffix.Length).Trim();
      text = text.TrimEnd('*').Trim();
      return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v
        : double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) ? v : null;
    }

    private static byte[]? ParseHexDump(string dump)
    {
      if (string.IsNullOrWhiteSpace(dump)) return null;
      var bytes = new List<byte>();
      foreach (string line in dump.Split('\n', StringSplitOptions.RemoveEmptyEntries))
      {
        string body = line.Trim();
        int space = body.IndexOf(' ');
        if (space >= 0) body = body.Substring(space).Trim();
        foreach (string tok in body.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
          if (tok.Length == 2 && byte.TryParse(tok, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            bytes.Add(b);
        }
      }
      return bytes.Count == 0 ? null : bytes.ToArray();
    }

    private static string ToAscii(byte[] bytes) =>
      new string(bytes.Select(b => b >= 0x20 && b < 0x7f ? (char)b : '.').ToArray());
  }
}
