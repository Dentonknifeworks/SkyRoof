using System.ComponentModel;
using VE3NEA;

namespace SkyRoof
{
  // the denoising filter applied to an SSTV image before it is auto-saved
  public enum SstvSaveFilter
  {
    [Description("None")]
    None,
    [Description("Wiener")]
    Wiener,
    [Description("Non-local means")]
    Nlm,
  }

  public enum TelemetryViewMode
  {
    [Description("View by date")]
    Date,
    [Description("View by satellite")]
    Satellite,
  }

  public enum TelemetryAgeFilter
  {
    [Description("1 day")]
    Day1 = 1,
    [Description("7 days")]
    Days7 = 7,
    [Description("14 days")]
    Days14 = 14,
    [Description("30 days")]
    Days30 = 30,
    [Description("All")]
    All = 0,
  }

  public class TelemetrySettings
  {
    public const int DefaultBackgroundDecoderLimit = 8;
    public const int MinBackgroundDecoderLimit = 1;
    public const int MaxBackgroundDecoderLimit = 32;
    public const int DefaultPruneDays = 30;
    public const int MaxPruneDays = 3650;
    public const int MaxDatabaseSizeMb = 102400;

    [DisplayName("Background Decode")]
    [Description("Decode telemetry from other satellites that are currently in the SDR passband, not only the selected one. Each in-band downlink gets its own Doppler-tracked channel; frames appear under that satellite in the Telemetry panel. The selected satellite is unchanged. Uses extra CPU.")]
    [DefaultValue(true)]
    public bool BackgroundDecode { get; set; } = true;

    [DisplayName("Background Decoder Limit")]
    [Description("Maximum number of extra in-band telemetry channels besides the selected satellite. The status-bar decoder count includes the selected satellite, so it can reach this limit plus one. Higher values use more CPU.")]
    [DefaultValue(DefaultBackgroundDecoderLimit)]
    public int BackgroundDecoderLimit { get; set; } = DefaultBackgroundDecoderLimit;

    [DisplayName("Auto-Detect Telemetry")]
    [Description("During a pass of the selected satellite, quietly search for the modulation, baud rate, and framing when that transmitter is shown in red because SkyRoof cannot decode it yet. Other red transmitters in the SDR passband are searched the same way while Background Decode is on. Runs only for modes SkyRoof can learn, such as FSK, GFSK, GMSK, AFSK, and BPSK. Skips modes it cannot decode, such as LoRa and CW. A format that decodes is saved to transmitters-override.json, except on frequencies shared with a terrestrial service, such as 144.390 MHz APRS, which is not decoded. A find is also left unsaved when another satellite above the horizon already has that signal, on the same frequency or a few kilohertz away in the same channel. FSK and GMSK count as the same modulation, and a measured rate a few percent off still counts. Changing bands cancels the search. The Signal Details window stays closed.")]
    [DefaultValue(false)]
    public bool AutoDetectTelemetry { get; set; }

    [DisplayName("Save to File")]
    [Description("Save decoded frames to a file")]
    [DefaultValue(false)]
    public bool ArchiveToFile { get; set; }

    [DisplayName("Auto Prune")]
    [Description("When enabled, telemetry older than Telemetry Prune Days is deleted automatically. The prune-days value of 0 still disables age-based deletion.")]
    [DefaultValue(false)]
    public bool AutoPrune { get; set; }

    [DisplayName("Telemetry Prune Days")]
    [Description("When Auto Prune is on, telemetry older than this many days is deleted. 0 disables age-based pruning.")]
    [DefaultValue(DefaultPruneDays)]
    public int TelemetryPruneDays { get; set; } = DefaultPruneDays;

    [DisplayName("Telemetry Database Max Size (MB)")]
    [Description("Maximum size of the telemetry database in megabytes. When the file grows past this size the oldest entries are deleted. 0 disables the size limit.")]
    [DefaultValue(0)]
    public int TelemetryDatabaseMaxSizeMb { get; set; }

    [DisplayName("SSTV Auto-Save Filter")]
    [Description("Denoising filter applied to SSTV images when they are saved automatically")]
    [DefaultValue(SstvSaveFilter.Wiener)]
    [TypeConverter(typeof(EnumDescriptionConverter))]
    public SstvSaveFilter SstvSaveFilter { get; set; } = SstvSaveFilter.Wiener;

    [DisplayName("KISS Server")]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public KissServerSettings KissServer { get; set; } = new();

    [DisplayName("SatNOGS Upload")]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public SatnogsUploaderSettings SatnogsUploader { get; set; } = new();

    [DisplayName("Report to AMSAT")]
    [Description("Automatically offer to report reception to the AMSAT Satellite Status Page after decoding SSTV or logging a QSO. The Waterfall satellite menu still allows manual reports when this is off.")]
    [DefaultValue(true)]
    public bool ReportToAmsat { get; set; } = true;

    [Browsable(false)]
    [DefaultValue(247)]
    public int SplitterDistance { get; set; } = 247;

    // height of the text sub-panel below the image. This is the fixed panel of ImageSplitContainer, so it,
    // and not the splitter distance, is the quantity that survives a resize of the panel
    [Browsable(false)]
    [DefaultValue(106)]
    public int ImageTextHeight { get; set; } = 106;

    [Browsable(false)]
    public TelemetryViewMode ViewMode { get; set; } = TelemetryViewMode.Date;

    [Browsable(false)]
    public string ViewSatelliteId { get; set; } = "";

    [Browsable(false)]
    public TelemetryAgeFilter ViewAgeFilter { get; set; } = TelemetryAgeFilter.Days7;


    public override string ToString() { return string.Empty; }
  }
}
