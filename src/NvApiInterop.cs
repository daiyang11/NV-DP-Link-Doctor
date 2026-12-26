using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NvDpLinkDoctor
{
    internal sealed class NvDisplayBinding
    {
        public bool IsBound;
        public string GdiDeviceName = "";
        public IntPtr DisplayHandle = IntPtr.Zero;
        public IntPtr GpuHandle = IntPtr.Zero;
        public string GpuName = "";
        public uint DriverVersion;
        public string DriverBranch = "";
        public uint OutputId;
        public uint DisplayId;
        public string Error = "";
    }

    internal sealed class NvDpInfo
    {
        public bool Ok;
        public uint LinkRateCode;
        public uint Lanes;
        public uint ColorFormat;
        public uint Bpc;
        public int DynamicRange = -1;
        public int Colorimetry = -1;
    }

    internal sealed class NvApiInterop
    {
        private const uint NV_DP_AUX_REQUEST_VERSION = 0x00010028u;
        private const uint NV_DP_AUX_REQUEST_SIZE = 0x68u;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr QueryInterfaceDel(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitializeDel();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetDriverVerDel(out uint driverVer, StringBuilder branch);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int EnumDispDel(int idx, out IntPtr hDisp);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetDispNameDel(IntPtr hDisp, StringBuilder name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetOutIdDel(IntPtr hDisp, out uint outId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetGpusFromDispDel(IntPtr hDisp, [Out] IntPtr[] gpus, out uint count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetGpuFullNameDel(IntPtr hGpu, StringBuilder name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetDispIdFromGpuOutDel(IntPtr hGpu, uint outId, out uint displayId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetDpInfoDel(IntPtr hDisp, uint outId, [In, Out] uint[] info);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AuxCtrlDel(uint displayId, ref NvDpAuxRequest req, uint size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ColorCtrlDel(uint displayId, [In, Out] byte[] buf);

        [StructLayout(LayoutKind.Sequential)]
        private struct NvDpAuxRequest
        {
            public uint version;
            public uint display_id;
            public uint command;
            public uint address;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] data;
            public uint length_field;
            public uint result;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 0x40)]
            public byte[] reserved;
        }

        private readonly object _lock = new object();
        private bool _initialized;
        private GetDriverVerDel _getDriverVer;
        private EnumDispDel _enumDisp;
        private GetDispNameDel _getDispName;
        private GetOutIdDel _getOutId;
        private GetGpusFromDispDel _getGpusFromDisp;
        private GetGpuFullNameDel _getGpuFullName;
        private GetDispIdFromGpuOutDel _getDispIdFromGpuOut;
        private GetDpInfoDel _getDpInfo;
        private AuxCtrlDel _aux;
        private ColorCtrlDel _colorCtrl;
        private IntPtr _pAux = IntPtr.Zero;

        public bool IsAvailable { get { return _initialized; } }
        public IntPtr AuxFunctionPointer { get { return _pAux; } }
        public string LastError = "";

        public bool EnsureInit()
        {
            lock (_lock)
            {
                if (_initialized) return true;
                try
                {
                    IntPtr hNv = NativeDisplayApi.LoadLibraryA("nvapi64.dll");
                    if (hNv == IntPtr.Zero)
                    {
                        LastError = "nvapi64.dll not found";
                        return false;
                    }
                    IntPtr pQi = NativeDisplayApi.GetProcAddress(hNv, "nvapi_QueryInterface");
                    if (pQi == IntPtr.Zero)
                    {
                        LastError = "nvapi_QueryInterface export missing";
                        return false;
                    }

                    QueryInterfaceDel qi = (QueryInterfaceDel)Marshal.GetDelegateForFunctionPointer(pQi, typeof(QueryInterfaceDel));
                    IntPtr pInit = qi(0x0150E828u);
                    if (pInit == IntPtr.Zero)
                    {
                        LastError = "NvAPI_Initialize unavailable";
                        return false;
                    }
                    InitializeDel init = (InitializeDel)Marshal.GetDelegateForFunctionPointer(pInit, typeof(InitializeDel));
                    int rcInit = init();
                    if (rcInit != 0)
                    {
                        LastError = "NvAPI_Initialize failed (rc=" + rcInit + ")";
                        return false;
                    }

                    IntPtr pVer = qi(0x2926AAADu);
                    IntPtr pEnum = qi(0x9ABDD40Du);
                    IntPtr pName = qi(0x22A78B05u);
                    IntPtr pOut = qi(0xD995937Eu);
                    IntPtr pGpus = qi(0x34EF9506u);
                    IntPtr pGpuName = qi(0xCEEE8E9Fu);
                    IntPtr pDispId = qi(0x08F2BAB4u);
                    IntPtr pDp = qi(0xC64FF367u);
                    _pAux = qi(0x8EB56969u);
                    IntPtr pColor = qi(0x92F9D80Du);

                    if (pEnum == IntPtr.Zero || pName == IntPtr.Zero || pOut == IntPtr.Zero ||
                        pGpus == IntPtr.Zero || pDp == IntPtr.Zero || _pAux == IntPtr.Zero || pColor == IntPtr.Zero)
                    {
                        LastError = "One or more required NVAPI display entrypoints missing";
                        return false;
                    }

                    if (pVer != IntPtr.Zero) _getDriverVer = (GetDriverVerDel)Marshal.GetDelegateForFunctionPointer(pVer, typeof(GetDriverVerDel));
                    _enumDisp = (EnumDispDel)Marshal.GetDelegateForFunctionPointer(pEnum, typeof(EnumDispDel));
                    _getDispName = (GetDispNameDel)Marshal.GetDelegateForFunctionPointer(pName, typeof(GetDispNameDel));
                    _getOutId = (GetOutIdDel)Marshal.GetDelegateForFunctionPointer(pOut, typeof(GetOutIdDel));
                    _getGpusFromDisp = (GetGpusFromDispDel)Marshal.GetDelegateForFunctionPointer(pGpus, typeof(GetGpusFromDispDel));
                    if (pGpuName != IntPtr.Zero) _getGpuFullName = (GetGpuFullNameDel)Marshal.GetDelegateForFunctionPointer(pGpuName, typeof(GetGpuFullNameDel));
                    if (pDispId != IntPtr.Zero) _getDispIdFromGpuOut = (GetDispIdFromGpuOutDel)Marshal.GetDelegateForFunctionPointer(pDispId, typeof(GetDispIdFromGpuOutDel));
                    _getDpInfo = (GetDpInfoDel)Marshal.GetDelegateForFunctionPointer(pDp, typeof(GetDpInfoDel));
                    _aux = (AuxCtrlDel)Marshal.GetDelegateForFunctionPointer(_pAux, typeof(AuxCtrlDel));
                    _colorCtrl = (ColorCtrlDel)Marshal.GetDelegateForFunctionPointer(pColor, typeof(ColorCtrlDel));

                    _initialized = true;
                    LastError = "";
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    return false;
                }
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                _initialized = false;
            }
        }

        public NvDisplayBinding BindMonitor(string gdiDeviceName)
        {
            NvDisplayBinding b = new NvDisplayBinding();
            b.GdiDeviceName = gdiDeviceName ?? "";
            lock (_lock)
            {
                if (!EnsureInit())
                {
                    b.Error = LastError;
                    return b;
                }

                try
                {
                    if (_getDriverVer != null)
                    {
                        uint ver;
                        StringBuilder branch = new StringBuilder(64);
                        if (_getDriverVer(out ver, branch) == 0)
                        {
                            b.DriverVersion = ver;
                            b.DriverBranch = branch.ToString().Trim();
                        }
                    }

                    for (int idx = 0; idx < 16; idx++)
                    {
                        IntPtr hDisp;
                        int rcEnum = _enumDisp(idx, out hDisp);
                        if (rcEnum != 0) break;

                        StringBuilder sbName = new StringBuilder(64);
                        if (_getDispName(hDisp, sbName) != 0) continue;
                        string nvName = sbName.ToString().Trim();

                        if (!string.Equals(nvName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        b.DisplayHandle = hDisp;

                        uint outId;
                        if (_getOutId(hDisp, out outId) == 0)
                            b.OutputId = outId;

                        IntPtr[] gpus = new IntPtr[64];
                        uint gpuCount;
                        if (_getGpusFromDisp(hDisp, gpus, out gpuCount) == 0 && gpuCount > 0)
                        {
                            b.GpuHandle = gpus[0];
                            if (_getGpuFullName != null)
                            {
                                StringBuilder gpuName = new StringBuilder(64);
                                if (_getGpuFullName(b.GpuHandle, gpuName) == 0)
                                    b.GpuName = gpuName.ToString().Trim();
                            }
                        }

                        if (_getDispIdFromGpuOut != null && b.GpuHandle != IntPtr.Zero && b.OutputId != 0)
                        {
                            uint dispId;
                            if (_getDispIdFromGpuOut(b.GpuHandle, b.OutputId, out dispId) == 0)
                                b.DisplayId = dispId;
                        }

                        b.IsBound = (b.GpuHandle != IntPtr.Zero && b.OutputId != 0);
                        return b;
                    }

                    b.Error = "Display is not directly attached to an NVIDIA GPU handle.";
                }
                catch (Exception ex)
                {
                    b.Error = ex.Message;
                }
            }
            return b;
        }

        public NvDpInfo GetDisplayPortInfo(NvDisplayBinding binding)
        {
            NvDpInfo res = new NvDpInfo();
            if (binding == null || !binding.IsBound) return res;

            lock (_lock)
            {
                if (!EnsureInit()) return res;
                try
                {
                    uint[] info = new uint[11];
                    info[0] = 44u | (1u << 16);
                    if (_getDpInfo(binding.DisplayHandle, binding.OutputId, info) == 0)
                    {
                        res.LinkRateCode = info[4];
                        res.Lanes = info[5];
                        res.ColorFormat = info[6];
                        res.Bpc = info[9];
                        res.Ok = true;
                    }

                    if (binding.DisplayId != 0)
                    {
                        byte[] gbuf = new byte[24];
                        BitConverter.GetBytes((5u << 16) | 24u).CopyTo(gbuf, 0);
                        BitConverter.GetBytes((ushort)24).CopyTo(gbuf, 4);
                        gbuf[6] = 1; // Get
                        if (_colorCtrl(binding.DisplayId, gbuf) == 0)
                        {
                            res.Colorimetry = gbuf[9];
                            res.DynamicRange = gbuf[10];
                        }
                    }
                }
                catch { }
            }
            return res;
        }

        public int SetColorControl(uint displayId, byte fmt, byte col, byte rng, uint bpc)
        {
            if (displayId == 0) return -1;
            lock (_lock)
            {
                if (!EnsureInit()) return -1;
                byte[] buf = new byte[24];
                BitConverter.GetBytes((5u << 16) | 24u).CopyTo(buf, 0);
                BitConverter.GetBytes((ushort)24).CopyTo(buf, 4);
                buf[6] = 2; // Set
                buf[8] = fmt;
                buf[9] = col;
                buf[10] = rng;
                BitConverter.GetBytes(bpc).CopyTo(buf, 12);
                return _colorCtrl(displayId, buf);
            }
        }

        public int SetFullRgb8Bit(uint displayId)
        {
            int rc = SetColorControl(displayId, 0, 0, 0, 2u);
            if (rc != 0)
                rc = SetColorControl(displayId, 0, 2, 0, 2u);
            return rc;
        }

        public byte[] ReadDpcd(uint displayId, uint addr, int len, out int nvStatus, out uint auxResult)
        {
            nvStatus = -1;
            auxResult = 0xFFFFFFFFu;
            if (displayId == 0 || len <= 0 || len > 16) return null;

            lock (_lock)
            {
                if (!EnsureInit()) return null;
                NvDpAuxRequest req = new NvDpAuxRequest();
                req.version = NV_DP_AUX_REQUEST_VERSION;
                req.display_id = displayId;
                req.command = 1u; // Native AUX read
                req.address = addr;
                req.data = new byte[16];
                req.length_field = (uint)(len - 1);
                req.result = 0u;
                req.reserved = new byte[0x40];

                nvStatus = _aux(displayId, ref req, NV_DP_AUX_REQUEST_SIZE);
                auxResult = req.result;
                if (nvStatus != 0 || req.result != 0)
                    return null;

                byte[] res = new byte[len];
                Array.Copy(req.data, 0, res, 0, len);
                return res;
            }
        }

        public static uint LinkRateEnumToRmCode(uint dpInfoRate)
        {
            // NV_DP_LINK_RATE enum values in NVAPI vs RM link rate codes (in 100kHz / 0.27Gbps units)
            switch (dpInfoRate)
            {
                case 0x06u: return 0x0A2u; // 1.62 Gbps RBR
                case 0x0Au: return 0x10Eu; // 2.70 Gbps HBR
                case 0x14u: return 0x21Cu; // 5.40 Gbps HBR2
                case 0x1Eu: return 0x32Au; // 8.10 Gbps HBR3
                default: return 0x32Au;
            }
        }

        public static uint DpcdBwToRmCode(byte bw)
        {
            switch (bw)
            {
                case 0x06: return 0x0A2u; // RBR 1.62 Gbps
                case 0x0A: return 0x10Eu; // HBR 2.70 Gbps
                case 0x14: return 0x21Cu; // HBR2 5.40 Gbps
                case 0x1E: return 0x32Au; // HBR3 8.10 Gbps
                default: return 0u;
            }
        }

        public static string LinkRateName(byte bw)
        {
            switch (bw)
            {
                case 0x06: return "RBR (1.62 Gbps/lane)";
                case 0x0A: return "HBR (2.70 Gbps/lane)";
                case 0x14: return "HBR2 (5.40 Gbps/lane)";
                case 0x1E: return "HBR3 (8.10 Gbps/lane)";
                default: return "Unknown (0x" + bw.ToString("X2") + ")";
            }
        }

        public static double LinkRateGbpsPerLane(byte bw)
        {
            switch (bw)
            {
                case 0x06: return 1.62;
                case 0x0A: return 2.70;
                case 0x14: return 5.40;
                case 0x1E: return 8.10;
                default: return 0.0;
            }
        }
    }
}
