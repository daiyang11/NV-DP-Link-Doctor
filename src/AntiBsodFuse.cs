using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace NvDpLinkDoctor
{
    internal enum FuseState
    {
        NotApplicable = 0,
        ElevationRequired = 1,
        FuseTripped = 2,
        ArmedReadOnly = 3,
        Armed = 4
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LevelEntry
    {
        public uint preEmphasis;
        public uint driveCurrent;
        public uint preShoot;
        public uint txPu;

        public bool EqualsEntry(LevelEntry other)
        {
            return preEmphasis == other.preEmphasis &&
                   driveCurrent == other.driveCurrent &&
                   preShoot == other.preShoot &&
                   txPu == other.txPu;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LevelTableParams
    {
        public uint subDeviceInstance;
        public uint displayId;
        public uint padlinkIndex;
        public uint linkRate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public LevelEntry[] dpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Pc2TableParams
    {
        public uint subDeviceInstance;
        public uint displayId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public LevelEntry[] dpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LaneDataParams
    {
        public uint subDeviceInstance;
        public uint displayId;
        public uint numLanes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public uint[] data;
    }

    internal sealed class GateResult
    {
        public int GateNumber;
        public string Name = "";
        public bool Passed;
        public bool NeedsElevation;
        public string Detail = "";
    }

    internal sealed class SafeEnvelope
    {
        public uint MinFactoryDc;
        public uint MaxFactoryDc;
        public uint MinFactoryPe;
        public uint MaxFactoryPe;
        public uint MinFactoryTxPu;
        public uint MaxFactoryTxPu;
        // Exact integer representation of max(2 * DC + PE) over clean valid factory entries.
        // Joint constraint: 2 * DC + PE <= MaxFactoryPeak2x  (equiv. DC + PE / 2.0 <= MaxFactoryPeak)
        public uint MaxFactoryPeak2x;
        public bool IsCleanFactoryBaseline = true;
        public List<string> SuspiciousSlots = new List<string>();
        public uint PadlinkIndex;
        public uint LinkRateCode;
        public LevelEntry[] LiveTable = new LevelEntry[16];
        public bool Pc2Supported;

        public double MaxFactoryPeak { get { return MaxFactoryPeak2x / 2.0; } }

        public bool IsWithinEnvelope(uint dc, uint pe, uint txpu)
        {
            if (dc < MinFactoryDc || dc > MaxFactoryDc) return false;
            if (pe > MaxFactoryPe) return false;
            if (txpu < MinFactoryTxPu || txpu > MaxFactoryTxPu) return false;
            if ((2u * dc + pe) > MaxFactoryPeak2x) return false;
            return true;
        }
    }

    internal sealed class AntiBsodFuse
    {
        public const uint RM_CLASS_DISP_COMMON = 0x73u;
        public const uint CMD_SYS_GET_SUPPORTED = 0x00730107u;
        public const uint CMD_DP_SET_LANE_DATA = 0x00731346u;
        public const uint CMD_DP_SET_PC2 = 0x00731351u;
        public const uint CMD_DP_GET_PC2 = 0x00731352u;
        public const uint CMD_DP_SET_LEVEL_TABLE = 0x00731387u;
        public const uint CMD_DP_GET_LEVEL_TABLE = 0x00731388u;

        // VESA DP 1.4 valid (VS, PE) combinations where VS + PE <= 3 (index = VS*4 + PE)
        public static readonly int[] ValidSlotIndices = new int[] { 0, 1, 2, 3, 4, 5, 6, 8, 9, 12 };
        // Clean anchor slots excluding common external boost targets [2][1](9), [2][0](8), [1][2](6)
        private static readonly int[] CleanAnchorIndices = new int[] { 0, 1, 2, 3, 4, 5, 12 };

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int RmCtrlDel(IntPtr hGpu, uint cls, uint cmd, IntPtr pParams, uint size);

        private readonly object _lock = new object();
        private RmCtrlDel _rmCtrl;
        private IntPtr _hGpu = IntPtr.Zero;
        private uint _outputId;
        private bool _sessionTripped;
        private string _tripReason = "";

        public FuseState State { get; private set; }
        public string StatusReason { get; private set; }
        public List<GateResult> Gates { get; private set; }
        public SafeEnvelope Envelope { get; private set; }
        public bool SessionTripped { get { return _sessionTripped; } }

        public AntiBsodFuse()
        {
            State = FuseState.NotApplicable;
            StatusReason = "";
            Gates = new List<GateResult>();
        }

        public static string SlotLabel(int idx)
        {
            int vs = idx / 4;
            int pe = idx % 4;
            return "[" + vs + "][" + pe + "]";
        }

        public bool CanWrite
        {
            get { return !_sessionTripped && State == FuseState.Armed && _rmCtrl != null && Envelope != null; }
        }

        public void TripSessionFuse(string reason)
        {
            lock (_lock)
            {
                _sessionTripped = true;
                _tripReason = reason ?? "Unexpected RM error";
                State = FuseState.FuseTripped;
                StatusReason = _tripReason;
            }
        }

        public FuseState ArmAndValidate(MonitorInfo monitor, NvApiInterop nvApi, NvDisplayBinding binding, uint linkRateCode, bool isAdmin)
        {
            lock (_lock)
            {
                Gates = new List<GateResult>();
                Envelope = null;
                _rmCtrl = null;
                _hGpu = IntPtr.Zero;
                _outputId = 0;

                if (_sessionTripped)
                {
                    State = FuseState.FuseTripped;
                    StatusReason = _tripReason;
                    return State;
                }

                // Gate 1: Direct NVIDIA GPU + External DP topology
                GateResult g1 = new GateResult { GateNumber = 1, Name = "Topology & Vendor" };
                if (monitor == null || monitor.GpuVendor != GpuVendor.Nvidia || !monitor.IsExternalDp)
                {
                    g1.Passed = false;
                    g1.Detail = "Monitor is not an external DisplayPort driven directly by NVIDIA GPU.";
                    Gates.Add(g1);
                    State = FuseState.NotApplicable;
                    StatusReason = g1.Detail;
                    return State;
                }
                if (nvApi == null || !nvApi.EnsureInit() || binding == null || !binding.IsBound || binding.OutputId == 0)
                {
                    g1.Passed = false;
                    g1.Detail = binding != null && !string.IsNullOrEmpty(binding.Error) ? binding.Error : "NVAPI binding failed.";
                    Gates.Add(g1);
                    State = FuseState.NotApplicable;
                    StatusReason = g1.Detail;
                    return State;
                }
                g1.Passed = true;
                g1.Detail = string.Format(CultureInfo.InvariantCulture, "NVIDIA external DP bound (outputId=0x{0:X}, displayId=0x{1:X})", binding.OutputId, binding.DisplayId);
                Gates.Add(g1);

                // Gate 2: Safe PE header parsing & dynamic RmCtrl discovery
                GateResult g2 = new GateResult { GateNumber = 2, Name = "PE & RmCtrl Signature" };
                string g2Err;
                List<IntPtr> candidates = FindRmCtrlCandidates(nvApi.AuxFunctionPointer, out g2Err);
                if (candidates.Count == 0)
                {
                    g2.Passed = false;
                    g2.Detail = g2Err;
                    Gates.Add(g2);
                    State = FuseState.FuseTripped;
                    StatusReason = g2Err;
                    return State;
                }
                g2.Passed = true;
                g2.Detail = "Located " + candidates.Count + " bounded .text candidate(s) via 0x00731341 signature.";
                Gates.Add(g2);

                // Gate 3: Read-only handshake 0x00730107 SYSTEM_GET_SUPPORTED & outputId mask consistency
                GateResult g3 = new GateResult { GateNumber = 3, Name = "RM Handshake (0x00730107)" };
                IntPtr verifiedPtr = IntPtr.Zero;
                uint verifiedMask = 0;
                int lastRc = -1;
                foreach (IntPtr ptr in candidates)
                {
                    try
                    {
                        RmCtrlDel fn = (RmCtrlDel)Marshal.GetDelegateForFunctionPointer(ptr, typeof(RmCtrlDel));
                        uint[] sup = new uint[3];
                        GCHandle gh = GCHandle.Alloc(sup, GCHandleType.Pinned);
                        int rc;
                        try
                        {
                            rc = fn(binding.GpuHandle, RM_CLASS_DISP_COMMON, CMD_SYS_GET_SUPPORTED, gh.AddrOfPinnedObject(), 12u);
                        }
                        finally
                        {
                            gh.Free();
                        }
                        lastRc = rc;
                        // NV0073_CTRL_SYSTEM_GET_SUPPORTED_PARAMS: [0]=subDeviceInstance, [1]=displayMask, [2]=displayMaskDDC
                        if (rc == 0 && sup[1] != 0 && (sup[1] & binding.OutputId) != 0)
                        {
                            verifiedPtr = ptr;
                            verifiedMask = sup[1];
                            _rmCtrl = fn;
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        g3.Detail = "Exception probing candidate: " + ex.Message;
                    }
                }
                if (verifiedPtr == IntPtr.Zero)
                {
                    g3.Passed = false;
                    if (!isAdmin)
                    {
                        g3.NeedsElevation = true;
                        g3.Detail = "Standard user cannot complete 0x00730107 handshake (last rc=" + lastRc + "). Elevation required (fuse NOT tripped).";
                        Gates.Add(g3);
                        State = FuseState.ElevationRequired;
                        StatusReason = g3.Detail;
                        return State;
                    }
                    g3.Detail = "0x00730107 handshake failed or outputId mismatch (last rc=" + lastRc + ").";
                    Gates.Add(g3);
                    State = FuseState.FuseTripped;
                    StatusReason = g3.Detail;
                    return State;
                }
                _hGpu = binding.GpuHandle;
                _outputId = binding.OutputId;
                g3.Passed = true;
                g3.Detail = string.Format(CultureInfo.InvariantCulture, "Handshake OK (displayMaskAll=0x{0:X}, contains outputId=0x{1:X}).", verifiedMask, _outputId);
                Gates.Add(g3);

                // Gate 4: Struct sizes, padlinkIndex probing, 4x4 VBIOS hardware sanity & joint peak envelope
                GateResult g4 = new GateResult { GateNumber = 4, Name = "Struct & 4x4 VBIOS Sanity" };
                int szLevel = Marshal.SizeOf(typeof(LevelTableParams));
                int szPc2 = Marshal.SizeOf(typeof(Pc2TableParams));
                int szLane = Marshal.SizeOf(typeof(LaneDataParams));
                if (szLevel != 272 || szPc2 != 1032 || szLane != 44)
                {
                    g4.Passed = false;
                    g4.Detail = string.Format(CultureInfo.InvariantCulture, "Struct size mismatch (Level={0}, Pc2={1}, Lane={2}).", szLevel, szPc2, szLane);
                    Gates.Add(g4);
                    State = FuseState.FuseTripped;
                    StatusReason = g4.Detail;
                    return State;
                }

                uint targetRate = linkRateCode != 0 ? linkRateCode : 0x32Au;
                uint chosenPadlink = 0;
                LevelTableParams table = new LevelTableParams();
                bool ambiguousPadlink;
                int probeRc;
                bool foundTable = ProbePadlinkTable(targetRate, out chosenPadlink, out table, out ambiguousPadlink, out probeRc);
                if (!foundTable)
                {
                    g4.Passed = false;
                    if (!isAdmin && !ambiguousPadlink)
                    {
                        g4.NeedsElevation = true;
                        g4.Detail = "Standard user could not read 0x00731388 (rc=" + probeRc + "). Elevation required (fuse NOT tripped).";
                        Gates.Add(g4);
                        State = FuseState.ElevationRequired;
                        StatusReason = g4.Detail;
                        return State;
                    }
                    g4.Detail = ambiguousPadlink
                        ? "Ambiguous padlinkIndex: multiple indices returned distinct tables without index 0 match."
                        : "0x00731388 read failed across padlinkIndex 0..7 (last rc=" + probeRc + ").";
                    Gates.Add(g4);
                    State = FuseState.FuseTripped;
                    StatusReason = g4.Detail;
                    return State;
                }

                SafeEnvelope env;
                string sanityErr;
                if (!ValidateAndBuildEnvelope(table.dpData, chosenPadlink, targetRate, out env, out sanityErr))
                {
                    g4.Passed = false;
                    g4.Detail = sanityErr;
                    Gates.Add(g4);
                    State = FuseState.FuseTripped;
                    StatusReason = sanityErr;
                    return State;
                }

                g4.Passed = true;
                g4.Detail = string.Format(CultureInfo.InvariantCulture,
                    "padlink={0}, rate=0x{1:X}, DC=[{2}..{3}], PE=[0..{4}], TxPu=[{5}..{6}], MaxPeak={7:F1}{8}",
                    env.PadlinkIndex, env.LinkRateCode, env.MinFactoryDc, env.MaxFactoryDc,
                    env.MaxFactoryPe, env.MinFactoryTxPu, env.MaxFactoryTxPu, env.MaxFactoryPeak,
                    env.IsCleanFactoryBaseline ? " (clean baseline)" : " (NON-CLEAN: " + string.Join(",", env.SuspiciousSlots.ToArray()) + ")");
                Gates.Add(g4);

                // Snapshot persistence with anti-pollution rule
                SaveVbiosSnapshot(monitor, binding, env);

                // Gate 5: Read-only PC2 table check (0x00731352)
                GateResult g5 = new GateResult { GateNumber = 5, Name = "PC2 Read-Check (0x00731352)" };
                Pc2TableParams pc2 = new Pc2TableParams();
                pc2.subDeviceInstance = 0;
                pc2.displayId = _outputId;
                pc2.dpData = new LevelEntry[64];
                int rcPc2 = CallRmStructInternal(CMD_DP_GET_PC2, ref pc2);
                if (rcPc2 == 0 && ValidatePc2Bounds(pc2.dpData))
                {
                    env.Pc2Supported = true;
                    g5.Passed = true;
                    g5.Detail = "PC2 extension table readable and within DAC bounds.";
                }
                else
                {
                    env.Pc2Supported = false;
                    g5.Passed = true; // Non-fatal: PC2 writes will simply be skipped
                    g5.Detail = "PC2 not supported or skipped (rc=" + rcPc2 + "); PC2 writes disabled.";
                }
                Gates.Add(g5);

                // Gate 6: Armed state
                GateResult g6 = new GateResult { GateNumber = 6, Name = "Runtime Fuse & Rollback" };
                g6.Passed = true;
                g6.Detail = isAdmin ? "Armed with joint peak cap and 10s rollback guard." : "Read-only preview ready (elevate to arm writes).";
                Gates.Add(g6);

                Envelope = env;
                State = isAdmin ? FuseState.Armed : FuseState.ArmedReadOnly;
                StatusReason = g6.Detail;
                return State;
            }
        }

        private List<IntPtr> FindRmCtrlCandidates(IntPtr pAux, out string error)
        {
            error = "";
            List<IntPtr> results = new List<IntPtr>();
            try
            {
                IntPtr hMod;
                if (!NativeDisplayApi.GetModuleHandleExW(6u, pAux, out hMod) || hMod == IntPtr.Zero)
                {
                    error = "Failed to locate backing module for NvAPI_Disp_DpAuxChannelControl.";
                    return results;
                }

                // Validate DOS header "MZ"
                ushort mz = (ushort)Marshal.ReadInt16(hMod, 0);
                if (mz != 0x5A4Du)
                {
                    error = "Invalid DOS header signature.";
                    return results;
                }

                int eLfanew = Marshal.ReadInt32(hMod, 0x3C);
                if (eLfanew < 0x40 || eLfanew > 0x1000)
                {
                    error = "Out-of-range PE header offset.";
                    return results;
                }

                // Validate PE signature "PE\0\0"
                uint peSig = (uint)Marshal.ReadInt32(hMod, eLfanew);
                if (peSig != 0x00004550u)
                {
                    error = "Invalid PE header signature.";
                    return results;
                }

                ushort numSections = (ushort)Marshal.ReadInt16(hMod, eLfanew + 6);
                ushort optSize = (ushort)Marshal.ReadInt16(hMod, eLfanew + 20);
                int optOff = eLfanew + 24;
                ushort magic = (ushort)Marshal.ReadInt16(hMod, optOff);
                if (magic != 0x020Bu) // PE32+ (64-bit)
                {
                    error = "Module is not 64-bit PE32+.";
                    return results;
                }

                uint sizeOfImage = (uint)Marshal.ReadInt32(hMod, optOff + 56);
                int secOff = optOff + optSize;

                int textRva = -1;
                int textSize = -1;
                for (int s = 0; s < numSections; s++)
                {
                    int entry = secOff + s * 40;
                    byte[] nameBytes = new byte[8];
                    Marshal.Copy(IntPtr.Add(hMod, entry), nameBytes, 0, 8);
                    string secName = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0');
                    uint virtSize = (uint)Marshal.ReadInt32(hMod, entry + 8);
                    uint virtAddr = (uint)Marshal.ReadInt32(hMod, entry + 12);
                    if (string.Equals(secName, ".text", StringComparison.Ordinal))
                    {
                        if (virtAddr + virtSize <= sizeOfImage && virtSize > 64)
                        {
                            textRva = (int)virtAddr;
                            textSize = (int)virtSize;
                        }
                        break;
                    }
                }

                if (textRva < 0 || textSize <= 0)
                {
                    error = "Could not locate bounded .text section in NVAPI implementation module.";
                    return results;
                }

                byte[] blob = new byte[textSize];
                Marshal.Copy(IntPtr.Add(hMod, textRva), blob, 0, textSize);

                long textStart = textRva;
                long textEnd = (long)textRva + textSize;
                for (int i = 0; i <= blob.Length - 24; i++)
                {
                    // Signature for command 0x00731341 (little-endian)
                    if (blob[i] == 0x41 && blob[i + 1] == 0x13 && blob[i + 2] == 0x73 && blob[i + 3] == 0x00)
                    {
                        for (int j = 0; j < 24 && i + j + 5 <= blob.Length; j++)
                        {
                            if (blob[i + j] == 0xE8)
                            {
                                int rel = BitConverter.ToInt32(blob, i + j + 1);
                                long targetRva = (long)textRva + i + j + 5 + rel;
                                if (targetRva >= textStart && targetRva < textEnd)
                                {
                                    IntPtr ptr = new IntPtr(hMod.ToInt64() + targetRva);
                                    if (!results.Contains(ptr))
                                        results.Add(ptr);
                                    break;
                                }
                            }
                        }
                    }
                }

                if (results.Count == 0)
                    error = "No valid RmCtrl jump target found near 0x00731341 inside .text.";
                return results;
            }
            catch (Exception ex)
            {
                error = "PE parsing error: " + ex.Message;
                return results;
            }
        }

        private bool ProbePadlinkTable(uint linkRateCode, out uint chosenPadlink, out LevelTableParams chosenTable, out bool ambiguous, out int lastRc)
        {
            chosenPadlink = 0;
            chosenTable = new LevelTableParams();
            ambiguous = false;
            lastRc = -1;

            List<uint> validIndices = new List<uint>();
            List<LevelTableParams> validTables = new List<LevelTableParams>();

            for (uint pad = 0; pad < 8; pad++)
            {
                LevelTableParams p = new LevelTableParams();
                p.subDeviceInstance = 0;
                p.displayId = _outputId;
                p.padlinkIndex = pad;
                p.linkRate = linkRateCode;
                p.dpData = new LevelEntry[16];
                int rc = CallRmStructInternal(CMD_DP_GET_LEVEL_TABLE, ref p);
                lastRc = rc;
                if (rc == 0 && p.dpData != null && HasAnyNonZero(p.dpData))
                {
                    validIndices.Add(pad);
                    validTables.Add(p);
                }
            }

            if (validIndices.Count == 0) return false;

            // Prefer index 0 if valid
            if (validIndices[0] == 0)
            {
                chosenPadlink = 0;
                chosenTable = validTables[0];
                return true;
            }

            if (validIndices.Count == 1)
            {
                chosenPadlink = validIndices[0];
                chosenTable = validTables[0];
                return true;
            }

            // Multiple non-zero padlink indices succeeded: verify they agree or treat as ambiguous
            bool allSame = true;
            for (int i = 1; i < validTables.Count; i++)
            {
                for (int k = 0; k < 16; k++)
                {
                    if (!validTables[i].dpData[k].EqualsEntry(validTables[0].dpData[k]))
                    {
                        allSame = false;
                        break;
                    }
                }
                if (!allSame) break;
            }
            if (allSame)
            {
                chosenPadlink = validIndices[0];
                chosenTable = validTables[0];
                return true;
            }

            ambiguous = true;
            return false;
        }

        private static bool HasAnyNonZero(LevelEntry[] data)
        {
            for (int i = 0; i < ValidSlotIndices.Length; i++)
            {
                LevelEntry e = data[ValidSlotIndices[i]];
                if (e.driveCurrent != 0 || e.preEmphasis != 0)
                    return true;
            }
            return false;
        }

        private static bool ValidateAndBuildEnvelope(LevelEntry[] data, uint padlink, uint linkRateCode, out SafeEnvelope env, out string error)
        {
            env = null;
            error = "";
            if (data == null || data.Length != 16)
            {
                error = "Invalid 4x4 table length.";
                return false;
            }

            // 1. DAC bounds check across all 10 valid VESA DP slots
            bool allIdentical = true;
            LevelEntry first = data[ValidSlotIndices[0]];
            for (int i = 0; i < ValidSlotIndices.Length; i++)
            {
                int idx = ValidSlotIndices[i];
                LevelEntry e = data[idx];
                if (e.driveCurrent < 1 || e.driveCurrent > 127 ||
                    e.preEmphasis > 127 ||
                    e.preShoot > 63 ||
                    e.txPu > 15)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "DAC out-of-range at {0}: DC={1}, PE={2}, PS={3}, TxPu={4}.",
                        SlotLabel(idx), e.driveCurrent, e.preEmphasis, e.preShoot, e.txPu);
                    return false;
                }
                if (!e.EqualsEntry(first))
                    allIdentical = false;
            }

            if (allIdentical)
            {
                error = "All 10 VESA DP entries are identical (likely corrupted read or struct mismatch).";
                return false;
            }

            // 2. Physical anchor monotonicity checks (avoid common boost targets [2][1], [2][0], [1][2])
            LevelEntry e00 = data[0];
            LevelEntry e01 = data[1];
            LevelEntry e02 = data[2];
            LevelEntry e03 = data[3];
            LevelEntry e10 = data[4];
            LevelEntry e30 = data[12];

            if (!(e00.driveCurrent < e30.driveCurrent &&
                  e00.driveCurrent <= e10.driveCurrent &&
                  e10.driveCurrent <= e30.driveCurrent))
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "DriveCurrent anchor monotonicity failed: [0][0]={0}, [1][0]={1}, [3][0]={2}.",
                    e00.driveCurrent, e10.driveCurrent, e30.driveCurrent);
                return false;
            }

            if (!(e00.preEmphasis < e02.preEmphasis &&
                  e00.preEmphasis <= e01.preEmphasis &&
                  e01.preEmphasis <= e02.preEmphasis &&
                  e02.preEmphasis <= e03.preEmphasis))
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "PreEmphasis anchor monotonicity failed: [0][0]={0}, [0][1]={1}, [0][2]={2}, [0][3]={3}.",
                    e00.preEmphasis, e01.preEmphasis, e02.preEmphasis, e03.preEmphasis);
                return false;
            }

            // 3. Detect non-clean baseline (externally patched common boost slots [2][1], [2][0], [1][2])
            List<string> suspicious = new List<string>();
            LevelEntry e11 = data[5];
            LevelEntry e12 = data[6];
            LevelEntry e20 = data[8];
            LevelEntry e21 = data[9];

            if (e21.preEmphasis <= e20.preEmphasis)
            {
                suspicious.Add("[2][1]");
                if (e20.driveCurrent >= e30.driveCurrent && e10.driveCurrent < e30.driveCurrent)
                    suspicious.Add("[2][0]");
            }
            if (e20.driveCurrent == e30.driveCurrent && e10.driveCurrent < e30.driveCurrent && !suspicious.Contains("[2][0]"))
            {
                suspicious.Add("[2][0]");
            }
            if (e12.preEmphasis <= e11.preEmphasis)
            {
                suspicious.Add("[1][2]");
            }
            if (e21.EqualsEntry(e20) && e20.EqualsEntry(e12))
            {
                if (!suspicious.Contains("[2][1]")) suspicious.Add("[2][1]");
                if (!suspicious.Contains("[2][0]")) suspicious.Add("[2][0]");
                if (!suspicious.Contains("[1][2]")) suspicious.Add("[1][2]");
            }

            env = new SafeEnvelope();
            env.PadlinkIndex = padlink;
            env.LinkRateCode = linkRateCode;
            env.IsCleanFactoryBaseline = (suspicious.Count == 0);
            env.SuspiciousSlots = suspicious;
            Array.Copy(data, env.LiveTable, 16);

            // Compute SafeEnvelope strictly over clean slots so external patches cannot inflate ceilings
            uint minDc = uint.MaxValue, maxDc = 0;
            uint minPe = uint.MaxValue, maxPe = 0;
            uint minTx = uint.MaxValue, maxTx = 0;
            uint maxPeak2x = 0;

            int[] envelopeSlots = env.IsCleanFactoryBaseline ? ValidSlotIndices : CleanAnchorIndices;
            for (int i = 0; i < envelopeSlots.Length; i++)
            {
                LevelEntry e = data[envelopeSlots[i]];
                if (e.driveCurrent < minDc) minDc = e.driveCurrent;
                if (e.driveCurrent > maxDc) maxDc = e.driveCurrent;
                if (e.preEmphasis < minPe) minPe = e.preEmphasis;
                if (e.preEmphasis > maxPe) maxPe = e.preEmphasis;
                if (e.txPu < minTx) minTx = e.txPu;
                if (e.txPu > maxTx) maxTx = e.txPu;
                uint peak2x = 2u * e.driveCurrent + e.preEmphasis;
                if (peak2x > maxPeak2x) maxPeak2x = peak2x;
            }

            env.MinFactoryDc = minDc;
            env.MaxFactoryDc = maxDc;
            env.MinFactoryPe = minPe;
            env.MaxFactoryPe = maxPe;
            env.MinFactoryTxPu = minTx;
            env.MaxFactoryTxPu = maxTx;
            env.MaxFactoryPeak2x = maxPeak2x;

            return true;
        }

        private static bool ValidatePc2Bounds(LevelEntry[] data)
        {
            if (data == null || data.Length < 16) return false;
            for (int i = 0; i < ValidSlotIndices.Length; i++)
            {
                LevelEntry e = data[ValidSlotIndices[i]];
                if (e.driveCurrent > 127 || e.preEmphasis > 127 || e.preShoot > 63 || e.txPu > 15)
                    return false;
            }
            return true;
        }

        private static void SaveVbiosSnapshot(MonitorInfo monitor, NvDisplayBinding binding, SafeEnvelope env)
        {
            try
            {
                string key = AppConfig.BuildSnapshotKey(monitor.GpuShortHardwareKey, binding.DriverVersion, binding.OutputId, env.LinkRateCode);
                VbiosSnapshotRecord rec = new VbiosSnapshotRecord();
                rec.Key = key;
                rec.GpuKey = monitor.GpuShortHardwareKey;
                rec.DriverVersion = binding.DriverVersion;
                rec.DriverBranch = binding.DriverBranch;
                rec.OutputId = binding.OutputId;
                rec.PadlinkIndex = env.PadlinkIndex;
                rec.LinkRateCode = env.LinkRateCode;
                rec.IsCleanFactory = env.IsCleanFactoryBaseline;
                rec.SuspiciousSlots = new List<string>(env.SuspiciousSlots);
                rec.CapturedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                for (int i = 0; i < 16; i++)
                {
                    rec.Entries[i] = new LevelEntryRecord
                    {
                        PreEmphasis = env.LiveTable[i].preEmphasis,
                        DriveCurrent = env.LiveTable[i].driveCurrent,
                        PreShoot = env.LiveTable[i].preShoot,
                        TxPu = env.LiveTable[i].txPu
                    };
                }
                AppConfig.SaveSnapshotIfAllowed(rec);
            }
            catch { }
        }

        private int CallRmStructInternal<T>(uint cmd, ref T st) where T : struct
        {
            int sz = Marshal.SizeOf(typeof(T));
            IntPtr mem = Marshal.AllocHGlobal(sz);
            try
            {
                Marshal.StructureToPtr(st, mem, false);
                int rc = _rmCtrl(_hGpu, RM_CLASS_DISP_COMMON, cmd, mem, (uint)sz);
                st = (T)Marshal.PtrToStructure(mem, typeof(T));
                return rc;
            }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }

        public bool ReadLevelTable(uint linkRateCode, out LevelTableParams table)
        {
            table = new LevelTableParams();
            lock (_lock)
            {
                if (_rmCtrl == null || Envelope == null) return false;
                table.subDeviceInstance = 0;
                table.displayId = _outputId;
                table.padlinkIndex = Envelope.PadlinkIndex;
                table.linkRate = linkRateCode;
                table.dpData = new LevelEntry[16];
                try
                {
                    return CallRmStructInternal(CMD_DP_GET_LEVEL_TABLE, ref table) == 0;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool ReadPc2Table(out Pc2TableParams pc2)
        {
            pc2 = new Pc2TableParams();
            lock (_lock)
            {
                if (_rmCtrl == null || Envelope == null || !Envelope.Pc2Supported) return false;
                pc2.subDeviceInstance = 0;
                pc2.displayId = _outputId;
                pc2.dpData = new LevelEntry[64];
                try
                {
                    return CallRmStructInternal(CMD_DP_GET_PC2, ref pc2) == 0;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool WriteLevelTableSafe(LevelTableParams table, bool bypassEnvelopeForRollback)
        {
            lock (_lock)
            {
                if (!CanWrite) return false;
                if (!bypassEnvelopeForRollback)
                {
                    for (int i = 0; i < ValidSlotIndices.Length; i++)
                    {
                        LevelEntry e = table.dpData[ValidSlotIndices[i]];
                        if (!Envelope.IsWithinEnvelope(e.driveCurrent, e.preEmphasis, e.txPu))
                        {
                            TripSessionFuse("Blocked out-of-envelope write at " + SlotLabel(ValidSlotIndices[i]));
                            return false;
                        }
                    }
                }
                try
                {
                    int rc = CallRmStructInternal(CMD_DP_SET_LEVEL_TABLE, ref table);
                    if (rc != 0)
                    {
                        TripSessionFuse("RM 0x00731387 write failed (rc=" + rc + ").");
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    TripSessionFuse("RM 0x00731387 exception: " + ex.Message);
                    return false;
                }
            }
        }

        public bool WritePc2TableSafe(Pc2TableParams pc2)
        {
            lock (_lock)
            {
                if (!CanWrite || !Envelope.Pc2Supported) return false;
                try
                {
                    int rc = CallRmStructInternal(CMD_DP_SET_PC2, ref pc2);
                    if (rc != 0)
                    {
                        TripSessionFuse("RM 0x00731351 PC2 write failed (rc=" + rc + ").");
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    TripSessionFuse("RM 0x00731351 exception: " + ex.Message);
                    return false;
                }
            }
        }

        public bool WriteLaneDataSafe(uint[] laneData4)
        {
            lock (_lock)
            {
                if (!CanWrite || laneData4 == null || laneData4.Length != 4) return false;
                try
                {
                    LaneDataParams ld = new LaneDataParams();
                    ld.subDeviceInstance = 0;
                    ld.displayId = _outputId;
                    ld.numLanes = 4;
                    ld.data = new uint[] { laneData4[0], laneData4[1], laneData4[2], laneData4[3], 0, 0, 0, 0 };
                    int rc = CallRmStructInternal(CMD_DP_SET_LANE_DATA, ref ld);
                    if (rc != 0)
                    {
                        TripSessionFuse("RM 0x00731346 lane write failed (rc=" + rc + ").");
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    TripSessionFuse("RM 0x00731346 exception: " + ex.Message);
                    return false;
                }
            }
        }
    }
}
