using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NvDpLinkDoctor
{
    internal sealed class DiagnosticReport
    {
        public DateTime TimestampUtc = DateTime.UtcNow;
        public MonitorInfo Monitor;
        public NvDisplayBinding Binding;
        public NvDpInfo DpInfo;
        public bool IsAdmin;

        public bool DpcdOk;
        public string DpcdNote = "";
        public int DpcdRevisionMajor;
        public int DpcdRevisionMinor;
        public byte MaxLinkRateBw;
        public byte MaxLaneCount;
        public int BaseDpcdRevisionMajor;
        public int BaseDpcdRevisionMinor;
        public byte BaseMaxLinkRateBw;
        public byte BaseMaxLaneCount;
        public bool HasExtendedDpcd;
        public int ExtDpcdRevisionMajor;
        public int ExtDpcdRevisionMinor;
        public byte ExtMaxLinkRateBw;
        public byte ExtMaxLaneCount;
        public bool EnhancedFrameCap;
        public bool Tps3Cap;
        public bool Tps4Cap;
        public bool DownspreadCap;

        public bool DscSupported;
        public int DscMajor;
        public int DscMinor;

        public bool LttprProbed;
        public bool LttprPresent;
        public int LttprRevMajor;
        public int LttprRevMinor;
        public byte LttprMaxLinkRate;
        public int LttprRepeaterCount;
        public string LttprMode = "Unknown";

        public byte CurrentBw;
        public byte CurrentLaneCount;
        public bool SscEnabled;
        public int[] Vs = new int[4];
        public int[] Pe = new int[4];
        public int[] LaneStatus = new int[4];
        public bool InterlaneAligned;
        public byte SinkStatus;
        public int[] SymbolErrors = new int[4];
        public bool[] SymbolErrorsValid = new bool[4];

        public FuseState FuseState = FuseState.NotApplicable;
        public string FuseReason = "";
        public List<GateResult> Gates = new List<GateResult>();
        public SafeEnvelope Envelope;

        public int TotalSymbolErrors
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < 4; i++)
                    if (SymbolErrorsValid[i]) sum += SymbolErrors[i];
                return sum;
            }
        }

        public bool AllLanesLocked
        {
            get
            {
                return DpcdOk &&
                       LaneStatus[0] == 7 && LaneStatus[1] == 7 &&
                       LaneStatus[2] == 7 && LaneStatus[3] == 7 &&
                       InterlaneAligned;
            }
        }
    }

    internal static class DpcdDiagnostics
    {
        public static DiagnosticReport Collect(MonitorInfo monitor, NvApiInterop nvApi, NvDisplayBinding binding, AntiBsodFuse fuse, bool isAdmin)
        {
            DiagnosticReport r = new DiagnosticReport();
            r.Monitor = monitor;
            r.Binding = binding;
            r.IsAdmin = isAdmin;

            if (monitor == null)
            {
                r.DpcdNote = "No monitor selected.";
                return r;
            }

            bool isNvDirect = (monitor.GpuVendor == GpuVendor.Nvidia && binding != null && binding.IsBound);
            if (!isNvDirect)
            {
                r.DpcdNote = I18n.T("diag_non_nv_notice");
                if (fuse != null)
                {
                    r.FuseState = fuse.ArmAndValidate(monitor, nvApi, binding, 0, isAdmin);
                    r.FuseReason = fuse.StatusReason;
                    r.Gates = new List<GateResult>(fuse.Gates);
                }
                return r;
            }

            r.DpInfo = nvApi.GetDisplayPortInfo(binding);

            uint targetDisplayId = binding.DisplayId;
            int nvStatus;
            uint auxResult;

            // DPCD 0x0000..0x000F (Receiver Capability)
            byte[] cap = nvApi.ReadDpcd(targetDisplayId, 0x0000u, 16, out nvStatus, out auxResult);
            if (cap != null)
            {
                r.BaseDpcdRevisionMajor = (cap[0] >> 4) & 0x0F;
                r.BaseDpcdRevisionMinor = cap[0] & 0x0F;
                r.BaseMaxLinkRateBw = cap[1];
                r.BaseMaxLaneCount = (byte)(cap[2] & 0x1F);

                r.DpcdRevisionMajor = r.BaseDpcdRevisionMajor;
                r.DpcdRevisionMinor = r.BaseDpcdRevisionMinor;
                r.MaxLinkRateBw = r.BaseMaxLinkRateBw;
                r.MaxLaneCount = r.BaseMaxLaneCount;
                r.EnhancedFrameCap = (cap[2] & 0x80) != 0;
                r.Tps3Cap = (cap[2] & 0x40) != 0;
                r.DownspreadCap = (cap[3] & 0x01) != 0;
                r.Tps4Cap = (cap[3] & 0x80) != 0;

                // Extended Receiver Capability Field Present (DPCD 0x000E bit 7)
                if ((cap[0x0E] & 0x80) != 0)
                {
                    byte[] extCap = nvApi.ReadDpcd(targetDisplayId, 0x2200u, 16, out nvStatus, out auxResult);
                    if (extCap != null && extCap[0] != 0)
                    {
                        r.HasExtendedDpcd = true;
                        r.ExtDpcdRevisionMajor = (extCap[0] >> 4) & 0x0F;
                        r.ExtDpcdRevisionMinor = extCap[0] & 0x0F;
                        r.ExtMaxLinkRateBw = extCap[1];
                        r.ExtMaxLaneCount = (byte)(extCap[2] & 0x1F);

                        r.DpcdRevisionMajor = r.ExtDpcdRevisionMajor;
                        r.DpcdRevisionMinor = r.ExtDpcdRevisionMinor;
                        if (r.ExtMaxLinkRateBw != 0)
                            r.MaxLinkRateBw = r.ExtMaxLinkRateBw;
                        if (r.ExtMaxLaneCount != 0)
                            r.MaxLaneCount = r.ExtMaxLaneCount;

                        r.EnhancedFrameCap = r.EnhancedFrameCap || ((extCap[2] & 0x80) != 0);
                        r.Tps3Cap = r.Tps3Cap || ((extCap[2] & 0x40) != 0);
                        r.DownspreadCap = r.DownspreadCap || ((extCap[3] & 0x01) != 0);
                        r.Tps4Cap = r.Tps4Cap || ((extCap[3] & 0x80) != 0);
                    }
                }
            }

            // DPCD 0x0060..0x0061 (DSC Capability)
            byte[] dsc = nvApi.ReadDpcd(targetDisplayId, 0x0060u, 2, out nvStatus, out auxResult);
            if (dsc != null)
            {
                r.DscSupported = (dsc[0] & 0x01) != 0;
                r.DscMajor = dsc[1] & 0x0F;
                r.DscMinor = (dsc[1] >> 4) & 0x0F;
            }

            // DPCD 0xF0000..0xF0005 (LTTPR / USB-C Retimer Capability)
            byte[] lttpr = nvApi.ReadDpcd(targetDisplayId, 0xF0000u, 6, out nvStatus, out auxResult);
            if (lttpr != null)
            {
                r.LttprProbed = true;
                byte rev = lttpr[0];
                byte cntCode = lttpr[2];
                if (rev != 0x00 || cntCode != 0x00)
                {
                    r.LttprPresent = true;
                    r.LttprRevMajor = (rev >> 4) & 0x0F;
                    r.LttprRevMinor = rev & 0x0F;
                    r.LttprMaxLinkRate = lttpr[1];
                    r.LttprRepeaterCount = DecodeLttprCount(cntCode);
                    byte modeVal = lttpr[3];
                    if (modeVal == 0x55) r.LttprMode = "Transparent (0x55)";
                    else if (modeVal == 0xAA) r.LttprMode = "Non-Transparent (0xAA)";
                    else r.LttprMode = "0x" + modeVal.ToString("X2");
                }
            }

            // DPCD 0x0100..0x0108 (Link Configuration)
            byte[] cfg = nvApi.ReadDpcd(targetDisplayId, 0x0100u, 9, out nvStatus, out auxResult);
            // DPCD 0x0200..0x0207 (Lane/Sink Status)
            byte[] st = nvApi.ReadDpcd(targetDisplayId, 0x0200u, 8, out nvStatus, out auxResult);
            // DPCD 0x0210..0x0217 (Symbol Error Count)
            byte[] err = nvApi.ReadDpcd(targetDisplayId, 0x0210u, 8, out nvStatus, out auxResult);

            if (cfg != null && st != null && err != null)
            {
                r.CurrentBw = cfg[0];
                r.CurrentLaneCount = (byte)(cfg[1] & 0x1F);
                r.SscEnabled = ((cfg[7] >> 4) & 1) != 0;
                for (int k = 0; k < 4; k++)
                {
                    r.Vs[k] = cfg[3 + k] & 0x03;
                    r.Pe[k] = (cfg[3 + k] >> 3) & 0x03;
                    int rawErr = err[2 * k] | (err[2 * k + 1] << 8);
                    r.SymbolErrorsValid[k] = (rawErr & 0x8000) != 0;
                    r.SymbolErrors[k] = rawErr & 0x7FFF;
                }
                r.LaneStatus[0] = st[2] & 0x07;
                r.LaneStatus[1] = (st[2] >> 4) & 0x07;
                r.LaneStatus[2] = st[3] & 0x07;
                r.LaneStatus[3] = (st[3] >> 4) & 0x07;
                r.InterlaneAligned = (st[4] & 0x01) != 0;
                r.SinkStatus = st[5];
                r.DpcdOk = true;
            }
            else
            {
                r.DpcdNote = I18n.T("diag_aux_no_resp");
            }

            // Determine RM link rate code from live DPCD BW (preferred), else NVAPI DP info, else HBR3 default
            uint rmRateCode = NvApiInterop.DpcdBwToRmCode(r.CurrentBw);
            if (rmRateCode == 0 && r.DpInfo != null && r.DpInfo.Ok)
                rmRateCode = NvApiInterop.LinkRateEnumToRmCode(r.DpInfo.LinkRateCode);
            if (rmRateCode == 0)
                rmRateCode = 0x32Au;

            if (fuse != null)
            {
                r.FuseState = fuse.ArmAndValidate(monitor, nvApi, binding, rmRateCode, isAdmin);
                r.FuseReason = fuse.StatusReason;
                r.Gates = new List<GateResult>(fuse.Gates);
                r.Envelope = fuse.Envelope;
            }

            return r;
        }

        public static bool ClearSymbolErrors(NvApiInterop nvApi, NvDisplayBinding binding)
        {
            if (nvApi == null || binding == null || binding.DisplayId == 0) return false;
            int st;
            uint res;
            return nvApi.ReadDpcd(binding.DisplayId, 0x0210u, 8, out st, out res) != null;
        }

        private static int DecodeLttprCount(byte code)
        {
            // DP 1.4a / 2.0 PHY_REPEATER_CNT encoding
            if (code == 0x80) return 1;
            if (code == 0x40) return 2;
            if (code == 0x20) return 3;
            if (code == 0x10) return 4;
            if (code == 0x08) return 5;
            if (code == 0x04) return 6;
            if (code == 0x02) return 7;
            if (code == 0x01) return 8;
            return 0;
        }

        public static string GenerateSanitizedMarkdownReport(DiagnosticReport r)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# NV-DP-Link-Doctor Diagnostic Report (Sanitized)");
            sb.AppendLine();
            sb.AppendLine("- **Timestamp (UTC)**: " + r.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("- **OS**: " + Environment.OSVersion.VersionString + " (" + (Environment.Is64BitOperatingSystem ? "x64" : "x86") + ")");
            sb.AppendLine("- **Elevated (Admin)**: " + (r.IsAdmin ? "Yes" : "No (Read-Only)"));
            sb.AppendLine();

            sb.AppendLine("## 1. Display & GPU Topology");
            if (r.Monitor != null)
            {
                sb.AppendLine("- **Display**: " + SanitizeText(r.Monitor.FriendlyName));
                sb.AppendLine("- **Monitor PNP ID**: " + SanitizeText(r.Monitor.MonitorHardwareId) + " *(instance hash & serial redacted)*");
                sb.AppendLine("- **Output Technology**: " + r.Monitor.OutputTechnologyName);
                sb.AppendLine("- **GPU Vendor**: " + r.Monitor.GpuVendor);
                sb.AppendLine("- **GPU PCI ID**: " + SanitizeText(r.Monitor.GpuShortHardwareKey));
                if (r.Binding != null && r.Binding.IsBound)
                {
                    sb.AppendLine("- **GPU Model**: " + SanitizeText(r.Binding.GpuName));
                    sb.AppendLine("- **NVIDIA Driver**: " + (r.Binding.DriverVersion / 100.0).ToString("F2", CultureInfo.InvariantCulture) + " (" + SanitizeText(r.Binding.DriverBranch) + ")");
                }
                sb.AppendLine("- **Active Mode**: " + r.Monitor.Width + "x" + r.Monitor.Height + " @ " + r.Monitor.RefreshRateExact.ToString("F3", CultureInfo.InvariantCulture) + " Hz (reported " + r.Monitor.RefreshRateRounded + " Hz)");
                sb.AppendLine("- **Pixel Clock**: " + (r.Monitor.PixelClockHz / 1000000.0).ToString("F3", CultureInfo.InvariantCulture) + " MHz (HT=" + r.Monitor.HTotal + ", VT=" + r.Monitor.VTotal + ")");
                sb.AppendLine("- **EDID_OVERRIDE Present**: " + (r.Monitor.HasEdidOverride ? "Yes" : "No"));
            }
            sb.AppendLine();

            if (r.DpInfo != null && r.DpInfo.Ok)
            {
                string fmt = r.DpInfo.ColorFormat == 0 ? "RGB" : (r.DpInfo.ColorFormat == 1 ? "YCbCr 4:2:2" : (r.DpInfo.ColorFormat == 2 ? "YCbCr 4:4:4" : "fmt=" + r.DpInfo.ColorFormat));
                string bpc = r.DpInfo.Bpc == 2 ? "8-bit" : (r.DpInfo.Bpc == 3 ? "10-bit" : (r.DpInfo.Bpc == 1 ? "6-bit" : "bpc=" + r.DpInfo.Bpc));
                string rng = r.DpInfo.DynamicRange == 0 ? "Full (0-255)" : (r.DpInfo.DynamicRange == 1 ? "Limited (16-235)" : "Unknown");
                sb.AppendLine("## 2. Color & NVAPI Link");
                sb.AppendLine("- **Color Format**: " + fmt + " / " + bpc + " / " + rng);
                sb.AppendLine("- **NVAPI Lanes**: " + r.DpInfo.Lanes);
                sb.AppendLine();
            }

            sb.AppendLine("## 3. DPCD Capabilities & Signal Health");
            if (r.DpcdOk)
            {
                if (r.HasExtendedDpcd)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "- **DPCD Revision**: {0}.{1} (Extended 0x2200) / {2}.{3} (Base 0x0000)",
                        r.ExtDpcdRevisionMajor, r.ExtDpcdRevisionMinor,
                        r.BaseDpcdRevisionMajor, r.BaseDpcdRevisionMinor));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "- **Max Capability**: {0} x {1} lanes (Extended 0x2200; Base 0x0001: {2} x {3})",
                        NvApiInterop.LinkRateName(r.MaxLinkRateBw), r.MaxLaneCount,
                        NvApiInterop.LinkRateName(r.BaseMaxLinkRateBw), r.BaseMaxLaneCount));
                }
                else
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "- **DPCD Revision**: {0}.{1} (Base 0x0000)",
                        r.BaseDpcdRevisionMajor, r.BaseDpcdRevisionMinor));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "- **Max Capability**: {0} x {1} lanes",
                        NvApiInterop.LinkRateName(r.BaseMaxLinkRateBw), r.BaseMaxLaneCount));
                }
                sb.AppendLine("- **Active Link**: " + NvApiInterop.LinkRateName(r.CurrentBw) + " x " + r.CurrentLaneCount + " lanes");
                sb.AppendLine("- **SSC (Downspread)**: Cap=" + (r.DownspreadCap ? "Yes" : "No") + ", Active=" + (r.SscEnabled ? "ON" : "OFF"));
                sb.AppendLine("- **Enhanced Frame / TPS3 / TPS4**: " + r.EnhancedFrameCap + " / " + r.Tps3Cap + " / " + r.Tps4Cap);
                sb.AppendLine("- **DSC (`0x0060`)**: " + (r.DscSupported ? ("Supported (v" + r.DscMajor + "." + r.DscMinor + ")") : "Not Supported"));
                if (r.LttprProbed)
                {
                    sb.AppendLine("- **LTTPR Retimer (`0xF0000`)**: " + (r.LttprPresent
                        ? ("Present (v" + r.LttprRevMajor + "." + r.LttprRevMinor + ", count=" + r.LttprRepeaterCount + ", mode=" + r.LttprMode + ", maxRate=" + NvApiInterop.LinkRateName(r.LttprMaxLinkRate) + ")")
                        : "Not Detected"));
                }
                sb.AppendLine("- **Negotiated VS / PE (L0..L3)**: " +
                    string.Format(CultureInfo.InvariantCulture, "({0},{1}) / ({2},{3}) / ({4},{5}) / ({6},{7})",
                    r.Vs[0], r.Pe[0], r.Vs[1], r.Pe[1], r.Vs[2], r.Pe[2], r.Vs[3], r.Pe[3]));
                sb.AppendLine("- **Lane Lock (CR/EQ/SL, 7=locked)**: " +
                    r.LaneStatus[0] + "/" + r.LaneStatus[1] + "/" + r.LaneStatus[2] + "/" + r.LaneStatus[3] +
                    " | Interlane Align=" + (r.InterlaneAligned ? "1" : "0") +
                    " | SinkStatus=0x" + r.SinkStatus.ToString("X2"));
                sb.AppendLine("- **Symbol Error Counts (`0x0210..0x0217`)**: " +
                    string.Format(CultureInfo.InvariantCulture, "L0={0}{4}, L1={1}{5}, L2={2}{6}, L3={3}{7}",
                    r.SymbolErrors[0], r.SymbolErrors[1], r.SymbolErrors[2], r.SymbolErrors[3],
                    r.SymbolErrorsValid[0] ? "" : "(n/a)", r.SymbolErrorsValid[1] ? "" : "(n/a)",
                    r.SymbolErrorsValid[2] ? "" : "(n/a)", r.SymbolErrorsValid[3] ? "" : "(n/a)"));
            }
            else
            {
                sb.AppendLine("- Status: " + SanitizeText(r.DpcdNote));
            }
            sb.AppendLine();

            sb.AppendLine("## 4. Anti-BSOD Fuse Status");
            sb.AppendLine("- **State**: `" + r.FuseState + "`");
            sb.AppendLine("- **Detail**: " + SanitizeText(r.FuseReason));
            foreach (GateResult g in r.Gates)
            {
                string mark = g.Passed ? "PASS" : (g.NeedsElevation ? "ELEV_REQ" : "FAIL");
                sb.AppendLine("- Gate " + g.GateNumber + " (" + g.Name + "): **" + mark + "** — " + SanitizeText(g.Detail));
            }
            sb.AppendLine();

            if (r.Envelope != null)
            {
                sb.AppendLine("## 5. Local 4x4 VBIOS Tx Level Table (Rate 0x" + r.Envelope.LinkRateCode.ToString("X") + ", padlink=" + r.Envelope.PadlinkIndex + ")");
                sb.AppendLine("- **Baseline Purity**: " + (r.Envelope.IsCleanFactoryBaseline ? "Clean" : ("NON-CLEAN (suspicious slots: " + string.Join(", ", r.Envelope.SuspiciousSlots.ToArray()) + ")")));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "- **Safe Envelope**: DC=[{0}..{1}], PE=[0..{2}], TxPu=[{3}..{4}], JointPeakMax (DC+PE/2)={5:F1}",
                    r.Envelope.MinFactoryDc, r.Envelope.MaxFactoryDc, r.Envelope.MaxFactoryPe,
                    r.Envelope.MinFactoryTxPu, r.Envelope.MaxFactoryTxPu, r.Envelope.MaxFactoryPeak));
                sb.AppendLine();
                sb.AppendLine("| VS \\ PE | PE=0 | PE=1 | PE=2 | PE=3 |");
                sb.AppendLine("| :---: | :---: | :---: | :---: | :---: |");
                for (int vs = 0; vs < 4; vs++)
                {
                    sb.Append("| VS=" + vs + " |");
                    for (int pe = 0; pe < 4; pe++)
                    {
                        if (vs + pe > 3)
                        {
                            sb.Append(" - |");
                        }
                        else
                        {
                            LevelEntry e = r.Envelope.LiveTable[vs * 4 + pe];
                            sb.Append(string.Format(CultureInfo.InvariantCulture, " DC={0} PE={1} Tx={2} |", e.driveCurrent, e.preEmphasis, e.txPu));
                        }
                    }
                    sb.AppendLine();
                }
                sb.AppendLine();
            }

            sb.AppendLine("*Generated by NV-DP-Link-Doctor (PII redacted: username, machine name, serials, and instance paths removed).*");
            return SanitizeText(sb.ToString());
        }

        private static string SanitizeText(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = input;
            string user = Environment.UserName;
            string machine = Environment.MachineName;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
                s = Regex.Replace(s, Regex.Escape(profile), "<USER_PROFILE>", RegexOptions.IgnoreCase);
            if (!string.IsNullOrEmpty(user) && user.Length >= 2)
                s = Regex.Replace(s, Regex.Escape(user), "<USER>", RegexOptions.IgnoreCase);
            if (!string.IsNullOrEmpty(machine) && machine.Length >= 2)
                s = Regex.Replace(s, Regex.Escape(machine), "<HOST>", RegexOptions.IgnoreCase);
            return s;
        }
    }
}
