using FluentAssertions;
using SkyRoof;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Imaging;
using Xunit;

namespace VE3NEA.Dsp.Tests
{
  /// <summary>
  /// ARICA-2 sends one JPEG as 100-byte packets on a ring. What is under test is the reassembly this
  /// repo owns: packet parsing, restart-marker gap fill, the ring wrapping past packet 325, and that the
  /// telemetry decoder builds the assembler only for that satellite.
  /// </summary>
  public class Arica2ImageTests
  {
    private static SignalParams GmskAx25 =>
      new(Baud: 4800, Modulation.GMSK, Framing.AX25G3RUH, SampleRate: 48000, Deviation: 2400);

    [Fact]
    public void AricaTelemetry_BuildsTheImageAssembler()
    {
      using var decoder = new TelemetryDecocder(GmskAx25, Arica2ImageAssembler.NoradId, telemetry: true,
        sstv: false, fmEngine: null);

      decoder.Images.Should().BeOfType<Arica2ImageAssembler>();
    }

    [Fact]
    public void LegacyNoradId_BuildsTheImageAssembler()
    {
      using var decoder = new TelemetryDecocder(GmskAx25, Arica2ImageAssembler.LegacyNoradId, telemetry: true,
        sstv: false, fmEngine: null);

      decoder.Images.Should().BeOfType<Arica2ImageAssembler>();
    }

    [Fact]
    public void OtherSatellite_DoesNotBuildTheAricaAssembler()
    {
      using var decoder = new TelemetryDecocder(GmskAx25, noradId: 1, telemetry: true, sstv: false,
        fmEngine: null);

      (decoder.Images is Arica2ImageAssembler).Should().BeFalse();
    }

    [Fact]
    public void PacketId_IsTheElevenBitsAcrossByte1AndByte2()
    {
      Arica2ImageAssembler.TryParsePacket(Packet(imageId: 5, packetId: 1, marker: 0, Fill(0x11)), out var first)
        .Should().BeTrue();
      first.ImageId.Should().Be(5);
      first.PacketId.Should().Be(1);

      Arica2ImageAssembler.TryParsePacket(Packet(imageId: 0, packetId: 325, marker: 9, Fill(0x22)), out var last)
        .Should().BeTrue();
      last.PacketId.Should().Be(325);
      last.MarkerSum.Should().Be(9);

      // camera packets have the top bit clear; an addressed AX.25 frame starts with a shifted callsign
      Arica2ImageAssembler.TryParsePacket(Packet(imageId: 0x80, packetId: 1, marker: 0, Fill(0x11)), out _)
        .Should().BeFalse();
      Arica2ImageAssembler.TryParsePacket(Packet(imageId: 1, packetId: 0, marker: 0, Fill(0x11)), out _)
        .Should().BeFalse();
    }

    [Fact]
    public void Ax25InfoField_IsStillAnImagePacket()
    {
      var info = Packet(imageId: 3, packetId: 40, marker: 2, Fill(0x44));
      var frame = Address("JS1YSD", last: false).Concat(Address("JS1YSE", last: true))
        .Concat(new byte[] { 0x03, 0xF0 }).Concat(info).ToArray();

      Arica2ImageAssembler.TryParseFrame(frame, out var packet).Should().BeTrue();
      packet.PacketId.Should().Be(40);
      packet.ImageId.Should().Be(3);
    }

    [Fact]
    public void MissingPacket_IsClosedWithTheRestartMarkerItCarried()
    {
      // The file starts at packet 320 so the ring has to wrap through 325 back to 1, which is where
      // this image's scan — and the one packet we drop — actually sits.
      var (frames, dropped) = LayDown(startPacket: 320, dropPacket: 4);

      var assembler = new Arica2ImageAssembler();
      ImageProduct? latest = null;
      int updates = 0;
      assembler.ImageUpdated += p => { latest = p; updates++; };

      foreach (var frame in frames) assembler.Push(Frame(frame));

      updates.Should().Be(frames.Length);
      latest.Should().NotBeNull();
      latest!.Width.Should().Be(640);
      latest.Height.Should().Be(480);
      latest.Complete.Should().BeFalse();
      latest.FragmentFormat.Should().Be(Arica2ImageAssembler.Format);
      latest.Jpeg.Should().StartWith(Arica2ImageAssembler.Header);

      // The dropped packet was 0x33s introduced by FFD1. Its neighbours must survive, with that marker
      // put back so a decoder can resync, and the dropped payload must not.
      IndexOf(latest.Jpeg, new byte[] { 0x22, 0x22, 0xFF, 0xD1, 0x44, 0x44 }).Should().BeGreaterThanOrEqualTo(0);
      IndexOf(latest.Jpeg, Enumerable.Repeat((byte)0x33, 8).ToArray()).Should().BeNegative();
      latest.Jpeg.Should().EndWith(new byte[] { 0xFF, 0xD9 });

      // a repeat of a packet we already have changes nothing
      int before = updates;
      assembler.Push(Frame(frames[0]));
      updates.Should().Be(before);

      assembler.Flush();
    }

    [Fact]
    public void Combine_FillsThePacketTheFirstPassMissed()
    {
      var (frames, dropped) = LayDown(startPacket: 320, dropPacket: 4);
      var first = Receive(frames);
      var second = Receive(new[] { dropped });

      var merged = Arica2ImageAssembler.Combine(
        new[] { first.Fragments, second.Fragments }, first.ImageId, first.Source);

      merged.Complete.Should().BeTrue();
      IndexOf(merged.Jpeg, Enumerable.Repeat((byte)0x33, 8).ToArray()).Should().BeGreaterThanOrEqualTo(0);
      merged.FragmentsReceived.Should().Be(first.FragmentsReceived + 1);
    }

    [Fact]
    public void Dispose_FlushesThePictureStillBeingReceived()
    {
      var decoder = new TelemetryDecocder(GmskAx25, Arica2ImageAssembler.NoradId, telemetry: true,
        sstv: false, fmEngine: null);
      ImageProduct? completed = null;
      decoder.Images!.ImageCompleted += p => completed = p;
      decoder.Images.Push(Frame(Packet(imageId: 1, packetId: 1, marker: 0, Fill(0x11))));

      decoder.Dispose();

      completed.Should().NotBeNull();
      completed!.FragmentsReceived.Should().Be(1);
    }

    /// <summary>Header, then a scan of distinctive bytes with two restart markers, sliced onto the ring
    /// from <paramref name="startPacket"/>. <paramref name="dropPacket"/> is returned separately and left
    /// out of the frame list: it is the packet a pass is allowed to miss.</summary>
    private static (byte[][] Frames, byte[] Dropped) LayDown(int startPacket, int dropPacket)
    {
      var scan = new List<byte>();
      scan.AddRange(Fill(0x11, 77 + 96));          // finishes the header packet, then one more
      scan.Add(0xFF); scan.Add(0xD0);              // first restart marker
      scan.AddRange(Fill(0x22, 94));
      scan.Add(0xFF); scan.Add(0xD1);              // sits in the packet the test drops
      scan.AddRange(Fill(0x33, 94));
      scan.AddRange(Fill(0x44, 80));
      scan.Add(0xFF); scan.Add(0xD9);

      var stream = Arica2ImageAssembler.Header.Concat(scan).ToArray();
      var frames = new List<byte[]>();
      byte[]? dropped = null;
      int markersBefore = 0;
      for (int offset = 0, n = 0; offset < stream.Length; offset += Arica2ImageAssembler.ImageBytes, n++)
      {
        int len = Math.Min(Arica2ImageAssembler.ImageBytes, stream.Length - offset);
        var image = new byte[Arica2ImageAssembler.ImageBytes];
        stream.AsSpan(offset, len).CopyTo(image);

        int packetId = ((startPacket - 1 + n) % Arica2ImageAssembler.PacketCount) + 1;
        var frame = Packet(imageId: 7, packetId, (byte)markersBefore, image);
        if (packetId == dropPacket) dropped = frame;
        else frames.Add(frame);

        markersBefore += CountMarkers(image);
      }

      dropped.Should().NotBeNull();
      return (frames.ToArray(), dropped!);
    }

    private static ImageProduct Receive(IEnumerable<byte[]> frames)
    {
      var assembler = new Arica2ImageAssembler();
      ImageProduct? latest = null;
      assembler.ImageUpdated += p => latest = p;
      foreach (var frame in frames) assembler.Push(Frame(frame));
      return latest!;
    }

    private static int CountMarkers(byte[] data)
    {
      int n = 0;
      for (int i = 0; i < data.Length - 1; i++)
        if (data[i] == 0xFF && data[i + 1] is >= 0xD0 and <= 0xD7) n++;
      return n;
    }

    private static byte[] Fill(byte value, int length = Arica2ImageAssembler.ImageBytes)
    {
      var data = new byte[length];
      Array.Fill(data, value);
      return data;
    }

    private static byte[] Packet(int imageId, int packetId, byte marker, byte[] image)
    {
      var body = new byte[Arica2ImageAssembler.PacketLength];
      body[0] = (byte)imageId;
      body[1] = (byte)(packetId >> 3);
      body[2] = (byte)((packetId & 7) << 5);
      body[3] = marker;
      image.AsSpan(0, Arica2ImageAssembler.ImageBytes).CopyTo(body.AsSpan(4));
      return body;
    }

    private static byte[] Address(string call, bool last)
    {
      var addr = new byte[7];
      for (int i = 0; i < 6; i++) addr[i] = (byte)((i < call.Length ? call[i] : ' ') << 1);
      addr[6] = (byte)(last ? 0x01 : 0x00);
      return addr;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
      for (int i = 0; i <= haystack.Length - needle.Length; i++)
        if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
      return -1;
    }

    private static Frame Frame(byte[] bytes) => new()
    {
      Bytes = bytes,
      CrcValid = true,
      Framing = Framing.AX25G3RUH
    };
  }
}
