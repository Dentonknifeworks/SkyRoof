using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;
using VE3NEA.SkyTlm.Imaging;

namespace SkyRoof
{
  /// <summary>
  /// Reassembles the JPEG pictures ARICA-2 (JS1YSD) downlinks on its 4800 baud GMSK channel.
  /// <para>This is not SSDV. One baseline JPEG — 640×480, 4:2:2, restart interval 20 — is sliced into a
  /// ring of 325 packets. Each packet is 100 bytes: a 3-byte header, a 1-byte count of the restart markers
  /// that precede it, and 96 bytes of the file. The count is what lets a lost packet cost a band of the
  /// picture instead of everything after it: the gap is closed with the <c>FFD0</c>–<c>FFD7</c> markers
  /// the missing packets would have carried. The JPEG tables are fixed, so a pass that missed the header
  /// packets can still be placed by matching a later packet against that known header.</para>
  /// </summary>
  public sealed class Arica2ImageAssembler : IImageAssembler
  {
    // NORAD 68796 is the catalog id. 98329 is the temporary SatNOGS id ARICA-2 was filed under before
    // that assignment, and a database that has not been refreshed still carries it.
    public const int NoradId = 68796;
    public const int LegacyNoradId = 98329;

    // Sidecar variant. Distinct from SSDV and raw JPEG so a later pass is merged by packet id and not
    // handed to a decoder that does not know this layout.
    public const string Format = "arica2";

    public const int PacketCount = 325;
    public const int PacketLength = 100;
    public const int ImageBytes = 96;
    public const int Width = 640;
    public const int Height = 480;

    // Restart markers the onboard camera puts in one picture, and therefore the largest correction a
    // single gap is allowed to insert. Past that the marker-sum byte is not a count we can trust.
    const int MaxMarkers = 120;

    // The segment every ARICA-2 picture is encoded with: SOI, the quantization and Huffman tables,
    // SOF (640×480, 4:2:2), a restart interval of 20 MCUs, and SOS. Scan data follows. Taken from the
    // reconstruction program the satellite team publishes; the tables are not a standard JPEG quality.
    const string HeaderHex =
      "FFD8FFDB008400281B1E231E19282320232D2A282F3C64413C37373C7A575C4864917F98968E7F8C89A0B4E6C3A0AAD9AC898CC8FECAD9EDF5FEFEFE9BC0FEFEFEFAFEE6FCFEF7012A2D2D3C343C75414175F7A58CA5F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7FFC401A20000010501010101010100000000000000000102030405060708090A0B100002010303020403050504040000017D01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA0100030101010101010101010000000000000102030405060708090A0B1100020102040403040705040400010277000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728292A35363738393A434445464748494A535455565758595A636465666768696A737475767778797A82838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7E8E9EAF2F3F4F5F6F7F8F9FAFFC000110801E0028003012100021101031101FFDD00040014FFDA000C03010002110311003F00";

    public static readonly byte[] Header = Convert.FromHexString(HeaderHex);

    public static bool Applies(int? norad) => norad is NoradId or LegacyNoradId;

    readonly Slot?[] slots = new Slot?[PacketCount + 1];
    int? imageId;
    bool closed;

    public event Action<ImageProduct>? ImageUpdated;
    public event Action<ImageProduct>? ImageCompleted;

    public bool IsImageFrame(Frame frame) =>
      frame.CrcValid != false && TryParseFrame(frame.Bytes, out _);

    /// <summary>A parsed image packet's verdict for the frame list. Null when the frame is not one of
    /// these packets. The AX.25 FCS has already accepted the frame, so a parse is a pass.</summary>
    public static ImagePacketCheck? Check(Frame frame)
    {
      if (!TryParseFrame(frame.Bytes, out _)) return null;
      return new ImagePacketCheck(frame.CrcValid != false, 0);
    }

    public void Push(Frame frame)
    {
      if (frame.CrcValid == false || !TryParseFrame(frame.Bytes, out var packet)) return;

      int id = packet.PacketId;
      var have = slots[id];
      if (have != null && have.Value.Same(packet)) return;

      // A second picture. The command id changes when the satellite starts one; failing that, a picture
      // that has already closed and is now being contradicted is the next picture reusing the ring.
      bool otherImage = imageId is int current && current != packet.ImageId;
      bool reused = !otherImage && closed && have != null && !have.Value.Same(packet);
      if ((otherImage || reused) && HasImage)
      {
        ImageCompleted?.Invoke(Build(imageId!.Value));
        Clear();
      }

      // Padding marks the end of the file and nothing else. It must not overwrite a real packet, and
      // until a real packet has arrived there is no picture for it to end.
      if (packet.IsPadding)
      {
        if (!HasImage || slots[id] != null) return;
        slots[id] = Slot.Padding(packet.MarkerSum);
      }
      else
      {
        slots[id] = Slot.From(packet);
        closed = false;
      }

      imageId = packet.ImageId;
      var product = Build(packet.ImageId);
      closed = product.Complete;
      ImageUpdated?.Invoke(product);
    }

    public void Flush()
    {
      if (!HasImage || imageId is not int id) return;
      ImageCompleted?.Invoke(Build(id));
      Clear();
    }

    bool HasImage
    {
      get
      {
        for (int i = 1; i <= PacketCount; i++)
          if (slots[i] is { IsPadding: false }) return true;
        return false;
      }
    }

    void Clear()
    {
      Array.Clear(slots);
      imageId = null;
      closed = false;
    }

    ImageProduct Build(int id) => Build(id, "ARICA-2", slots);

    /// <summary>One picture from several receptions of it. The first reception wins wherever two copies
    /// of a packet disagree — the caller puts the pass on screen first — and a reception that contradicts
    /// the bytes already kept is left out entirely, so a reused command id cannot splice two pictures.</summary>
    public static ImageProduct Combine(IReadOnlyList<IReadOnlyList<ImageFragment>> receptions, int imageId, string? source)
    {
      var slots = new Slot?[PacketCount + 1];
      if (receptions.Count > 0) Place(slots, receptions[0], overwrite: true);
      for (int i = 1; i < receptions.Count; i++)
      {
        if (Disagrees(slots, receptions[i])) continue;
        Place(slots, receptions[i], overwrite: false);
      }
      return Build(imageId, source ?? "ARICA-2", slots);
    }

    static void Place(Slot?[] slots, IReadOnlyList<ImageFragment> fragments, bool overwrite)
    {
      foreach (var fragment in fragments)
      {
        if (!Slot.TryFromFragment(fragment, out var slot)) continue;
        if (slots[fragment.Id] == null || overwrite) slots[fragment.Id] = slot;
      }
    }

    static bool Disagrees(Slot?[] slots, IReadOnlyList<ImageFragment> fragments)
    {
      foreach (var fragment in fragments)
      {
        if (slots[fragment.Id] is not Slot have) continue;
        if (!Slot.TryFromFragment(fragment, out var slot)) continue;
        if (!have.Same(slot)) return true;
      }
      return false;
    }

    static ImageProduct Build(int imageId, string source, Slot?[] slots)
    {
      var fragments = new List<ImageFragment>();
      var jpeg = new List<byte>();
      int expected = PacketCount;
      int received = 0;
      bool complete = false;

      if (TryFindStart(slots, out int startPacket, out int startOffset))
      {
        int scanPacket = startPacket, scanOffset = startOffset;
        Advance(ref scanPacket, ref scanOffset, Header.Length);

        var arc = new List<int>();
        int id = startPacket;
        while (id != scanPacket && arc.Count < PacketCount)
        {
          arc.Add(id);
          id = Next(id);
        }

        jpeg.AddRange(Header);
        int markers = 0;
        bool gap = false;
        bool eoi = false;
        bool pendingFf = false;
        int skip = scanOffset;
        id = scanPacket;
        for (int n = 0; n < PacketCount && !eoi; n++)
        {
          var slot = slots[id];
          // Zero-filled packets are what the satellite sends after FFD9. They are not part of the file.
          if (slot is { IsPadding: true } && jpeg.Count > Header.Length) break;

          arc.Add(id);
          if (slot == null || slot.Value.IsPadding)
          {
            gap = true;
          }
          else
          {
            if (gap || markers < slot.Value.MarkerSum)
            {
              InsertMarkers(jpeg, ref markers, slot.Value.MarkerSum);
              gap = false;
              pendingFf = false;
            }

            var data = slot.Value.Data;
            for (int i = skip; i < data.Length && !eoi; i++)
            {
              byte b = data[i];
              jpeg.Add(b);
              if (pendingFf)
              {
                if (b is >= 0xD0 and <= 0xD7) markers++;
                if (b == 0xD9) eoi = true;
                pendingFf = false;
              }
              else if (b == 0xFF)
              {
                pendingFf = true;
              }
            }
          }

          skip = 0;
          id = Next(id);
        }

        if (!eoi) jpeg.AddRange(new byte[] { 0xFF, 0xD9 });
        // Complete only when the EOI marker itself arrived and every packet from the file header through
        // that marker did too. A missing header packet still counts: the bytes are known, but the gap is
        // real and a later pass is what fills the count.
        complete = eoi && arc.All(i => slots[i] is { IsPadding: false });

        expected = arc.Count;
        foreach (int packetId in arc)
        {
          if (slots[packetId] is not Slot slot || slot.IsPadding) continue;
          fragments.Add(slot.ToFragment(packetId));
          received++;
        }
      }
      else
      {
        for (int packetId = 1; packetId <= PacketCount; packetId++)
        {
          if (slots[packetId] is not Slot slot || slot.IsPadding) continue;
          fragments.Add(slot.ToFragment(packetId));
          received++;
        }
        // Nothing to view until a packet that locates the file arrives, but the packets themselves are
        // the record a later pass merges against, so they still go out.
        jpeg.Clear();
      }

      return new ImageProduct(
        imageId,
        source,
        jpeg.ToArray(),
        received > 0 ? Width : 0,
        received > 0 ? Height : 0,
        received,
        expected,
        -1,
        complete,
        fragments,
        Format,
        null,
        null);
    }

    // The start of the JPEG in the ring. A real SOI wins when the bytes after it are the known header;
    // otherwise a packet whose payload sits inside that header places the start the same way, which is
    // how a pass that missed the SOI packet is still aligned.
    static bool TryFindStart(Slot?[] slots, out int packetId, out int offset)
    {
      packetId = 0;
      offset = 0;
      int best = 0;

      for (int id = 1; id <= PacketCount; id++)
      {
        if (slots[id] is not Slot slot || slot.IsPadding) continue;
        var data = slot.Data;
        for (int i = 0; i < data.Length - 1; i++)
        {
          if (data[i] != 0xFF || data[i + 1] != 0xD8) continue;
          int score = Score(slots, id, i);
          if (score > best) { best = score; packetId = id; offset = i; }
        }

        if (data[^1] == 0xFF)
        {
          int nxt = Next(id);
          if (slots[nxt] is Slot next && !next.IsPadding && next.Data[0] == 0xD8)
          {
            int score = Score(slots, id, data.Length - 1);
            if (score > best) { best = score; packetId = id; offset = data.Length - 1; }
          }
        }

        int at = Header.AsSpan().IndexOf(data);
        if (at < 0) continue;
        int pid = id, off = 0;
        Rewind(ref pid, ref off, at);
        int placed = Score(slots, pid, off);
        // The packet matched the header even when the SOI packet itself is missing, so the match is
        // evidence the score from a missing SOI cannot express.
        placed = Math.Max(placed, data.Length);
        if (placed > best) { best = placed; packetId = pid; offset = off; }
      }

      return best >= 4;
    }

    // How many bytes from this point agree with the canonical header. A missing packet stops the
    // comparison: absence is not a contradiction, a different byte is.
    static int Score(Slot?[] slots, int packetId, int offset)
    {
      int score = 0;
      int pid = packetId, off = offset;
      for (int i = 0; i < Header.Length; i++)
      {
        if (slots[pid] is not Slot slot || slot.IsPadding) break;
        if (slot.Data[off] != Header[i]) break;
        score++;
        if (++off == ImageBytes) { off = 0; pid = Next(pid); }
      }
      return score;
    }

    static void InsertMarkers(List<byte> jpeg, ref int markers, int target)
    {
      if (target > MaxMarkers) target = MaxMarkers;
      while (markers < target)
      {
        jpeg.Add(0xFF);
        jpeg.Add((byte)(0xD0 + (markers & 7)));
        markers++;
      }
    }

    static void Advance(ref int packetId, ref int offset, int bytes)
    {
      offset += bytes;
      while (offset >= ImageBytes)
      {
        offset -= ImageBytes;
        packetId = Next(packetId);
      }
    }

    static void Rewind(ref int packetId, ref int offset, int bytes)
    {
      while (bytes > 0)
      {
        if (offset == 0)
        {
          packetId = Prev(packetId);
          offset = ImageBytes - 1;
          bytes--;
        }
        else
        {
          int step = Math.Min(offset, bytes);
          offset -= step;
          bytes -= step;
        }
      }
    }

    static int Next(int id) => id == PacketCount ? 1 : id + 1;
    static int Prev(int id) => id == 1 ? PacketCount : id - 1;

    /// <summary>One 100-byte image packet, either as the HDLC payload or as the info field of an AX.25
    /// UI frame. The first bit is 0 for camera data; bits 8–18 are the packet id, 1 to 325.</summary>
    public static bool TryParseFrame(byte[] frame, out Arica2Packet packet)
    {
      if (TryParsePacket(frame, out packet)) return true;

      int addr = Ax25Address.AddressFieldLength(frame);
      if (addr >= 14 && frame.Length == addr + 2 + PacketLength
          && frame[addr] == 0x03 && frame[addr + 1] == 0xF0)
        return TryParsePacket(frame[(addr + 2)..], out packet);

      packet = default;
      return false;
    }

    public static bool TryParsePacket(ReadOnlySpan<byte> body, out Arica2Packet packet)
    {
      packet = default;
      if (body.Length != PacketLength || (body[0] & 0x80) != 0) return false;

      int packetId = (body[1] << 3) | (body[2] >> 5);
      if (packetId < 1 || packetId > PacketCount) return false;

      packet = new Arica2Packet(body[0] & 0x7F, packetId, body[3], body.Slice(4, ImageBytes).ToArray());
      return true;
    }

    readonly record struct Slot(byte MarkerSum, byte[] Data, bool IsPadding)
    {
      public static Slot From(Arica2Packet packet) => new(packet.MarkerSum, packet.Image, false);
      public static Slot Padding(byte markerSum) => new(markerSum, new byte[ImageBytes], true);

      public bool Same(Arica2Packet packet) =>
        IsPadding == packet.IsPadding && MarkerSum == packet.MarkerSum && Data.AsSpan().SequenceEqual(packet.Image);

      public bool Same(Slot other) =>
        IsPadding == other.IsPadding && MarkerSum == other.MarkerSum && Data.AsSpan().SequenceEqual(other.Data);

      public ImageFragment ToFragment(int packetId)
      {
        var bytes = new byte[1 + ImageBytes];
        bytes[0] = MarkerSum;
        Data.CopyTo(bytes, 1);
        return new ImageFragment(packetId, bytes, 0);
      }

      public static bool TryFromFragment(ImageFragment fragment, out Slot slot)
      {
        slot = default;
        if (fragment.Id < 1 || fragment.Id > PacketCount || fragment.Bytes.Length != 1 + ImageBytes)
          return false;
        var data = fragment.Bytes.AsSpan(1).ToArray();
        bool padding = data.AsSpan().IndexOfAnyExcept((byte)0) < 0;
        slot = new Slot(fragment.Bytes[0], data, padding);
        return true;
      }
    }
  }

  public readonly record struct Arica2Packet(int ImageId, int PacketId, byte MarkerSum, byte[] Image)
  {
    public bool IsPadding => Image.AsSpan().IndexOfAnyExcept((byte)0) < 0;
  }
}
