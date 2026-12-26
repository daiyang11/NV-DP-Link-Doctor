using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace NvDpLinkDoctor
{
    internal sealed class LevelEntryRecord
    {
        public uint PreEmphasis;
        public uint DriveCurrent;
        public uint PreShoot;
        public uint TxPu;
    }

    internal sealed class VbiosSnapshotRecord
    {
        public string Key = "";
        public string GpuKey = "";
        public uint DriverVersion;
        public string DriverBranch = "";
        public uint OutputId;
        public uint PadlinkIndex;
        public uint LinkRateCode;
        public bool IsCleanFactory;
        public List<string> SuspiciousSlots = new List<string>();
        public string CapturedUtc = "";
        public LevelEntryRecord[] Entries = new LevelEntryRecord[16];
    }

    internal sealed class AppConfig
    {
        public string Language = "auto";
        public bool GuardEnabled = true;
        public string TargetDisplayKey = "";
        public int CustomDc = -1;
        public int CustomPe = -1;
        public int CustomTxPu = -1;
        public bool ReinforceSlot21 = true;
        public bool ReinforceSlot20 = true;
        public bool ReinforceSlot12 = true;
        public bool ReinforceSlot30 = false;
        public bool SscPatchedByTool;
        public List<string> PatchedEdidRegistryPaths = new List<string>();
        public Dictionary<string, string> EdidBackupFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string _baseDir;

        public static string BaseDir
        {
            get
            {
                if (!string.IsNullOrEmpty(_baseDir)) return _baseDir;
                string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                string candidate = Path.Combine(pd, "NV-DP-Link-Doctor");
                if (TryEnsureWritableDirectory(candidate))
                {
                    _baseDir = candidate;
                    return _baseDir;
                }
                string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                candidate = Path.Combine(lad, "NV-DP-Link-Doctor");
                try { Directory.CreateDirectory(candidate); } catch { }
                _baseDir = candidate;
                return _baseDir;
            }
        }

        public static string ConfigPath { get { return Path.Combine(BaseDir, "config.json"); } }
        public static string SnapshotsDir { get { return Path.Combine(BaseDir, "vbios_snapshots"); } }
        public static string EdidBackupDir { get { return Path.Combine(BaseDir, "edid_backups"); } }

        private static bool TryEnsureWritableDirectory(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write_test");
                File.WriteAllText(probe, "ok", Encoding.UTF8);
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigPath)) return cfg;
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                cfg.Language = ReadString(json, "language", cfg.Language);
                cfg.GuardEnabled = ReadBool(json, "guardEnabled", cfg.GuardEnabled);
                cfg.TargetDisplayKey = ReadString(json, "targetDisplayKey", cfg.TargetDisplayKey);
                cfg.CustomDc = ReadInt(json, "customDc", cfg.CustomDc);
                cfg.CustomPe = ReadInt(json, "customPe", cfg.CustomPe);
                cfg.CustomTxPu = ReadInt(json, "customTxPu", cfg.CustomTxPu);
                cfg.ReinforceSlot21 = ReadBool(json, "reinforceSlot21", cfg.ReinforceSlot21);
                cfg.ReinforceSlot20 = ReadBool(json, "reinforceSlot20", cfg.ReinforceSlot20);
                cfg.ReinforceSlot12 = ReadBool(json, "reinforceSlot12", cfg.ReinforceSlot12);
                cfg.ReinforceSlot30 = ReadBool(json, "reinforceSlot30", cfg.ReinforceSlot30);
                cfg.SscPatchedByTool = ReadBool(json, "sscPatchedByTool", cfg.SscPatchedByTool);
                cfg.PatchedEdidRegistryPaths = ReadStringArray(json, "patchedEdidRegistryPaths");
                cfg.EdidBackupFiles = ReadStringDict(json, "edidBackupFiles");
            }
            catch { }
            return cfg;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(BaseDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"language\": \"" + EscapeJson(Language) + "\",");
                sb.AppendLine("  \"guardEnabled\": " + BoolJson(GuardEnabled) + ",");
                sb.AppendLine("  \"targetDisplayKey\": \"" + EscapeJson(TargetDisplayKey) + "\",");
                sb.AppendLine("  \"customDc\": " + CustomDc + ",");
                sb.AppendLine("  \"customPe\": " + CustomPe + ",");
                sb.AppendLine("  \"customTxPu\": " + CustomTxPu + ",");
                sb.AppendLine("  \"reinforceSlot21\": " + BoolJson(ReinforceSlot21) + ",");
                sb.AppendLine("  \"reinforceSlot20\": " + BoolJson(ReinforceSlot20) + ",");
                sb.AppendLine("  \"reinforceSlot12\": " + BoolJson(ReinforceSlot12) + ",");
                sb.AppendLine("  \"reinforceSlot30\": " + BoolJson(ReinforceSlot30) + ",");
                sb.AppendLine("  \"sscPatchedByTool\": " + BoolJson(SscPatchedByTool) + ",");
                sb.Append("  \"patchedEdidRegistryPaths\": [");
                for (int i = 0; i < PatchedEdidRegistryPaths.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append("\"" + EscapeJson(PatchedEdidRegistryPaths[i]) + "\"");
                }
                sb.AppendLine("],");
                sb.AppendLine("  \"edidBackupFiles\": {");
                int idx = 0;
                foreach (KeyValuePair<string, string> kv in EdidBackupFiles)
                {
                    string comma = (idx < EdidBackupFiles.Count - 1) ? "," : "";
                    sb.AppendLine("    \"" + EscapeJson(kv.Key) + "\": \"" + EscapeJson(kv.Value) + "\"" + comma);
                    idx++;
                }
                sb.AppendLine("  }");
                sb.AppendLine("}");
                File.WriteAllText(ConfigPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public static VbiosSnapshotRecord LoadSnapshot(string key)
        {
            try
            {
                string path = GetSnapshotPath(key);
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                VbiosSnapshotRecord rec = new VbiosSnapshotRecord();
                rec.Key = ReadString(json, "key", key);
                rec.GpuKey = ReadString(json, "gpuKey", "");
                rec.DriverVersion = (uint)Math.Max(0, ReadInt(json, "driverVersion", 0));
                rec.DriverBranch = ReadString(json, "driverBranch", "");
                rec.OutputId = (uint)Math.Max(0, ReadInt(json, "outputId", 0));
                rec.PadlinkIndex = (uint)Math.Max(0, ReadInt(json, "padlinkIndex", 0));
                rec.LinkRateCode = (uint)Math.Max(0, ReadInt(json, "linkRateCode", 0));
                rec.IsCleanFactory = ReadBool(json, "isCleanFactory", false);
                rec.SuspiciousSlots = ReadStringArray(json, "suspiciousSlots");
                rec.CapturedUtc = ReadString(json, "capturedUtc", "");
                MatchCollection mc = Regex.Matches(json, "\\{\\s*\"pe\"\\s*:\\s*(\\d+)\\s*,\\s*\"dc\"\\s*:\\s*(\\d+)\\s*,\\s*\"ps\"\\s*:\\s*(\\d+)\\s*,\\s*\"txpu\"\\s*:\\s*(\\d+)\\s*\\}");
                if (mc.Count != 16) return null;
                for (int i = 0; i < 16; i++)
                {
                    rec.Entries[i] = new LevelEntryRecord
                    {
                        PreEmphasis = uint.Parse(mc[i].Groups[1].Value, CultureInfo.InvariantCulture),
                        DriveCurrent = uint.Parse(mc[i].Groups[2].Value, CultureInfo.InvariantCulture),
                        PreShoot = uint.Parse(mc[i].Groups[3].Value, CultureInfo.InvariantCulture),
                        TxPu = uint.Parse(mc[i].Groups[4].Value, CultureInfo.InvariantCulture)
                    };
                }
                return rec;
            }
            catch
            {
                return null;
            }
        }

        // Snapshot anti-pollution: never overwrite an existing clean factory snapshot with a non-clean snapshot.
        public static bool SaveSnapshotIfAllowed(VbiosSnapshotRecord rec)
        {
            if (rec == null || rec.Entries == null || rec.Entries.Length != 16) return false;
            try
            {
                VbiosSnapshotRecord existing = LoadSnapshot(rec.Key);
                if (existing != null)
                {
                    if (existing.IsCleanFactory && !rec.IsCleanFactory)
                        return false; // Anti-pollution guard!
                    if (existing.IsCleanFactory && rec.IsCleanFactory)
                        return false; // Already have clean factory snapshot for this exact GPU+Driver+Output+Rate.
                }

                Directory.CreateDirectory(SnapshotsDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"key\": \"" + EscapeJson(rec.Key) + "\",");
                sb.AppendLine("  \"gpuKey\": \"" + EscapeJson(rec.GpuKey) + "\",");
                sb.AppendLine("  \"driverVersion\": " + rec.DriverVersion + ",");
                sb.AppendLine("  \"driverBranch\": \"" + EscapeJson(rec.DriverBranch) + "\",");
                sb.AppendLine("  \"outputId\": " + rec.OutputId + ",");
                sb.AppendLine("  \"padlinkIndex\": " + rec.PadlinkIndex + ",");
                sb.AppendLine("  \"linkRateCode\": " + rec.LinkRateCode + ",");
                sb.AppendLine("  \"isCleanFactory\": " + BoolJson(rec.IsCleanFactory) + ",");
                sb.Append("  \"suspiciousSlots\": [");
                for (int i = 0; i < rec.SuspiciousSlots.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append("\"" + EscapeJson(rec.SuspiciousSlots[i]) + "\"");
                }
                sb.AppendLine("],");
                sb.AppendLine("  \"capturedUtc\": \"" + EscapeJson(rec.CapturedUtc) + "\",");
                sb.AppendLine("  \"entries\": [");
                for (int i = 0; i < 16; i++)
                {
                    LevelEntryRecord e = rec.Entries[i] ?? new LevelEntryRecord();
                    string comma = (i < 15) ? "," : "";
                    sb.AppendLine("    { \"pe\": " + e.PreEmphasis + ", \"dc\": " + e.DriveCurrent + ", \"ps\": " + e.PreShoot + ", \"txpu\": " + e.TxPu + " }" + comma);
                }
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                File.WriteAllText(GetSnapshotPath(rec.Key), sb.ToString(), Encoding.UTF8);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string BuildSnapshotKey(string gpuKey, uint driverVer, uint outputId, uint linkRateCode)
        {
            string safeGpu = Regex.Replace(gpuKey ?? "GPU", "[^A-Za-z0-9_]", "_");
            if (safeGpu.Length > 48) safeGpu = safeGpu.Substring(0, 48);
            return string.Format(CultureInfo.InvariantCulture, "{0}_D{1}_O{2:X}_R{3:X}", safeGpu, driverVer, outputId, linkRateCode);
        }

        private static string GetSnapshotPath(string key)
        {
            string safe = Regex.Replace(key ?? "default", "[^A-Za-z0-9_\\-]", "_");
            return Path.Combine(SnapshotsDir, safe + ".json");
        }

        internal static string EscapeJson(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
        }

        private static string UnescapeJson(string s)
        {
            if (s == null) return "";
            return s.Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", "\n");
        }

        private static string BoolJson(bool v) { return v ? "true" : "false"; }

        private static string ReadString(string json, string key, string def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? UnescapeJson(m.Groups[1].Value) : def;
        }

        private static int ReadInt(string json, string key, int def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            int val;
            return (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) ? val : def;
        }

        private static bool ReadBool(string json, string key, bool def)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success ? string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) : def;
        }

        private static List<string> ReadStringArray(string json, string key)
        {
            List<string> list = new List<string>();
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
            if (!m.Success) return list;
            MatchCollection mc = Regex.Matches(m.Groups[1].Value, "\"((?:\\\\.|[^\"\\\\])*)\"");
            foreach (Match item in mc)
                list.Add(UnescapeJson(item.Groups[1].Value));
            return list;
        }

        private static Dictionary<string, string> ReadStringDict(string json, string key)
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\\{(.*?)\\}", RegexOptions.Singleline);
            if (!m.Success) return dict;
            MatchCollection mc = Regex.Matches(m.Groups[1].Value, "\"((?:\\\\.|[^\"\\\\])*)\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            foreach (Match item in mc)
                dict[UnescapeJson(item.Groups[1].Value)] = UnescapeJson(item.Groups[2].Value);
            return dict;
        }
    }
}
