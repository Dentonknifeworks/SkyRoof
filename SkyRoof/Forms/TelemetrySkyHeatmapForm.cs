using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using VE3NEA;

namespace SkyRoof
{
  // polar sky heatmap of successfully decoded telemetry: hotter where more packets arrived
  internal sealed class TelemetrySkyHeatmapForm : Form
  {
    private readonly Panel drawPanel = new();
    private readonly Label statusLabel = new();
    private List<(double AzimuthDeg, double ElevationDeg)> points = new();
    private Bitmap? heatmap;
    private int packetCount;
    private int skippedCount;

    public TelemetrySkyHeatmapForm()
    {
      Text = "Telemetry Sky Map";
      StartPosition = FormStartPosition.CenterParent;
      ShowInTaskbar = false;
      MinimizeBox = false;
      MinimumSize = new Size(420, 480);
      ClientSize = new Size(560, 620);
      Font = new Font("Segoe UI", 9F);

      statusLabel.Dock = DockStyle.Bottom;
      statusLabel.Height = 48;
      statusLabel.Padding = new Padding(8, 6, 8, 6);
      statusLabel.TextAlign = ContentAlignment.MiddleLeft;

      drawPanel.Dock = DockStyle.Fill;
      drawPanel.BackColor = Color.FromArgb(10, 14, 24);
      Utils.SetDoubleBuffered(drawPanel, true);
      drawPanel.Paint += DrawPanel_Paint;
      drawPanel.Resize += (_, _) => drawPanel.Invalidate();

      Controls.Add(drawPanel);
      Controls.Add(statusLabel);
    }

    public void ShowPoints(IReadOnlyList<(double AzimuthDeg, double ElevationDeg)> skyPoints,
      int visibleFrames, int missingSky)
    {
      points = skyPoints.ToList();
      packetCount = points.Count;
      skippedCount = missingSky;
      heatmap?.Dispose();
      heatmap = packetCount > 0 ? BuildHeatmap(points) : null;
      statusLabel.Text = packetCount == 0
        ? "No visible frames have both a successful decode and a saved azimuth/elevation."
        : $"{packetCount} successful packets from the visible telemetry" +
          (missingSky > 0 ? $"; {missingSky} visible frames had no sky position" : "") +
          $". {visibleFrames} frames are in the current view.";
      drawPanel.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing) heatmap?.Dispose();
      base.Dispose(disposing);
    }

    private void DrawPanel_Paint(object? sender, PaintEventArgs e)
    {
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      g.Clear(drawPanel.BackColor);

      var sizeN = g.MeasureString("N", Font);
      float legendWidth = 28;
      float pad = 16;
      float radius = Math.Min(
        (drawPanel.Width - legendWidth - pad * 3 - sizeN.Width * 2) / 2,
        (drawPanel.Height - pad * 2 - sizeN.Height * 2) / 2);
      if (radius < 20) return;

      var center = new PointF(
        pad + sizeN.Width + radius,
        drawPanel.Height / 2f);
      var disk = new RectangleF(center.X - radius, center.Y - radius, radius * 2, radius * 2);

      using (var sky = new SolidBrush(Color.FromArgb(16, 22, 38)))
        g.FillEllipse(sky, disk);

      if (heatmap != null)
      {
        g.SetClip(disk);
        g.DrawImage(heatmap, disk);
        g.ResetClip();
      }

      using var ringPen = new Pen(Color.FromArgb(160, 190, 210), 1);
      g.DrawEllipse(ringPen, disk);
      for (int el = 30; el <= 60; el += 30)
      {
        float r = radius * (1 - el / 90f);
        g.DrawEllipse(ringPen, center.X - r, center.Y - r, r * 2, r * 2);
      }
      g.DrawLine(ringPen, center.X - radius, center.Y, center.X + radius, center.Y);
      g.DrawLine(ringPen, center.X, center.Y - radius, center.X, center.Y + radius);

      using var labelBrush = new SolidBrush(Color.FromArgb(210, 220, 230));
      g.DrawString("N", Font, labelBrush, center.X - sizeN.Width / 2, center.Y - radius - sizeN.Height - 2);
      g.DrawString("S", Font, labelBrush, center.X - sizeN.Width / 2, center.Y + radius + 2);
      g.DrawString("E", Font, labelBrush, center.X + radius + 4, center.Y - sizeN.Height / 2);
      g.DrawString("W", Font, labelBrush, center.X - radius - sizeN.Width - 4, center.Y - sizeN.Height / 2);

      DrawLegend(g, drawPanel.Width - legendWidth - pad, center.Y - radius, legendWidth, radius * 2);
    }

    private void DrawLegend(Graphics g, float x, float y, float width, float height)
    {
      using var bmp = new Bitmap(1, 64);
      for (int i = 0; i < 64; i++)
        bmp.SetPixel(0, 63 - i, HeatColor(i / 63f));
      g.DrawImage(bmp, x, y, width, height);
      using var pen = new Pen(Color.FromArgb(160, 190, 210));
      g.DrawRectangle(pen, x, y, width, height);
      using var brush = new SolidBrush(Color.FromArgb(210, 220, 230));
      g.DrawString("hot", Font, brush, x - 2, y - 16);
      g.DrawString("cold", Font, brush, x - 4, y + height + 2);
    }

    private static Bitmap BuildHeatmap(List<(double AzimuthDeg, double ElevationDeg)> skyPoints)
    {
      const int azBins = 72;
      const int elBins = 36;
      var bins = new float[azBins, elBins];
      foreach (var point in skyPoints)
      {
        double az = point.AzimuthDeg % 360;
        if (az < 0) az += 360;
        double el = Math.Clamp(point.ElevationDeg, 0, 89.999);
        int ia = Math.Min(azBins - 1, (int)(az / 360 * azBins));
        int ie = Math.Min(elBins - 1, (int)(el / 90 * elBins));
        bins[ia, ie]++;
      }

      bins = Blur(bins);

      float max = 0;
      foreach (float v in bins) if (v > max) max = v;
      if (max <= 0) max = 1;
      double logMax = Math.Log(1 + max);

      const int size = 360;
      var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
      float radius = size / 2f;
      for (int y = 0; y < size; y++)
      {
        for (int x = 0; x < size; x++)
        {
          float dx = x + 0.5f - radius;
          float dy = radius - (y + 0.5f);
          float ro = MathF.Sqrt(dx * dx + dy * dy) / radius;
          if (ro > 1)
          {
            bmp.SetPixel(x, y, Color.Transparent);
            continue;
          }

          double el = (1 - ro) * 90;
          double az = Math.Atan2(dx, dy) * 180 / Math.PI;
          if (az < 0) az += 360;
          float density = Sample(bins, az, el);
          float t = (float)(Math.Log(1 + density) / logMax);
          bmp.SetPixel(x, y, HeatColor(t));
        }
      }
      return bmp;
    }

    private static float[,] Blur(float[,] bins)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      var tmp = new float[azBins, elBins];
      for (int ia = 0; ia < azBins; ia++)
      {
        for (int ie = 0; ie < elBins; ie++)
        {
          float sum = 0, weight = 0;
          for (int da = -2; da <= 2; da++)
          {
            for (int de = -2; de <= 2; de++)
            {
              int ja = (ia + da + azBins) % azBins;
              int je = ie + de;
              if (je < 0 || je >= elBins) continue;
              float w = 1f / (1 + da * da + de * de);
              sum += bins[ja, je] * w;
              weight += w;
            }
          }
          tmp[ia, ie] = sum / weight;
        }
      }
      return tmp;
    }

    private static float Sample(float[,] bins, double az, double el)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      double fa = az / 360 * azBins - 0.5;
      double fe = el / 90 * elBins - 0.5;
      int a0 = (int)Math.Floor(fa);
      int e0 = (int)Math.Floor(fe);
      double ta = fa - a0;
      double te = fe - e0;
      float v00 = Bin(bins, a0, e0);
      float v10 = Bin(bins, a0 + 1, e0);
      float v01 = Bin(bins, a0, e0 + 1);
      float v11 = Bin(bins, a0 + 1, e0 + 1);
      float v0 = (float)(v00 + (v10 - v00) * ta);
      float v1 = (float)(v01 + (v11 - v01) * ta);
      return (float)(v0 + (v1 - v0) * te);
    }

    private static float Bin(float[,] bins, int ia, int ie)
    {
      int azBins = bins.GetLength(0);
      int elBins = bins.GetLength(1);
      ia = (ia % azBins + azBins) % azBins;
      ie = Math.Clamp(ie, 0, elBins - 1);
      return bins[ia, ie];
    }

    private static Color HeatColor(float t)
    {
      t = Math.Clamp(t, 0, 1);
      // cold sky stays dark; hotter bins run blue → cyan → yellow → red
      if (t <= 0) return Color.FromArgb(0, 16, 22, 38);
      Color c = t < 0.25f ? Lerp(Color.FromArgb(20, 40, 120), Color.FromArgb(0, 180, 220), t / 0.25f)
        : t < 0.5f ? Lerp(Color.FromArgb(0, 180, 220), Color.FromArgb(80, 200, 60), (t - 0.25f) / 0.25f)
        : t < 0.75f ? Lerp(Color.FromArgb(80, 200, 60), Color.FromArgb(240, 210, 40), (t - 0.5f) / 0.25f)
        : Lerp(Color.FromArgb(240, 210, 40), Color.FromArgb(220, 40, 30), (t - 0.75f) / 0.25f);
      int alpha = (int)(80 + 175 * t);
      return Color.FromArgb(alpha, c);
    }

    private static Color Lerp(Color a, Color b, float t) => Color.FromArgb(
      (int)(a.R + (b.R - a.R) * t),
      (int)(a.G + (b.G - a.G) * t),
      (int)(a.B + (b.B - a.B) * t));
  }
}
