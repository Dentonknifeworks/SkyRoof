using System.Globalization;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Serilog;
using VE3NEA;

namespace SkyRoof
{
  public enum TelemetryEntryKind
  {
    Frame,
    Sstv,
    Ssdv,
    Voice,
    Fm
  }

  public sealed class TelemetryPassRecord
  {
    public long Id;
    public DateTime StartUtc;
    public string? SatId;
    public int? Norad;
    public string? SatName;
    public int Orbit;
    public double? MaxElevationDeg;
    public double TerrestrialHz;
    public bool Discovered;
    public int BurstCount;
    public int FrameCount;
    public int ImageCount;
    public double? MaxSnrDb;
    public string? SourcesJson;
  }

  public sealed class TelemetryEntryRecord
  {
    public long Id;
    public long PassId;
    public long? ParentId;
    public TelemetryEntryKind Kind;
    public DateTime Utc;
    public string? SatId;
    public int? Norad;
    public string? SatName;
    public string? TransmitterUuid;
    public string? TransmitterDesc;
    public int Orbit;
    public double? ElevationDeg;
    public double? AzimuthDeg;
    public double TerrestrialHz;
    public int? ByteLength;
    public string? Address;
    public int AddressLen;
    public byte[]? RawBytes;
    public byte[]? PayloadBytes;
    public string? Hex;
    public string? Ascii;
    public double? CfoHz;
    public double? SnrDb;
    public string? Crc;
    public int? CrcValid;
    public int? Fcs;
    public int? CorrectedBits;
    public int? ErasedBytes;
    public string? FrameNote;
    public int? BurstIndex;
    public double? TimeSeconds;
    public int? SoftBitOffset;
    public int? SoftBitEnd;
    public string? FrameFraming;
    public string? Modulation;
    public string? Framing;
    public double? Baud;
    public double? DeviationHz;
    public double? AfCarrierHz;
    public bool? Manchester;
    public bool? Differential;
    public string? TelemetryFormat;
    public string? DecodedFieldsJson;
    public string? FragmentOutcome;
    public string? NodeText;
    public string? DetailText;
    public string? FilePath;
    public string? SidecarPath;
    public string? MediaMetaJson;
    public bool Imported;
  }

  public sealed class TelemetrySatChoice
  {
    public string Key = "";
    public string Name = "";
    public override string ToString() => Name;
  }

  // sqlite store for decoded telemetry. the panel tree is rebuilt from this file, so a restart keeps
  // the passes, frames, and image/voice metadata that used to live only in memory
  public sealed class TelemetryDatabase : IDisposable
  {
    public const string FileName = "Telemetry.db";

    private readonly string path;
    private readonly SqliteConnection connection;
    private readonly object gate = new();

    public string PathName => path;

    public TelemetryDatabase()
    {
      path = System.IO.Path.Combine(Utils.GetUserDataFolder(), FileName);
      Directory.CreateDirectory(Utils.GetUserDataFolder());
      connection = new SqliteConnection($"Data Source={path}");
      connection.Open();
      using (var cmd = connection.CreateCommand())
      {
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
        cmd.ExecuteNonQuery();
      }
      EnsureSchema();
    }

    public void Dispose()
    {
      lock (gate)
      {
        connection.Dispose();
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              schema
    // ----------------------------------------------------------------------------------------------------
    private void EnsureSchema()
    {
      Execute(@"
CREATE TABLE IF NOT EXISTS meta (
  key TEXT PRIMARY KEY,
  value TEXT
);
CREATE TABLE IF NOT EXISTS passes (
  id INTEGER PRIMARY KEY,
  start_utc TEXT NOT NULL,
  sat_id TEXT,
  norad INTEGER,
  sat_name TEXT,
  orbit INTEGER,
  max_elevation REAL,
  terrestrial_hz REAL,
  discovered INTEGER,
  burst_count INTEGER,
  frame_count INTEGER,
  image_count INTEGER,
  max_snr REAL,
  sources_json TEXT,
  pass_key TEXT
);
CREATE TABLE IF NOT EXISTS entries (
  id INTEGER PRIMARY KEY,
  pass_id INTEGER NOT NULL,
  parent_id INTEGER,
  kind TEXT NOT NULL,
  utc TEXT NOT NULL,
  sat_id TEXT,
  norad INTEGER,
  sat_name TEXT,
  transmitter_uuid TEXT,
  transmitter_desc TEXT,
  orbit INTEGER,
  elevation REAL,
  azimuth REAL,
  terrestrial_hz REAL,
  byte_length INTEGER,
  address TEXT,
  address_len INTEGER,
  raw_bytes BLOB,
  payload_bytes BLOB,
  hex TEXT,
  ascii TEXT,
  cfo_hz REAL,
  snr_db REAL,
  crc TEXT,
  crc_valid INTEGER,
  fcs INTEGER,
  corrected_bits INTEGER,
  erased_bytes INTEGER,
  frame_note TEXT,
  burst_index INTEGER,
  time_seconds REAL,
  soft_bit_offset INTEGER,
  soft_bit_end INTEGER,
  frame_framing TEXT,
  modulation TEXT,
  framing TEXT,
  baud REAL,
  deviation_hz REAL,
  af_carrier_hz REAL,
  manchester INTEGER,
  differential INTEGER,
  telemetry_format TEXT,
  decoded_fields TEXT,
  fragment_outcome TEXT,
  node_text TEXT,
  detail_text TEXT,
  file_path TEXT,
  sidecar_path TEXT,
  media_meta TEXT,
  imported INTEGER,
  FOREIGN KEY(pass_id) REFERENCES passes(id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS idx_entries_utc ON entries(utc);
CREATE INDEX IF NOT EXISTS idx_entries_sat ON entries(sat_id);
CREATE INDEX IF NOT EXISTS idx_entries_pass ON entries(pass_id);
CREATE INDEX IF NOT EXISTS idx_entries_kind ON entries(kind);
CREATE INDEX IF NOT EXISTS idx_passes_start ON passes(start_utc);
CREATE INDEX IF NOT EXISTS idx_passes_sat ON passes(sat_id);
CREATE INDEX IF NOT EXISTS idx_passes_key ON passes(pass_key);
");
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              meta
    // ----------------------------------------------------------------------------------------------------
    public string? GetMeta(string key)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
      }
    }

    public void SetMeta(string key, string value)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
      }
    }

    public void BeginBulk()
    {
      lock (gate) ExecuteUnlocked("BEGIN IMMEDIATE;");
    }

    public void CommitBulk()
    {
      lock (gate) ExecuteUnlocked("COMMIT;");
    }

    public void RollbackBulk()
    {
      lock (gate)
      {
        try { ExecuteUnlocked("ROLLBACK;"); }
        catch (Exception e) { Log.Warning(e, "Failed to roll back telemetry database bulk write"); }
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              passes
    // ----------------------------------------------------------------------------------------------------
    public long UpsertPass(TelemetryPassRecord pass, string passKey)
    {
      lock (gate)
      {
        if (pass.Id > 0)
        {
          using var update = connection.CreateCommand();
          update.CommandText = @"
UPDATE passes SET start_utc=$start, sat_id=$sat, norad=$norad, sat_name=$name, orbit=$orbit,
  max_elevation=$el, terrestrial_hz=$hz, discovered=$disc, burst_count=$bursts, frame_count=$frames,
  image_count=$images, max_snr=$snr, sources_json=$sources, pass_key=$key
WHERE id=$id";
          BindPass(update, pass, passKey);
          update.Parameters.AddWithValue("$id", pass.Id);
          update.ExecuteNonQuery();
          return pass.Id;
        }

        using (var find = connection.CreateCommand())
        {
          find.CommandText = "SELECT id FROM passes WHERE pass_key = $key LIMIT 1";
          find.Parameters.AddWithValue("$key", passKey);
          var existing = find.ExecuteScalar();
          if (existing is long id || existing is int)
          {
            pass.Id = Convert.ToInt64(existing);
            using var update = connection.CreateCommand();
            update.CommandText = @"
UPDATE passes SET start_utc=$start, sat_id=$sat, norad=$norad, sat_name=$name, orbit=$orbit,
  max_elevation=$el, terrestrial_hz=$hz, discovered=$disc, burst_count=$bursts, frame_count=$frames,
  image_count=$images, max_snr=$snr, sources_json=$sources, pass_key=$key
WHERE id=$id";
            BindPass(update, pass, passKey);
            update.Parameters.AddWithValue("$id", pass.Id);
            update.ExecuteNonQuery();
            return pass.Id;
          }
        }

        using var insert = connection.CreateCommand();
        insert.CommandText = @"
INSERT INTO passes(start_utc, sat_id, norad, sat_name, orbit, max_elevation, terrestrial_hz, discovered,
  burst_count, frame_count, image_count, max_snr, sources_json, pass_key)
VALUES($start, $sat, $norad, $name, $orbit, $el, $hz, $disc, $bursts, $frames, $images, $snr, $sources, $key);
SELECT last_insert_rowid();";
        BindPass(insert, pass, passKey);
        pass.Id = Convert.ToInt64(insert.ExecuteScalar());
        return pass.Id;
      }
    }

    public void UpdatePassStats(long passId, int burstCount, int frameCount, int imageCount, double? maxSnr,
      double? maxElevation, int orbit, bool discovered, string? sourcesJson, string passKey)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
UPDATE passes SET burst_count=$bursts, frame_count=$frames, image_count=$images, max_snr=$snr,
  max_elevation=$el, orbit=$orbit, discovered=$disc, sources_json=$sources, pass_key=$key
WHERE id=$id";
        cmd.Parameters.AddWithValue("$bursts", burstCount);
        cmd.Parameters.AddWithValue("$frames", frameCount);
        cmd.Parameters.AddWithValue("$images", imageCount);
        cmd.Parameters.AddWithValue("$snr", (object?)maxSnr ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$el", (object?)maxElevation ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$orbit", orbit);
        cmd.Parameters.AddWithValue("$disc", discovered ? 1 : 0);
        cmd.Parameters.AddWithValue("$sources", (object?)sourcesJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", passKey);
        cmd.Parameters.AddWithValue("$id", passId);
        cmd.ExecuteNonQuery();
      }
    }

    public List<TelemetryPassRecord> LoadPasses(DateTime? sinceUtc, string? satKey)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, start_utc, sat_id, norad, sat_name, orbit, max_elevation, terrestrial_hz, discovered,
  burst_count, frame_count, image_count, max_snr, sources_json
FROM passes
WHERE ($since IS NULL OR start_utc >= $since OR id IN (SELECT pass_id FROM entries WHERE utc >= $since))
  AND ($sat IS NULL OR sat_id = $sat OR ($sat = 'terrestrial' AND (sat_id IS NULL OR sat_id = '')))
ORDER BY start_utc";
        cmd.Parameters.AddWithValue("$since", sinceUtc is DateTime t ? Iso(t) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$sat", (object?)satKey ?? DBNull.Value);
        var list = new List<TelemetryPassRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadPass(reader));
        return list;
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              entries
    // ----------------------------------------------------------------------------------------------------
    public long InsertEntry(TelemetryEntryRecord entry)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
INSERT INTO entries(
  pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, transmitter_desc, orbit,
  elevation, azimuth, terrestrial_hz, byte_length, address, address_len, raw_bytes, payload_bytes, hex, ascii,
  cfo_hz, snr_db, crc, crc_valid, fcs, corrected_bits, erased_bytes, frame_note, burst_index, time_seconds,
  soft_bit_offset, soft_bit_end, frame_framing, modulation, framing, baud, deviation_hz, af_carrier_hz,
  manchester, differential, telemetry_format, decoded_fields, fragment_outcome, node_text, detail_text,
  file_path, sidecar_path, media_meta, imported)
VALUES(
  $pass, $parent, $kind, $utc, $sat, $norad, $name, $uuid, $tx, $orbit,
  $el, $az, $hz, $len, $addr, $addrlen, $raw, $payload, $hex, $ascii,
  $cfo, $snr, $crc, $crcvalid, $fcs, $corr, $erase, $note, $burst, $tsec,
  $sbo, $sbe, $fframing, $mod, $framing, $baud, $dev, $af,
  $man, $diff, $fmt, $fields, $frag, $node, $detail,
  $file, $sidecar, $meta, $imported);
SELECT last_insert_rowid();";
        BindEntry(cmd, entry);
        entry.Id = Convert.ToInt64(cmd.ExecuteScalar());
        return entry.Id;
      }
    }

    public void UpdateEntry(TelemetryEntryRecord entry)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
UPDATE entries SET pass_id=$pass, parent_id=$parent, kind=$kind, utc=$utc, sat_id=$sat, norad=$norad,
  sat_name=$name, transmitter_uuid=$uuid, transmitter_desc=$tx, orbit=$orbit, elevation=$el, azimuth=$az,
  terrestrial_hz=$hz, byte_length=$len, address=$addr, address_len=$addrlen, raw_bytes=$raw,
  payload_bytes=$payload, hex=$hex, ascii=$ascii, cfo_hz=$cfo, snr_db=$snr, crc=$crc, crc_valid=$crcvalid,
  fcs=$fcs, corrected_bits=$corr, erased_bytes=$erase, frame_note=$note, burst_index=$burst,
  time_seconds=$tsec, soft_bit_offset=$sbo, soft_bit_end=$sbe, frame_framing=$fframing, modulation=$mod,
  framing=$framing, baud=$baud, deviation_hz=$dev, af_carrier_hz=$af, manchester=$man, differential=$diff,
  telemetry_format=$fmt, decoded_fields=$fields, fragment_outcome=$frag, node_text=$node, detail_text=$detail,
  file_path=$file, sidecar_path=$sidecar, media_meta=$meta, imported=$imported
WHERE id=$id";
        BindEntry(cmd, entry);
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.ExecuteNonQuery();
      }
    }

    public List<TelemetryEntryRecord> LoadEntries(DateTime? sinceUtc, string? satKey)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, transmitter_desc, orbit,
  elevation, azimuth, terrestrial_hz, byte_length, address, address_len, raw_bytes, payload_bytes, hex, ascii,
  cfo_hz, snr_db, crc, crc_valid, fcs, corrected_bits, erased_bytes, frame_note, burst_index, time_seconds,
  soft_bit_offset, soft_bit_end, frame_framing, modulation, framing, baud, deviation_hz, af_carrier_hz,
  manchester, differential, telemetry_format, decoded_fields, fragment_outcome, node_text, detail_text,
  file_path, sidecar_path, media_meta, imported
FROM entries
WHERE ($since IS NULL OR utc >= $since)
  AND ($sat IS NULL OR sat_id = $sat OR ($sat = 'terrestrial' AND (sat_id IS NULL OR sat_id = '')))
ORDER BY utc, id";
        cmd.Parameters.AddWithValue("$since", sinceUtc is DateTime t ? Iso(t) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$sat", (object?)satKey ?? DBNull.Value);
        var list = new List<TelemetryEntryRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadEntry(reader));
        return list;
      }
    }

    // tree rebuild only needs labels, search text, and media paths. payload blobs and hex dumps stay
    // in the database until a frame is selected
    public List<TelemetryEntryRecord> LoadTreeEntries(DateTime? sinceUtc, string? satKey)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, orbit,
  terrestrial_hz, node_text, detail_text, file_path, sidecar_path, imported
FROM entries
WHERE ($since IS NULL OR utc >= $since)
  AND ($sat IS NULL OR sat_id = $sat OR ($sat = 'terrestrial' AND (sat_id IS NULL OR sat_id = '')))
ORDER BY utc, id";
        cmd.Parameters.AddWithValue("$since", sinceUtc is DateTime t ? Iso(t) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$sat", (object?)satKey ?? DBNull.Value);
        var list = new List<TelemetryEntryRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadTreeEntry(reader));
        return list;
      }
    }

    // frame sky positions for the telemetry heatmap. CRC and coordinates are filtered by the panel
    public List<(long Id, double? AzimuthDeg, double? ElevationDeg, int? CrcValid, string? Crc)> LoadFrameSkyInfo(
      DateTime? sinceUtc, string? satKey)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, azimuth, elevation, crc_valid, crc
FROM entries
WHERE kind = 'frame'
  AND ($since IS NULL OR utc >= $since)
  AND ($sat IS NULL OR sat_id = $sat OR ($sat = 'terrestrial' AND (sat_id IS NULL OR sat_id = '')))";
        cmd.Parameters.AddWithValue("$since", sinceUtc is DateTime t ? Iso(t) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$sat", (object?)satKey ?? DBNull.Value);
        var list = new List<(long, double?, double?, int?, string?)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
          list.Add((
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetDouble(1),
            reader.IsDBNull(2) ? null : reader.GetDouble(2),
            reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
        return list;
      }
    }

    public List<TelemetrySatChoice> ListSatellites()
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT DISTINCT COALESCE(NULLIF(sat_id, ''), 'terrestrial') AS key,
  COALESCE(NULLIF(sat_name, ''), CASE WHEN sat_id IS NULL OR sat_id = '' THEN 'Terrestrial' ELSE sat_id END) AS name
FROM entries
ORDER BY name";
        var list = new List<TelemetrySatChoice>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
          list.Add(new TelemetrySatChoice
          {
            Key = reader.GetString(0),
            Name = reader.GetString(1)
          });
        }
        return list;
      }
    }

    public TelemetryEntryRecord? GetEntry(long id)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, transmitter_desc, orbit,
  elevation, azimuth, terrestrial_hz, byte_length, address, address_len, raw_bytes, payload_bytes, hex, ascii,
  cfo_hz, snr_db, crc, crc_valid, fcs, corrected_bits, erased_bytes, frame_note, burst_index, time_seconds,
  soft_bit_offset, soft_bit_end, frame_framing, modulation, framing, baud, deviation_hz, af_carrier_hz,
  manchester, differential, telemetry_format, decoded_fields, fragment_outcome, node_text, detail_text,
  file_path, sidecar_path, media_meta, imported
FROM entries WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEntry(reader) : null;
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              delete
    // ----------------------------------------------------------------------------------------------------
    public void DeleteEntry(long id, bool deleteFiles)
    {
      var entry = GetEntry(id);
      if (entry == null) return;
      if (deleteFiles) DeleteMediaFiles(entry);

      lock (gate)
      {
        using var children = connection.CreateCommand();
        children.CommandText = "SELECT id, file_path, sidecar_path, kind FROM entries WHERE parent_id=$id";
        children.Parameters.AddWithValue("$id", id);
        var childFiles = new List<(string? File, string? Sidecar)>();
        using (var reader = children.ExecuteReader())
        {
          while (reader.Read())
            childFiles.Add((reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        if (deleteFiles)
          foreach (var child in childFiles) DeleteMediaFiles(child.File, child.Sidecar);

        using var delKids = connection.CreateCommand();
        delKids.CommandText = "DELETE FROM entries WHERE parent_id=$id";
        delKids.Parameters.AddWithValue("$id", id);
        delKids.ExecuteNonQuery();

        using var del = connection.CreateCommand();
        del.CommandText = "DELETE FROM entries WHERE id=$id";
        del.Parameters.AddWithValue("$id", id);
        del.ExecuteNonQuery();

        DeleteEmptyPass(entry.PassId);
      }
    }

    public void DeletePass(long passId, bool deleteFiles)
    {
      if (deleteFiles)
      {
        foreach (var entry in LoadEntriesForPass(passId))
          DeleteMediaFiles(entry);
      }

      lock (gate)
      {
        using var del = connection.CreateCommand();
        del.CommandText = "DELETE FROM entries WHERE pass_id=$id; DELETE FROM passes WHERE id=$id;";
        del.Parameters.AddWithValue("$id", passId);
        del.ExecuteNonQuery();
      }
    }

    public int PurgeImportedSstvWithoutImage()
    {
      var drop = new List<long>();
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, file_path FROM entries WHERE kind='sstv' AND imported=1";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
          string? path = reader.IsDBNull(1) ? null : reader.GetString(1);
          if (string.IsNullOrEmpty(path) || !File.Exists(path))
            drop.Add(reader.GetInt64(0));
        }
      }

      foreach (long id in drop) DeleteEntry(id, deleteFiles: false);
      if (drop.Count > 0)
      {
        lock (gate)
          ExecuteUnlocked("DELETE FROM passes WHERE NOT EXISTS (SELECT 1 FROM entries WHERE pass_id=passes.id)");
      }
      return drop.Count;
    }

    private List<TelemetryEntryRecord> LoadEntriesForPass(long passId)
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
SELECT id, pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, transmitter_desc, orbit,
  elevation, azimuth, terrestrial_hz, byte_length, address, address_len, raw_bytes, payload_bytes, hex, ascii,
  cfo_hz, snr_db, crc, crc_valid, fcs, corrected_bits, erased_bytes, frame_note, burst_index, time_seconds,
  soft_bit_offset, soft_bit_end, frame_framing, modulation, framing, baud, deviation_hz, af_carrier_hz,
  manchester, differential, telemetry_format, decoded_fields, fragment_outcome, node_text, detail_text,
  file_path, sidecar_path, media_meta, imported
FROM entries WHERE pass_id=$id";
        cmd.Parameters.AddWithValue("$id", passId);
        var list = new List<TelemetryEntryRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadEntry(reader));
        return list;
      }
    }

    private void DeleteEmptyPass(long passId)
    {
      using var cmd = connection.CreateCommand();
      cmd.CommandText = "DELETE FROM passes WHERE id=$id AND NOT EXISTS (SELECT 1 FROM entries WHERE pass_id=$id)";
      cmd.Parameters.AddWithValue("$id", passId);
      cmd.ExecuteNonQuery();
    }

    private static void DeleteMediaFiles(TelemetryEntryRecord entry) => DeleteMediaFiles(entry.FilePath, entry.SidecarPath);

    private static void DeleteMediaFiles(string? filePath, string? sidecarPath)
    {
      TryDelete(filePath);
      TryDelete(sidecarPath);
    }

    private static void TryDelete(string? path)
    {
      if (string.IsNullOrEmpty(path)) return;
      try { if (File.Exists(path)) File.Delete(path); }
      catch (Exception e) { Log.Warning(e, "Failed to delete telemetry media file {Path}", path); }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              prune
    // ----------------------------------------------------------------------------------------------------
    public int PruneOlderThan(int days, bool deleteFiles)
    {
      if (days <= 0) return 0;
      var cutoff = DateTime.UtcNow.AddDays(-days);
      var old = LoadEntries(null, null).Where(e => e.Utc < cutoff).ToList();
      foreach (var entry in old) DeleteEntry(entry.Id, deleteFiles);

      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM passes WHERE start_utc < $c AND NOT EXISTS (SELECT 1 FROM entries WHERE pass_id=passes.id)";
        cmd.Parameters.AddWithValue("$c", Iso(cutoff));
        cmd.ExecuteNonQuery();
      }
      return old.Count;
    }

    public int PruneToMaxSize(int maxMegabytes, bool deleteFiles)
    {
      if (maxMegabytes <= 0) return 0;
      int removed = 0;
      while (DatabaseSizeBytes() > maxMegabytes * 1024L * 1024L)
      {
        var oldest = OldestEntry();
        if (oldest == null) break;
        DeleteEntry(oldest.Id, deleteFiles);
        removed++;
        if (removed % 50 == 0) Vacuum();
      }
      if (removed > 0) Vacuum();
      return removed;
    }

    public long DatabaseSizeBytes()
    {
      long size = 0;
      foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        if (File.Exists(file)) size += new FileInfo(file).Length;
      return size;
    }

    private TelemetryEntryRecord? OldestEntry()
    {
      lock (gate)
      {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id FROM entries ORDER BY utc, id LIMIT 1";
        var id = cmd.ExecuteScalar();
        if (id == null || id is DBNull) return null;
        return GetEntryUnlocked(Convert.ToInt64(id));
      }
    }

    private TelemetryEntryRecord? GetEntryUnlocked(long id)
    {
      using var cmd = connection.CreateCommand();
      cmd.CommandText = @"
SELECT id, pass_id, parent_id, kind, utc, sat_id, norad, sat_name, transmitter_uuid, transmitter_desc, orbit,
  elevation, azimuth, terrestrial_hz, byte_length, address, address_len, raw_bytes, payload_bytes, hex, ascii,
  cfo_hz, snr_db, crc, crc_valid, fcs, corrected_bits, erased_bytes, frame_note, burst_index, time_seconds,
  soft_bit_offset, soft_bit_end, frame_framing, modulation, framing, baud, deviation_hz, af_carrier_hz,
  manchester, differential, telemetry_format, decoded_fields, fragment_outcome, node_text, detail_text,
  file_path, sidecar_path, media_meta, imported
FROM entries WHERE id=$id";
      cmd.Parameters.AddWithValue("$id", id);
      using var reader = cmd.ExecuteReader();
      return reader.Read() ? ReadEntry(reader) : null;
    }

    public void Vacuum()
    {
      lock (gate)
      {
        ExecuteUnlocked("PRAGMA wal_checkpoint(TRUNCATE); VACUUM;");
      }
    }


    // ----------------------------------------------------------------------------------------------------
    //                                              helpers
    // ----------------------------------------------------------------------------------------------------
    public static string Iso(DateTime utc) =>
      utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static DateTime ParseUtc(string text)
    {
      if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
        return DateTime.SpecifyKind(utc, DateTimeKind.Utc);
      return DateTime.UtcNow;
    }

    public static string PassKey(string? satId, int orbit, double terrestrialHz, DateTime startUtc)
    {
      if (terrestrialHz > 0) return $"terrestrial|{terrestrialHz:F0}|{startUtc:yyyyMMddHHmm}";
      if (!string.IsNullOrEmpty(satId) && orbit > 0) return $"{satId}|{orbit}";
      return $"{satId ?? "unknown"}|open|{startUtc:yyyyMMddHHmmss}";
    }

    public static string SourcesJson(IEnumerable<(string? Uuid, string? Desc, string? Params)> sources) =>
      JsonConvert.SerializeObject(sources.Select(s => new { s.Uuid, s.Desc, s.Params }));

    private void Execute(string sql)
    {
      lock (gate) ExecuteUnlocked(sql);
    }

    private void ExecuteUnlocked(string sql)
    {
      using var cmd = connection.CreateCommand();
      cmd.CommandText = sql;
      cmd.ExecuteNonQuery();
    }

    private static void BindPass(SqliteCommand cmd, TelemetryPassRecord pass, string passKey)
    {
      cmd.Parameters.AddWithValue("$start", Iso(pass.StartUtc));
      cmd.Parameters.AddWithValue("$sat", (object?)pass.SatId ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$norad", (object?)pass.Norad ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$name", (object?)pass.SatName ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$orbit", pass.Orbit);
      cmd.Parameters.AddWithValue("$el", (object?)pass.MaxElevationDeg ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$hz", pass.TerrestrialHz);
      cmd.Parameters.AddWithValue("$disc", pass.Discovered ? 1 : 0);
      cmd.Parameters.AddWithValue("$bursts", pass.BurstCount);
      cmd.Parameters.AddWithValue("$frames", pass.FrameCount);
      cmd.Parameters.AddWithValue("$images", pass.ImageCount);
      cmd.Parameters.AddWithValue("$snr", (object?)pass.MaxSnrDb ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$sources", (object?)pass.SourcesJson ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$key", passKey);
    }

    private static void BindEntry(SqliteCommand cmd, TelemetryEntryRecord e)
    {
      cmd.Parameters.AddWithValue("$pass", e.PassId);
      cmd.Parameters.AddWithValue("$parent", (object?)e.ParentId ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$kind", e.Kind.ToString().ToLowerInvariant());
      cmd.Parameters.AddWithValue("$utc", Iso(e.Utc));
      cmd.Parameters.AddWithValue("$sat", (object?)e.SatId ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$norad", (object?)e.Norad ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$name", (object?)e.SatName ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$uuid", (object?)e.TransmitterUuid ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$tx", (object?)e.TransmitterDesc ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$orbit", e.Orbit);
      cmd.Parameters.AddWithValue("$el", (object?)e.ElevationDeg ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$az", (object?)e.AzimuthDeg ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$hz", e.TerrestrialHz);
      cmd.Parameters.AddWithValue("$len", (object?)e.ByteLength ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$addr", (object?)e.Address ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$addrlen", e.AddressLen);
      cmd.Parameters.AddWithValue("$raw", (object?)e.RawBytes ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$payload", (object?)e.PayloadBytes ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$hex", (object?)e.Hex ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$ascii", (object?)e.Ascii ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$cfo", (object?)e.CfoHz ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$snr", (object?)e.SnrDb ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$crc", (object?)e.Crc ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$crcvalid", (object?)e.CrcValid ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$fcs", (object?)e.Fcs ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$corr", (object?)e.CorrectedBits ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$erase", (object?)e.ErasedBytes ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$note", (object?)e.FrameNote ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$burst", (object?)e.BurstIndex ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$tsec", (object?)e.TimeSeconds ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$sbo", (object?)e.SoftBitOffset ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$sbe", (object?)e.SoftBitEnd ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$fframing", (object?)e.FrameFraming ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$mod", (object?)e.Modulation ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$framing", (object?)e.Framing ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$baud", (object?)e.Baud ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$dev", (object?)e.DeviationHz ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$af", (object?)e.AfCarrierHz ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$man", e.Manchester is bool m ? (m ? 1 : 0) : DBNull.Value);
      cmd.Parameters.AddWithValue("$diff", e.Differential is bool d ? (d ? 1 : 0) : DBNull.Value);
      cmd.Parameters.AddWithValue("$fmt", (object?)e.TelemetryFormat ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$fields", (object?)e.DecodedFieldsJson ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$frag", (object?)e.FragmentOutcome ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$node", (object?)e.NodeText ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$detail", (object?)e.DetailText ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$file", (object?)e.FilePath ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$sidecar", (object?)e.SidecarPath ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$meta", (object?)e.MediaMetaJson ?? DBNull.Value);
      cmd.Parameters.AddWithValue("$imported", e.Imported ? 1 : 0);
    }

    private static TelemetryPassRecord ReadPass(SqliteDataReader r) => new()
    {
      Id = r.GetInt64(0),
      StartUtc = ParseUtc(r.GetString(1)),
      SatId = r.IsDBNull(2) ? null : r.GetString(2),
      Norad = r.IsDBNull(3) ? null : r.GetInt32(3),
      SatName = r.IsDBNull(4) ? null : r.GetString(4),
      Orbit = r.IsDBNull(5) ? 0 : r.GetInt32(5),
      MaxElevationDeg = r.IsDBNull(6) ? null : r.GetDouble(6),
      TerrestrialHz = r.IsDBNull(7) ? 0 : r.GetDouble(7),
      Discovered = !r.IsDBNull(8) && r.GetInt32(8) != 0,
      BurstCount = r.IsDBNull(9) ? 0 : r.GetInt32(9),
      FrameCount = r.IsDBNull(10) ? 0 : r.GetInt32(10),
      ImageCount = r.IsDBNull(11) ? 0 : r.GetInt32(11),
      MaxSnrDb = r.IsDBNull(12) ? null : r.GetDouble(12),
      SourcesJson = r.IsDBNull(13) ? null : r.GetString(13)
    };

    private static TelemetryEntryRecord ReadEntry(SqliteDataReader r)
    {
      Enum.TryParse(r.GetString(3), true, out TelemetryEntryKind kind);
      return new TelemetryEntryRecord
      {
        Id = r.GetInt64(0),
        PassId = r.GetInt64(1),
        ParentId = r.IsDBNull(2) ? null : r.GetInt64(2),
        Kind = kind,
        Utc = ParseUtc(r.GetString(4)),
        SatId = r.IsDBNull(5) ? null : r.GetString(5),
        Norad = r.IsDBNull(6) ? null : r.GetInt32(6),
        SatName = r.IsDBNull(7) ? null : r.GetString(7),
        TransmitterUuid = r.IsDBNull(8) ? null : r.GetString(8),
        TransmitterDesc = r.IsDBNull(9) ? null : r.GetString(9),
        Orbit = r.IsDBNull(10) ? 0 : r.GetInt32(10),
        ElevationDeg = r.IsDBNull(11) ? null : r.GetDouble(11),
        AzimuthDeg = r.IsDBNull(12) ? null : r.GetDouble(12),
        TerrestrialHz = r.IsDBNull(13) ? 0 : r.GetDouble(13),
        ByteLength = r.IsDBNull(14) ? null : r.GetInt32(14),
        Address = r.IsDBNull(15) ? null : r.GetString(15),
        AddressLen = r.IsDBNull(16) ? 0 : r.GetInt32(16),
        RawBytes = r.IsDBNull(17) ? null : (byte[])r[17],
        PayloadBytes = r.IsDBNull(18) ? null : (byte[])r[18],
        Hex = r.IsDBNull(19) ? null : r.GetString(19),
        Ascii = r.IsDBNull(20) ? null : r.GetString(20),
        CfoHz = r.IsDBNull(21) ? null : r.GetDouble(21),
        SnrDb = r.IsDBNull(22) ? null : r.GetDouble(22),
        Crc = r.IsDBNull(23) ? null : r.GetString(23),
        CrcValid = r.IsDBNull(24) ? null : r.GetInt32(24),
        Fcs = r.IsDBNull(25) ? null : r.GetInt32(25),
        CorrectedBits = r.IsDBNull(26) ? null : r.GetInt32(26),
        ErasedBytes = r.IsDBNull(27) ? null : r.GetInt32(27),
        FrameNote = r.IsDBNull(28) ? null : r.GetString(28),
        BurstIndex = r.IsDBNull(29) ? null : r.GetInt32(29),
        TimeSeconds = r.IsDBNull(30) ? null : r.GetDouble(30),
        SoftBitOffset = r.IsDBNull(31) ? null : r.GetInt32(31),
        SoftBitEnd = r.IsDBNull(32) ? null : r.GetInt32(32),
        FrameFraming = r.IsDBNull(33) ? null : r.GetString(33),
        Modulation = r.IsDBNull(34) ? null : r.GetString(34),
        Framing = r.IsDBNull(35) ? null : r.GetString(35),
        Baud = r.IsDBNull(36) ? null : r.GetDouble(36),
        DeviationHz = r.IsDBNull(37) ? null : r.GetDouble(37),
        AfCarrierHz = r.IsDBNull(38) ? null : r.GetDouble(38),
        Manchester = r.IsDBNull(39) ? null : r.GetInt32(39) != 0,
        Differential = r.IsDBNull(40) ? null : r.GetInt32(40) != 0,
        TelemetryFormat = r.IsDBNull(41) ? null : r.GetString(41),
        DecodedFieldsJson = r.IsDBNull(42) ? null : r.GetString(42),
        FragmentOutcome = r.IsDBNull(43) ? null : r.GetString(43),
        NodeText = r.IsDBNull(44) ? null : r.GetString(44),
        DetailText = r.IsDBNull(45) ? null : r.GetString(45),
        FilePath = r.IsDBNull(46) ? null : r.GetString(46),
        SidecarPath = r.IsDBNull(47) ? null : r.GetString(47),
        MediaMetaJson = r.IsDBNull(48) ? null : r.GetString(48),
        Imported = !r.IsDBNull(49) && r.GetInt32(49) != 0
      };
    }

    private static TelemetryEntryRecord ReadTreeEntry(SqliteDataReader r)
    {
      Enum.TryParse(r.GetString(3), true, out TelemetryEntryKind kind);
      return new TelemetryEntryRecord
      {
        Id = r.GetInt64(0),
        PassId = r.GetInt64(1),
        ParentId = r.IsDBNull(2) ? null : r.GetInt64(2),
        Kind = kind,
        Utc = ParseUtc(r.GetString(4)),
        SatId = r.IsDBNull(5) ? null : r.GetString(5),
        Norad = r.IsDBNull(6) ? null : r.GetInt32(6),
        SatName = r.IsDBNull(7) ? null : r.GetString(7),
        TransmitterUuid = r.IsDBNull(8) ? null : r.GetString(8),
        Orbit = r.IsDBNull(9) ? 0 : r.GetInt32(9),
        TerrestrialHz = r.IsDBNull(10) ? 0 : r.GetDouble(10),
        NodeText = r.IsDBNull(11) ? null : r.GetString(11),
        DetailText = r.IsDBNull(12) ? null : r.GetString(12),
        FilePath = r.IsDBNull(13) ? null : r.GetString(13),
        SidecarPath = r.IsDBNull(14) ? null : r.GetString(14),
        Imported = !r.IsDBNull(15) && r.GetInt32(15) != 0
      };
    }
  }
}
