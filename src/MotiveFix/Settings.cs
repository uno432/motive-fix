// MV7+ settings map (same names and encodings as mv7/settings.py and mv7ctl presets).
using System;
using System.Collections.Generic;
using System.Linq;

namespace MotiveFix
{
    public enum Kind { Bool, Choice, Int, Int16, Db, Color, Text }

    public sealed class Setting
    {
        public string Name;
        public uint Addr;
        public Kind Kind;
        public string[] Labels = new string[0];   // Choice: preset/CLI names
        public int[] Values = new int[0];         // Choice: raw value for each label
        public int Lo, Hi;
        public bool ReadOnly;

        public object Decode(byte[] raw)
        {
            switch (Kind)
            {
                case Kind.Bool: return raw.Length > 0 && raw[0] != 0;
                case Kind.Choice:
                    int i = Array.IndexOf(Values, raw.Length > 0 ? raw[0] : -1);
                    return i;                                    // index into Labels, -1 = unknown
                case Kind.Int: return raw.Length > 0 ? raw[0] : 0;
                case Kind.Int16: return raw.Length >= 2 ? (int)(short)(raw[0] << 8 | raw[1]) : 0;
                case Kind.Db: return raw.Length >= 2 ? (short)(raw[0] << 8 | raw[1]) / 100.0 : 0.0;
                case Kind.Color: return raw.Length >= 4 ? (raw[1] << 16 | raw[2] << 8 | raw[3]) : 0;
                case Kind.Text: return raw.Length >= 2 ? System.Text.Encoding.ASCII.GetString(raw, 2, Math.Min(raw[1], raw.Length - 2)) : "";
            }
            return null;
        }

        public byte[] EncodeBool(bool v) { return new[] { (byte)(v ? 1 : 0) }; }
        public byte[] EncodeChoice(int index) { return new[] { (byte)Values[index] }; }
        public byte[] EncodeInt(int v)
        {
            v = Math.Max(Lo, Math.Min(Hi, v));
            if (Kind == Kind.Int16) return new[] { (byte)(v >> 8), (byte)v };
            return new[] { (byte)v };
        }
        public byte[] EncodeDb(double db)
        {
            int v = (int)Math.Round(Math.Max(Lo, Math.Min(Hi, db)) * 100);
            return new[] { (byte)(v >> 8), (byte)v };
        }
        public byte[] EncodeColor(int rgb) { return new byte[] { 0, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb }; }

        // ----- preset text format (matches mv7ctl JSON values) -----
        public string ToPresetText(byte[] raw)
        {
            object v = Decode(raw);
            switch (Kind)
            {
                case Kind.Bool: return (bool)v ? "on" : "off";
                case Kind.Choice: int i = (int)v; return i >= 0 ? Labels[i] : null;
                case Kind.Db: return ((double)v).ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                case Kind.Color: return "#" + ((int)v).ToString("X6");
                default: return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public byte[] FromPresetText(string t)
        {
            t = t.Trim().ToLowerInvariant();
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            switch (Kind)
            {
                case Kind.Bool:
                    if (t == "on" || t == "true" || t == "1") return EncodeBool(true);
                    if (t == "off" || t == "false" || t == "0") return EncodeBool(false);
                    break;
                case Kind.Choice:
                    int i = Array.IndexOf(Labels, t);
                    if (i >= 0) return EncodeChoice(i);
                    break;
                case Kind.Int: case Kind.Int16: return EncodeInt(int.Parse(t, ci));
                case Kind.Db: return EncodeDb(double.Parse(t.Replace("db", ""), ci));
                case Kind.Color: return EncodeColor(Convert.ToInt32(t.TrimStart('#'), 16));
            }
            throw new FormatException(Name + ": invalid value '" + t + "'");
        }
    }

    public static class Settings
    {
        static Setting B(string n, uint a) { return new Setting { Name = n, Addr = a, Kind = Kind.Bool }; }
        static Setting C(string n, uint a, string[] labels, int[] values) { return new Setting { Name = n, Addr = a, Kind = Kind.Choice, Labels = labels, Values = values }; }
        static Setting I(string n, uint a, int lo, int hi, Kind k = Kind.Int) { return new Setting { Name = n, Addr = a, Kind = k, Lo = lo, Hi = hi }; }

        public static readonly Setting Model = new Setting { Name = "model", Addr = 0x01000012, Kind = Kind.Text, ReadOnly = true };
        public static readonly Setting Serial = new Setting { Name = "serial", Addr = 0x01000002, Kind = Kind.Text, ReadOnly = true };

        public static readonly Setting Mute = B("mute", 0x02000104);
        public static readonly Setting MuteButton = B("mute-button", 0x010C0060);
        public static readonly Setting AutoLevel = B("auto-level", 0x02000185);
        public static readonly Setting Gain = I("gain", 0x02000102, 0, 36, Kind.Db);
        public static readonly Setting GainLock = B("gain-lock", 0x020001F3);
        public static readonly Setting Compressor = C("compressor", 0x0200015C, new[] { "off", "light", "medium", "heavy" }, new[] { 0, 1, 2, 3 });
        public static readonly Setting Limiter = B("limiter", 0x02000151);
        public static readonly Setting MonitorMic = I("monitor-mic", 0x02000186, 0, 100);
        public static readonly Setting MonitorPlayback = I("monitor-playback", 0x02030186, 0, 100);
        public static readonly Setting Tone = I("tone", 0x02000204, -100, 100, Kind.Int16);
        public static readonly Setting Reverb = B("reverb", 0x02000382);
        public static readonly Setting ReverbMonitoring = B("reverb-monitoring", 0x02000385);
        public static readonly Setting ReverbType = C("reverb-type", 0x02000383, new[] { "studio", "plate", "hall" }, new[] { 0, 1, 2 });
        public static readonly Setting ReverbIntensity = I("reverb-intensity", 0x02000384, 0, 100);
        public static readonly Setting Denoiser = B("denoiser", 0x02000158);
        public static readonly Setting PopperStopper = B("popper-stopper", 0x02000381);
        public static readonly Setting HighPass = C("high-pass", 0x02000106, new[] { "off", "75hz", "150hz" }, new[] { 0, 1, 2 });
        public static readonly Setting LedBehavior = C("led-behavior", 0x010C00A4, new[] { "live", "pulsing", "solid" }, new[] { 0, 1, 2 });
        public static readonly Setting LedBrightness = C("led-brightness", 0x010C0042, new[] { "low", "med", "high", "max" }, new[] { 3, 4, 5, 6 });
        public static readonly Setting MeterTheme = C("meter-theme", 0x010C00A5, new[] { "shure", "custom" }, new[] { 0, 1 });
        public static readonly Setting LedColor = new Setting { Name = "led-color", Addr = 0x010C00A2, Kind = Kind.Color };

        public static readonly Setting[] All =
        {
            Model, Serial, Mute, MuteButton, AutoLevel, Gain, GainLock, Compressor, Limiter, MonitorMic, MonitorPlayback,
            Tone, Reverb, ReverbMonitoring, ReverbType, ReverbIntensity, Denoiser, PopperStopper, HighPass,
            LedBehavior, LedBrightness, MeterTheme, LedColor
        };

        public static readonly Dictionary<uint, Setting> ByAddr = All.ToDictionary(s => s.Addr);
        public static readonly Dictionary<string, Setting> ByName = All.ToDictionary(s => s.Name);
    }
}
