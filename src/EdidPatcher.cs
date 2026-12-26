using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvDpLinkDoctor
{
    internal sealed class EdidTimingEntry
    {
        public string Source = "";       // "EDID DTD", "CTA DTD", "DisplayID Type I", "DisplayID Type VII"
        public int BlockIndex;
        public int ByteOffset;           // Offset in full EDID buffer
        public int DidBlockStartOffset;  // Start of DisplayID payload (byte 1 of ext block) if DisplayID
        public int DidChecksumOffset;    // Byte offset of DisplayID checksum if DisplayID
        public bool IsDisplayId;
        public bool IsType7;             // Type VII uses 1 kHz steps; Type I uses 10 kHz steps
        public int ActiveWidth;
        public int ActiveHeight;
        public int HTotal;
        public int VTotal;
        public ulong PixelClockHz;
        public double RefreshHz { get { return (HTotal > 0 && VTotal > 0) ? (double)PixelClockHz / ((double)HTotal * VTotal) : 0.0; } }
    }

    internal sealed class EdidRedlineAnalysis
    {
        public bool HasEdid;
        public bool ShouldSuggestPatch;
        public string Reason = "";
        public EdidTimingEntry TargetTiming;
        public double TheoreticalLimitMHz;
        public double RedlineMHz;         // Theoretical * (1 - 0.006)
        public double TargetPclkMHz;      // Slightly under redline with tiny safety margin
        public double TargetRefreshHz;
        public string LinkClassName = "";
        public List<EdidTimingEntry> Timings = new List<EdidTimingEntry>();
    }

    internal static class EdidPatcher
    {
        // NVIDIA DP driver overhead threshold observed at ~0.6% below raw uncompressed RGB 8-bit bandwidth
        private const double DRIVER_OVERHEAD_MARGIN = 0.006;

        public static List<EdidTimingEntry> ParseAllTimings(byte[] edid)
        {
            List<EdidTimingEntry> list = new List<EdidTimingEntry>();
            if (edid == null || edid.Length < 128) return list;

            // Block 0 DTDs at 54, 72, 90, 108
            for (int off = 54; off <= 108; off += 18)
                TryParseBaseDtd(edid, 0, off, "EDID Block0 DTD", list);

            int blocks = edid.Length / 128;
            for (int b = 1; b < blocks; b++)
            {
                int baseOff = b * 128;
                byte tag = edid[baseOff];
                if (tag == 0x02) // CTA-861
                {
                    int dtdStart = edid[baseOff + 2];
                    if (dtdStart >= 4 && dtdStart <= 110)
                    {
                        for (int off = baseOff + dtdStart; off + 18 <= baseOff + 127; off += 18)
                            TryParseBaseDtd(edid, b, off, "CTA-861 DTD", list);
                    }
                }
                else if (tag == 0x70) // DisplayID 1.3 / 2.0
                {
                    ParseDisplayIdBlock(edid, b, baseOff, list);
                }
            }

            return list;
        }

        private static void TryParseBaseDtd(byte[] edid, int blockIdx, int off, string source, List<EdidTimingEntry> list)
        {
            if (off + 18 > edid.Length) return;
            int rawPclk = edid[off] | (edid[off + 1] << 8);
            if (rawPclk == 0) return;

            int hActive = edid[off + 2] | ((edid[off + 4] & 0xF0) << 4);
            int hBlank = edid[off + 3] | ((edid[off + 4] & 0x0F) << 8);
            int vActive = edid[off + 5] | ((edid[off + 7] & 0xF0) << 4);
            int vBlank = edid[off + 6] | ((edid[off + 7] & 0x0F) << 8);
            if (hActive < 320 || vActive < 200 || hBlank <= 0 || vBlank <= 0) return;

            EdidTimingEntry t = new EdidTimingEntry();
            t.Source = source;
            t.BlockIndex = blockIdx;
            t.ByteOffset = off;
            t.ActiveWidth = hActive;
            t.ActiveHeight = vActive;
            t.HTotal = hActive + hBlank;
            t.VTotal = vActive + vBlank;
            t.PixelClockHz = (ulong)rawPclk * 10000UL;
            list.Add(t);
        }

        private static void ParseDisplayIdBlock(byte[] edid, int blockIdx, int blockBase, List<EdidTimingEntry> list)
        {
            // Extension block layout: [0]=0x70, [1]=version, [2]=payloadLen, [3]=productType, [4]=extCount, [5..5+len-1]=data blocks, [5+len]=didChecksum, [127]=blockChecksum
            int didStart = blockBase + 1;
            int payloadLen = edid[blockBase + 2];
            int payloadStart = blockBase + 5;
            int payloadEnd = payloadStart + payloadLen;
            int didChecksumOff = payloadEnd;
            if (didChecksumOff >= blockBase + 127) return;

            int pos = payloadStart;
            while (pos + 3 <= payloadEnd)
            {
                byte dbTag = edid[pos];
                byte dbLen = edid[pos + 2];
                int dataStart = pos + 3;
                int dataEnd = dataStart + dbLen;
                if (dataEnd > payloadEnd) break;

                // Type I (0x03) = 20-byte timing, 10 kHz/step (value + 1)
                // Type VII (0x22) = 20-byte timing, 1 kHz/step (value + 1)
                if (dbTag == 0x03 || dbTag == 0x22)
                {
                    bool isType7 = (dbTag == 0x22);
                    for (int tOff = dataStart; tOff + 20 <= dataEnd; tOff += 20)
                    {
                        uint rawPclk = (uint)edid[tOff] | ((uint)edid[tOff + 1] << 8) | ((uint)edid[tOff + 2] << 16);
                        ulong pclkHz = (ulong)(rawPclk + 1u) * (isType7 ? 1000UL : 10000UL);
                        int hActive = (edid[tOff + 4] | (edid[tOff + 5] << 8)) + 1;
                        int hBlank = (edid[tOff + 6] | (edid[tOff + 7] << 8)) + 1;
                        int vActive = (edid[tOff + 12] | (edid[tOff + 13] << 8)) + 1;
                        int vBlank = (edid[tOff + 14] | (edid[tOff + 15] << 8)) + 1;
                        if (hActive < 320 || vActive < 200) continue;

                        EdidTimingEntry t = new EdidTimingEntry();
                        t.Source = isType7 ? "DisplayID Type VII" : "DisplayID Type I";
                        t.BlockIndex = blockIdx;
                        t.ByteOffset = tOff;
                        t.DidBlockStartOffset = didStart;
                        t.DidChecksumOffset = didChecksumOff;
                        t.IsDisplayId = true;
                        t.IsType7 = isType7;
                        t.ActiveWidth = hActive;
                        t.ActiveHeight = vActive;
                        t.HTotal = hActive + hBlank;
                        t.VTotal = vActive + vBlank;
                        t.PixelClockHz = pclkHz;
                        list.Add(t);
                    }
                }
                pos = dataEnd;
            }
        }

        public static EdidRedlineAnalysis Analyze(MonitorInfo monitor, DiagnosticReport report)
        {
            EdidRedlineAnalysis res = new EdidRedlineAnalysis();
            if (monitor == null || string.IsNullOrEmpty(monitor.MonitorRegistryEnumPath))
            {
                res.Reason = "Monitor registry path unavailable.";
                return res;
            }

            byte[] edid = NativeDisplayApi.ReadRawRegistryEdid(monitor.MonitorRegistryEnumPath);
            if (edid == null || edid.Length < 128)
            {
                res.Reason = "Could not read raw EDID from registry.";
                return res;
            }

            res.HasEdid = true;
            res.Timings = ParseAllTimings(edid);
            if (res.Timings.Count == 0)
            {
                res.Reason = "No detailed timings found in EDID.";
                return res;
            }

            // Determine max link ceiling (assume 4 lanes if unknown)
            byte bw = (report != null && report.MaxLinkRateBw != 0) ? report.MaxLinkRateBw : (byte)0x1E;
            int lanes = (report != null && report.MaxLaneCount > 0) ? report.MaxLaneCount : 4;
            double gbpsPerLane = NvApiInterop.LinkRateGbpsPerLane(bw);
            if (gbpsPerLane <= 0.1) gbpsPerLane = 8.10;
            // Effective 8b/10b pixel rate ceiling for 24bpp RGB 8-bit: (lanes * rateGbps * 0.8) / 24 * 1000 MHz
            double rawRgb8MHz = (lanes * gbpsPerLane * 0.8 * 1000.0) / 24.0;
            res.TheoreticalLimitMHz = rawRgb8MHz;
            res.RedlineMHz = rawRgb8MHz * (1.0 - DRIVER_OVERHEAD_MARGIN);
            res.TargetPclkMHz = Math.Floor((res.RedlineMHz - 0.5) * 100.0) / 100.0;
            res.LinkClassName = NvApiInterop.LinkRateName(bw) + " x " + lanes;

            // Find highest refresh DisplayID timing matching active resolution (or highest overall)
            EdidTimingEntry best = null;
            foreach (EdidTimingEntry t in res.Timings)
            {
                if (!t.IsDisplayId) continue;
                bool resMatch = (monitor.Width > 0 && t.ActiveWidth == monitor.Width && t.ActiveHeight == monitor.Height);
                if (best == null)
                {
                    best = t;
                }
                else
                {
                    bool curBestMatch = (monitor.Width > 0 && best.ActiveWidth == monitor.Width && best.ActiveHeight == monitor.Height);
                    if (resMatch && (!curBestMatch || t.RefreshHz > best.RefreshHz))
                        best = t;
                    else if (!curBestMatch && !resMatch && t.RefreshHz > best.RefreshHz)
                        best = t;
                }
            }
            if (best == null)
            {
                res.Reason = "No editable DisplayID timing found for active resolution.";
                return res;
            }

            res.TargetTiming = best;
            double pclkMHz = best.PixelClockHz / 1000000.0;
            res.TargetRefreshHz = (res.TargetPclkMHz * 1000000.0) / ((double)best.HTotal * best.VTotal);

            bool isForced422 = (report != null && report.DpInfo != null && report.DpInfo.Ok && report.DpInfo.ColorFormat == 1);
            bool slightlyOverRedline = (pclkMHz > res.RedlineMHz && pclkMHz <= rawRgb8MHz * 1.03);

            if (slightlyOverRedline && isForced422)
            {
                res.ShouldSuggestPatch = true;
                res.Reason = string.Format(CultureInfo.InvariantCulture,
                    "Highest timing ({0:F2} MHz) exceeds NVIDIA ~0.6% RGB 8-bit redline ({1:F2} MHz) and is currently YCbCr 4:2:2. Minimal trim to {2:F2} MHz ({3:F2} Hz) recommended.",
                    pclkMHz, res.RedlineMHz, res.TargetPclkMHz, res.TargetRefreshHz);
            }
            else if (slightlyOverRedline)
            {
                res.ShouldSuggestPatch = true;
                res.Reason = string.Format(CultureInfo.InvariantCulture,
                    "Highest timing ({0:F2} MHz) slightly exceeds the {1:F2} MHz driver redline (raw limit {2:F2} MHz). Patch available if Full RGB is rejected.",
                    pclkMHz, res.RedlineMHz, res.TheoreticalLimitMHz);
            }
            else if (pclkMHz <= res.RedlineMHz)
            {
                res.ShouldSuggestPatch = false;
                res.Reason = string.Format(CultureInfo.InvariantCulture,
                    "Highest timing ({0:F2} MHz) is already within the Full RGB 8-bit redline ({1:F2} MHz). No EDID patch needed.",
                    pclkMHz, res.RedlineMHz);
            }
            else
            {
                res.ShouldSuggestPatch = false;
                res.Reason = string.Format(CultureInfo.InvariantCulture,
                    "Timing ({0:F2} MHz) is significantly above uncompressed {1} ceiling ({2:F2} MHz); DSC is required rather than pixel-clock trimming.",
                    pclkMHz, res.LinkClassName, res.TheoreticalLimitMHz);
            }

            return res;
        }

        public static bool ApplyMinimalPclkPatch(MonitorInfo monitor, EdidRedlineAnalysis analysis, AppConfig cfg, out string message)
        {
            message = "";
            if (monitor == null || analysis == null || analysis.TargetTiming == null || !analysis.TargetTiming.IsDisplayId)
            {
                message = "No supported DisplayID target timing selected.";
                return false;
            }
            if (string.IsNullOrEmpty(monitor.MonitorRegistryEnumPath))
            {
                message = "Monitor registry path missing.";
                return false;
            }

            try
            {
                byte[] orig = NativeDisplayApi.ReadRawRegistryEdid(monitor.MonitorRegistryEnumPath);
                if (orig == null || orig.Length < 256 || (orig.Length % 128) != 0)
                {
                    message = "Raw EDID length invalid for DisplayID patch.";
                    return false;
                }

                // Permanent backup of factory EDID before modifying
                Directory.CreateDirectory(AppConfig.EdidBackupDir);
                string safeId = Regex.Replace(monitor.MonitorHardwareId ?? "DISPLAY", "[^A-Za-z0-9_]", "_");
                string backupPath = Path.Combine(AppConfig.EdidBackupDir, safeId + "_factory_edid.bin");
                if (!File.Exists(backupPath))
                    File.WriteAllBytes(backupPath, orig);
                cfg.EdidBackupFiles[monitor.MonitorRegistryEnumPath] = backupPath;

                byte[] patched = new byte[orig.Length];
                Array.Copy(orig, patched, orig.Length);

                EdidTimingEntry t = analysis.TargetTiming;
                ulong newPclkHz = (ulong)Math.Round(analysis.TargetPclkMHz * 1000000.0);
                uint step = t.IsType7 ? 1000u : 10000u;
                uint rawVal = (uint)(newPclkHz / step) - 1u;

                patched[t.ByteOffset] = (byte)(rawVal & 0xFFu);
                patched[t.ByteOffset + 1] = (byte)((rawVal >> 8) & 0xFFu);
                patched[t.ByteOffset + 2] = (byte)((rawVal >> 16) & 0xFFu);

                // Recompute DisplayID inner checksum
                int dsum = 0;
                for (int i = t.DidBlockStartOffset; i < t.DidChecksumOffset; i++)
                    dsum = (dsum + patched[i]) & 0xFF;
                patched[t.DidChecksumOffset] = (byte)((256 - dsum) & 0xFF);

                // Recompute 128-byte EDID extension block checksum
                int blockStart = t.BlockIndex * 128;
                int bsum = 0;
                for (int i = blockStart; i < blockStart + 127; i++)
                    bsum = (bsum + patched[i]) & 0xFF;
                patched[blockStart + 127] = (byte)((256 - bsum) & 0xFF);

                string overrideKey = monitor.MonitorRegistryEnumPath + @"\EDID_OVERRIDE";
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(overrideKey))
                {
                    if (k == null)
                    {
                        message = "Failed to open/create EDID_OVERRIDE key.";
                        return false;
                    }
                    int blocks = patched.Length / 128;
                    for (int b = 0; b < blocks; b++)
                    {
                        byte[] blk = new byte[128];
                        Array.Copy(patched, b * 128, blk, 0, 128);
                        k.SetValue(b.ToString(CultureInfo.InvariantCulture), blk, RegistryValueKind.Binary);
                    }
                }

                if (!cfg.PatchedEdidRegistryPaths.Contains(overrideKey))
                    cfg.PatchedEdidRegistryPaths.Add(overrideKey);
                cfg.Save();

                message = string.Format(CultureInfo.InvariantCulture,
                    "Patched pixel clock to {0:F2} MHz ({1:F2} Hz) with factory HT/VT preserved. Restart GPU driver or reboot PC to take effect.",
                    analysis.TargetPclkMHz, analysis.TargetRefreshHz);
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to write EDID_OVERRIDE: " + ex.Message;
                return false;
            }
        }

        public static bool RestoreFactoryEdid(string monitorRegistryEnumPath, AppConfig cfg, out string message)
        {
            message = "";
            if (string.IsNullOrEmpty(monitorRegistryEnumPath))
            {
                message = "Monitor registry path missing.";
                return false;
            }
            string overrideKey = monitorRegistryEnumPath.EndsWith(@"\EDID_OVERRIDE", StringComparison.OrdinalIgnoreCase)
                ? monitorRegistryEnumPath
                : (monitorRegistryEnumPath + @"\EDID_OVERRIDE");
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(overrideKey, false);
                cfg.PatchedEdidRegistryPaths.RemoveAll(delegate (string p)
                {
                    return string.Equals(p, overrideKey, StringComparison.OrdinalIgnoreCase);
                });
                cfg.Save();
                message = "EDID_OVERRIDE removed. Restart GPU driver or reboot PC to take effect.";
                return true;
            }
            catch (Exception ex)
            {
                message = "Failed to remove EDID_OVERRIDE: " + ex.Message;
                return false;
            }
        }
    }
}
