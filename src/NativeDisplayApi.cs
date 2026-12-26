using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvDpLinkDoctor
{
    internal enum GpuVendor
    {
        Other = 0,
        Nvidia = 1,
        Intel = 2,
        Amd = 3
    }

    internal sealed class MonitorInfo
    {
        public string GdiDeviceName = "";
        public string FriendlyName = "";
        public uint OutputTechnology;
        public string OutputTechnologyName = "";
        public bool IsExternalDp;
        public bool IsInternalPanel;
        public string AdapterDevicePath = "";
        public GpuVendor GpuVendor = GpuVendor.Other;
        public string GpuPnpInstanceId = "";
        public string GpuShortHardwareKey = "";
        public string MonitorDevicePath = "";
        public string MonitorHardwareId = "";
        public string MonitorRegistryEnumPath = "";
        public int Width;
        public int Height;
        public double RefreshRateExact;
        public int RefreshRateRounded;
        public ulong PixelClockHz;
        public uint HTotal;
        public uint VTotal;
        public bool HasEdidOverride;
        public bool IsPrimary;

        public string DisplayKey
        {
            get
            {
                string hw = string.IsNullOrEmpty(MonitorHardwareId) ? "UNK" : MonitorHardwareId;
                return GdiDeviceName + "|" + hw;
            }
        }

        public string SanitizedDisplayLabel()
        {
            string name = string.IsNullOrEmpty(FriendlyName) ? "Generic Display" : FriendlyName;
            return string.Format("{0} ({1}, {2}x{3} @ {4}Hz)", name, OutputTechnologyName, Width, Height, RefreshRateRounded);
        }

        public override string ToString()
        {
            string vendorTag = GpuVendor == GpuVendor.Nvidia ? "NVIDIA"
                             : (GpuVendor == GpuVendor.Intel ? "Intel"
                             : (GpuVendor == GpuVendor.Amd ? "AMD" : "GPU"));
            string name = string.IsNullOrEmpty(FriendlyName) ? GdiDeviceName : FriendlyName;
            return string.Format("{0} — {1} / {2} ({3}x{4}@{5}Hz)", name, vendorTag, OutputTechnologyName, Width, Height, RefreshRateRounded);
        }
    }

    internal static class NativeDisplayApi
    {
        [DllImport("user32.dll")]
        internal static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool GetModuleHandleExW(uint dwFlags, IntPtr lpModuleName, out IntPtr phModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        internal static extern IntPtr LoadLibraryA(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        internal static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
            ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME requestPacket);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettingsExA(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern int ChangeDisplaySettingsExA(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

        private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002u;
        private const uint DISPLAYCONFIG_MODE_INFO_TYPE_TARGET = 2u;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1u;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2u;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4u;

        // DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY constants
        public const uint OUTPUT_TECH_HD15 = 0u;
        public const uint OUTPUT_TECH_DVI = 4u;
        public const uint OUTPUT_TECH_HDMI = 5u;
        public const uint OUTPUT_TECH_LVDS = 6u;
        public const uint OUTPUT_TECH_DISPLAYPORT_EXTERNAL = 10u;
        public const uint OUTPUT_TECH_DISPLAYPORT_EMBEDDED = 11u;
        public const uint OUTPUT_TECH_INTERNAL = 0x80000000u;

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const uint CDS_UPDATEREGISTRY = 0x00000001u;
        private const uint CDS_TEST = 0x00000002u;
        private const int DM_BITSPERPEL = 0x00040000;
        private const int DM_PELSWIDTH = 0x00080000;
        private const int DM_PELSHEIGHT = 0x00100000;
        private const int DM_DISPLAYFREQUENCY = 0x00400000;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_RATIONAL
        {
            public uint Numerator;
            public uint Denominator;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint outputTechnology;
            public uint rotation;
            public uint scaling;
            public DISPLAYCONFIG_RATIONAL refreshRate;
            public uint scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_INFO
        {
            public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
            public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_2DREGION
        {
            public uint cx;
            public uint cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
        {
            public ulong pixelRate;
            public DISPLAYCONFIG_RATIONAL hSyncFreq;
            public DISPLAYCONFIG_RATIONAL vSyncFreq;
            public DISPLAYCONFIG_2DREGION activeSize;
            public DISPLAYCONFIG_2DREGION totalSize;
            public uint videoStandard;
            public uint scanLineOrdering;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_TARGET_MODE
        {
            public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
        }

        [StructLayout(LayoutKind.Explicit, Size = 48)]
        private struct DISPLAYCONFIG_MODE_INFO_UNION
        {
            [FieldOffset(0)]
            public DISPLAYCONFIG_TARGET_MODE targetMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_MODE_INFO
        {
            public uint infoType;
            public uint id;
            public LUID adapterId;
            public DISPLAYCONFIG_MODE_INFO_UNION modeInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
        {
            public uint type;
            public uint size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            public uint flags;
            public uint outputTechnology;
            public ushort edidManufactureId;
            public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string monitorDevicePath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_ADAPTER_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string adapterDevicePath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        public static bool IsRunningAsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal pr = new WindowsPrincipal(id);
                return pr.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static bool RestartElevated(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, arguments ?? "");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<MonitorInfo> EnumerateMonitors()
        {
            List<MonitorInfo> list = new List<MonitorInfo>();
            uint pathCount, modeCount;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != 0)
                return list;
            if (pathCount == 0) return list;

            DISPLAYCONFIG_PATH_INFO[] paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            DISPLAYCONFIG_MODE_INFO[] modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return list;

            for (int i = 0; i < pathCount; i++)
            {
                DISPLAYCONFIG_PATH_INFO p = paths[i];
                MonitorInfo mi = new MonitorInfo();

                DISPLAYCONFIG_SOURCE_DEVICE_NAME src = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                src.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                src.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                src.header.adapterId = p.sourceInfo.adapterId;
                src.header.id = p.sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(ref src) == 0)
                    mi.GdiDeviceName = src.viewGdiDeviceName ?? "";

                DISPLAYCONFIG_TARGET_DEVICE_NAME tgt = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                tgt.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                tgt.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_TARGET_DEVICE_NAME));
                tgt.header.adapterId = p.targetInfo.adapterId;
                tgt.header.id = p.targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref tgt) == 0)
                {
                    mi.FriendlyName = (tgt.monitorFriendlyDeviceName ?? "").Trim();
                    mi.MonitorDevicePath = tgt.monitorDevicePath ?? "";
                    mi.OutputTechnology = tgt.outputTechnology;
                }
                else
                {
                    mi.OutputTechnology = p.targetInfo.outputTechnology;
                }

                mi.OutputTechnologyName = GetOutputTechName(mi.OutputTechnology);
                mi.IsExternalDp = (mi.OutputTechnology == OUTPUT_TECH_DISPLAYPORT_EXTERNAL);
                mi.IsInternalPanel = (mi.OutputTechnology == OUTPUT_TECH_DISPLAYPORT_EMBEDDED ||
                                      mi.OutputTechnology == OUTPUT_TECH_LVDS ||
                                      mi.OutputTechnology == OUTPUT_TECH_INTERNAL);

                DISPLAYCONFIG_ADAPTER_NAME adp = new DISPLAYCONFIG_ADAPTER_NAME();
                adp.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME;
                adp.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_ADAPTER_NAME));
                adp.header.adapterId = p.targetInfo.adapterId;
                adp.header.id = 0;
                if (DisplayConfigGetDeviceInfo(ref adp) == 0)
                {
                    mi.AdapterDevicePath = adp.adapterDevicePath ?? "";
                    ParseAdapterInfo(mi);
                }

                ParseMonitorRegistryPath(mi);

                if (p.targetInfo.modeInfoIdx < modeCount)
                {
                    DISPLAYCONFIG_MODE_INFO m = modes[p.targetInfo.modeInfoIdx];
                    if (m.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                    {
                        DISPLAYCONFIG_VIDEO_SIGNAL_INFO sig = m.modeInfo.targetMode.targetVideoSignalInfo;
                        mi.PixelClockHz = sig.pixelRate;
                        mi.HTotal = sig.totalSize.cx;
                        mi.VTotal = sig.totalSize.cy;
                        if (sig.vSyncFreq.Denominator > 0)
                            mi.RefreshRateExact = (double)sig.vSyncFreq.Numerator / (double)sig.vSyncFreq.Denominator;
                    }
                }

                if (p.targetInfo.refreshRate.Denominator > 0 && mi.RefreshRateExact <= 0.1)
                    mi.RefreshRateExact = (double)p.targetInfo.refreshRate.Numerator / (double)p.targetInfo.refreshRate.Denominator;

                if (!string.IsNullOrEmpty(mi.GdiDeviceName))
                {
                    DEVMODE dm = new DEVMODE();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                    if (EnumDisplaySettingsExA(mi.GdiDeviceName, ENUM_CURRENT_SETTINGS, ref dm, 0))
                    {
                        mi.Width = dm.dmPelsWidth;
                        mi.Height = dm.dmPelsHeight;
                        mi.RefreshRateRounded = dm.dmDisplayFrequency;
                        mi.IsPrimary = (dm.dmPositionX == 0 && dm.dmPositionY == 0);
                    }
                }
                if (mi.RefreshRateRounded <= 0 && mi.RefreshRateExact > 0)
                    mi.RefreshRateRounded = (int)Math.Round(mi.RefreshRateExact);

                if (!string.IsNullOrEmpty(mi.MonitorRegistryEnumPath))
                {
                    try
                    {
                        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(mi.MonitorRegistryEnumPath + @"\EDID_OVERRIDE", false))
                        {
                            mi.HasEdidOverride = (k != null);
                        }
                    }
                    catch { }
                }

                list.Add(mi);
            }

            // Sort external DP NVIDIA displays first for user convenience
            list.Sort(delegate (MonitorInfo a, MonitorInfo b)
            {
                int sa = (a.GpuVendor == GpuVendor.Nvidia && a.IsExternalDp) ? 0 : (a.IsExternalDp ? 1 : 2);
                int sb = (b.GpuVendor == GpuVendor.Nvidia && b.IsExternalDp) ? 0 : (b.IsExternalDp ? 1 : 2);
                if (sa != sb) return sa.CompareTo(sb);
                return string.Compare(a.GdiDeviceName, b.GdiDeviceName, StringComparison.OrdinalIgnoreCase);
            });

            return list;
        }

        private static void ParseAdapterInfo(MonitorInfo mi)
        {
            string path = mi.AdapterDevicePath;
            if (string.IsNullOrEmpty(path)) return;

            if (path.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0)
                mi.GpuVendor = GpuVendor.Nvidia;
            else if (path.IndexOf("VEN_8086", StringComparison.OrdinalIgnoreCase) >= 0)
                mi.GpuVendor = GpuVendor.Intel;
            else if (path.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) >= 0)
                mi.GpuVendor = GpuVendor.Amd;
            else
                mi.GpuVendor = GpuVendor.Other;

            // Example: \\?\PCI#VEN_xxxx&DEV_xxxx&SUBSYS_xxxxxxxx&REV_xx#4&xxxxxxxx&0&0008#{guid}
            string cleaned = path;
            if (cleaned.StartsWith(@"\\?\", StringComparison.Ordinal))
                cleaned = cleaned.Substring(4);
            int guidIdx = cleaned.IndexOf("#{", StringComparison.Ordinal);
            if (guidIdx > 0) cleaned = cleaned.Substring(0, guidIdx);
            mi.GpuPnpInstanceId = cleaned.Replace('#', '\\').ToUpperInvariant();

            Match m = Regex.Match(cleaned, @"(VEN_[0-9A-Fa-f]{4}&DEV_[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase);
            mi.GpuShortHardwareKey = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "GPU_UNKNOWN";
        }

        private static void ParseMonitorRegistryPath(MonitorInfo mi)
        {
            if (string.IsNullOrEmpty(mi.MonitorDevicePath)) return;
            // Example: \\?\DISPLAY#XXX0000#5&xxxxxxxx&0&UID4352#{e6f07b5f-...}
            string s = mi.MonitorDevicePath;
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
                s = s.Substring(4);
            int guidIdx = s.IndexOf("#{", StringComparison.Ordinal);
            if (guidIdx > 0) s = s.Substring(0, guidIdx);
            string[] parts = s.Split('#');
            if (parts.Length >= 3 && string.Equals(parts[0], "DISPLAY", StringComparison.OrdinalIgnoreCase))
            {
                mi.MonitorHardwareId = parts[1].ToUpperInvariant();
                mi.MonitorRegistryEnumPath = @"SYSTEM\CurrentControlSet\Enum\DISPLAY\" + parts[1] + "\\" + parts[2] + @"\Device Parameters";
            }
        }

        public static string GetOutputTechName(uint tech)
        {
            switch (tech)
            {
                case OUTPUT_TECH_HD15: return "VGA";
                case OUTPUT_TECH_DVI: return "DVI";
                case OUTPUT_TECH_HDMI: return "HDMI";
                case OUTPUT_TECH_LVDS: return "LVDS (Internal)";
                case OUTPUT_TECH_DISPLAYPORT_EXTERNAL: return "DisplayPort (External/USB-C)";
                case OUTPUT_TECH_DISPLAYPORT_EMBEDDED: return "eDP (Internal)";
                case OUTPUT_TECH_INTERNAL: return "Internal Panel";
                default: return "Other (" + tech + ")";
            }
        }

        public static List<int> ListAvailableRefreshRates(string gdiDeviceName, int width, int height)
        {
            List<int> rates = new List<int>();
            if (string.IsNullOrEmpty(gdiDeviceName)) return rates;
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            int idx = 0;
            while (EnumDisplaySettingsExA(gdiDeviceName, idx++, ref dm, 0))
            {
                if (dm.dmPelsWidth == width && dm.dmPelsHeight == height && dm.dmBitsPerPel == 32 && dm.dmDisplayFrequency > 0)
                {
                    if (!rates.Contains(dm.dmDisplayFrequency))
                        rates.Add(dm.dmDisplayFrequency);
                }
            }
            rates.Sort();
            return rates;
        }

        public static bool SetDisplayMode(string gdiDeviceName, int width, int height, int hz, bool persist)
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettingsExA(gdiDeviceName, ENUM_CURRENT_SETTINGS, ref dm, 0))
                return false;
            dm.dmPelsWidth = width;
            dm.dmPelsHeight = height;
            dm.dmBitsPerPel = 32;
            dm.dmDisplayFrequency = hz;
            dm.dmFields = DM_BITSPERPEL | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
            uint flags = persist ? CDS_UPDATEREGISTRY : 0u;
            int rc = ChangeDisplaySettingsExA(gdiDeviceName, ref dm, IntPtr.Zero, flags, IntPtr.Zero);
            return rc == 0;
        }

        public static bool TestDisplayMode(string gdiDeviceName, int width, int height, int hz)
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettingsExA(gdiDeviceName, ENUM_CURRENT_SETTINGS, ref dm, 0))
                return false;
            dm.dmPelsWidth = width;
            dm.dmPelsHeight = height;
            dm.dmBitsPerPel = 32;
            dm.dmDisplayFrequency = hz;
            dm.dmFields = DM_BITSPERPEL | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY;
            return ChangeDisplaySettingsExA(gdiDeviceName, ref dm, IntPtr.Zero, CDS_TEST, IntPtr.Zero) == 0;
        }

        public static byte[] ReadRawRegistryEdid(string monitorRegistryEnumPath)
        {
            if (string.IsNullOrEmpty(monitorRegistryEnumPath)) return null;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(monitorRegistryEnumPath, false))
                {
                    if (k == null) return null;
                    object val = k.GetValue("EDID");
                    return val as byte[];
                }
            }
            catch
            {
                return null;
            }
        }

        public static byte[] ReadOverrideRegistryEdid(string monitorRegistryEnumPath)
        {
            if (string.IsNullOrEmpty(monitorRegistryEnumPath)) return null;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(monitorRegistryEnumPath + @"\EDID_OVERRIDE", false))
                {
                    if (k == null) return null;
                    List<byte> all = new List<byte>();
                    for (int i = 0; i < 8; i++)
                    {
                        byte[] block = k.GetValue(i.ToString()) as byte[];
                        if (block == null || block.Length != 128) break;
                        all.AddRange(block);
                    }
                    return all.Count > 0 ? all.ToArray() : null;
                }
            }
            catch
            {
                return null;
            }
        }

        public static List<string> FindNvidiaAdapterClassRegistryPaths(string gpuPnpInstanceId)
        {
            List<string> results = new List<string>();
            const string classRoot = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            try
            {
                using (RegistryKey root = Registry.LocalMachine.OpenSubKey(classRoot, false))
                {
                    if (root == null) return results;
                    string devPrefix = "";
                    if (!string.IsNullOrEmpty(gpuPnpInstanceId))
                    {
                        Match m = Regex.Match(gpuPnpInstanceId, @"(VEN_10DE&DEV_[0-9A-F]{4})", RegexOptions.IgnoreCase);
                        if (m.Success) devPrefix = m.Groups[1].Value;
                    }
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                        string fullPath = classRoot + "\\" + sub;
                        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(fullPath, false))
                        {
                            if (k == null) continue;
                            string matchId = k.GetValue("MatchingDeviceId") as string ?? "";
                            string provider = k.GetValue("ProviderName") as string ?? "";
                            bool isNv = matchId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        provider.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!isNv) continue;
                            if (!string.IsNullOrEmpty(devPrefix) && matchId.IndexOf(devPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                results.Insert(0, fullPath);
                            }
                            else if (string.IsNullOrEmpty(devPrefix))
                            {
                                results.Add(fullPath);
                            }
                        }
                    }
                }
            }
            catch { }
            return results;
        }
    }
}
