using System;
using System.Collections.Generic;
using System.Threading;

namespace NvDpLinkDoctor
{
    internal sealed class KnownGoodBaseline
    {
        public MonitorInfo Monitor;
        public NvDisplayBinding Binding;
        public uint LinkRateCode;
        public bool HasLevelTable;
        public LevelTableParams LevelTable;
        public bool HasPc2Table;
        public Pc2TableParams Pc2Table;
        public int Width;
        public int Height;
        public int Hz;
        public int ColorFormat = -1;
        public int Colorimetry = -1;
        public int DynamicRange = -1;
        public int Bpc = -1;
    }

    internal sealed class TuningCandidate
    {
        public string Name = "";
        public uint Dc;
        public uint Pe;
        public uint TxPu;
        public double Peak { get { return Dc + (Pe / 2.0); } }
    }

    internal sealed class CandidateTestResult
    {
        public TuningCandidate Candidate;
        public bool ConfirmedByUser;
        public bool AllLocked;
        public int TotalErrors;
        public int[] LaneErrors = new int[4];
        public string Status = "";
    }

    internal static class SerdesTuner
    {
        public static void ClampToEnvelope(SafeEnvelope env, ref int dc, ref int pe, ref int txpu, bool prioritizeDc)
        {
            if (env == null) return;
            if (dc < (int)env.MinFactoryDc) dc = (int)env.MinFactoryDc;
            if (dc > (int)env.MaxFactoryDc) dc = (int)env.MaxFactoryDc;
            if (pe < 0) pe = 0;
            if (pe > (int)env.MaxFactoryPe) pe = (int)env.MaxFactoryPe;
            if (txpu < (int)env.MinFactoryTxPu) txpu = (int)env.MinFactoryTxPu;
            if (txpu > (int)env.MaxFactoryTxPu) txpu = (int)env.MaxFactoryTxPu;

            int maxPeak2x = (int)env.MaxFactoryPeak2x;
            if (2 * dc + pe > maxPeak2x)
            {
                if (prioritizeDc)
                {
                    pe = maxPeak2x - 2 * dc;
                    if (pe < 0)
                    {
                        pe = 0;
                        dc = maxPeak2x / 2;
                    }
                }
                else
                {
                    dc = (maxPeak2x - pe) / 2;
                    if (dc < (int)env.MinFactoryDc)
                    {
                        dc = (int)env.MinFactoryDc;
                        pe = Math.Max(0, maxPeak2x - 2 * dc);
                    }
                }
            }
        }

        public static List<int> GetTargetSlotIndices(AppConfig cfg)
        {
            List<int> idxs = new List<int>();
            if (cfg.ReinforceSlot21) idxs.Add(2 * 4 + 1); // [2][1]
            if (cfg.ReinforceSlot20) idxs.Add(2 * 4 + 0); // [2][0]
            if (cfg.ReinforceSlot12) idxs.Add(1 * 4 + 2); // [1][2]
            if (cfg.ReinforceSlot30) idxs.Add(3 * 4 + 0); // [3][0]
            if (idxs.Count == 0)
            {
                idxs.Add(2 * 4 + 1);
                idxs.Add(2 * 4 + 0);
                idxs.Add(1 * 4 + 2);
            }
            return idxs;
        }

        public static KnownGoodBaseline CaptureKnownGoodBaseline(MonitorInfo monitor, NvApiInterop nvApi, NvDisplayBinding binding, AntiBsodFuse fuse)
        {
            KnownGoodBaseline b = new KnownGoodBaseline();
            b.Monitor = monitor;
            b.Binding = binding;
            if (monitor != null)
            {
                b.Width = monitor.Width;
                b.Height = monitor.Height;
                b.Hz = monitor.RefreshRateRounded;
            }
            if (nvApi != null && binding != null && binding.IsBound)
            {
                NvDpInfo info = nvApi.GetDisplayPortInfo(binding);
                if (info != null && info.Ok)
                {
                    b.ColorFormat = (int)info.ColorFormat;
                    b.Colorimetry = info.Colorimetry;
                    b.DynamicRange = info.DynamicRange;
                    b.Bpc = (int)info.Bpc;
                }
            }
            if (fuse != null && fuse.Envelope != null)
            {
                b.LinkRateCode = fuse.Envelope.LinkRateCode;
                LevelTableParams lt;
                if (fuse.ReadLevelTable(b.LinkRateCode, out lt))
                {
                    b.HasLevelTable = true;
                    b.LevelTable = lt;
                }
                Pc2TableParams pc2;
                if (fuse.Envelope.Pc2Supported && fuse.ReadPc2Table(out pc2))
                {
                    b.HasPc2Table = true;
                    b.Pc2Table = pc2;
                }
            }
            return b;
        }

        public static bool ApplyReinforcedSlots(AntiBsodFuse fuse, uint linkRateCode, List<int> slotIndices, uint dc, uint pe, uint txpu, bool forceWrite, out bool didWrite)
        {
            didWrite = false;
            if (fuse == null || !fuse.CanWrite || slotIndices == null || slotIndices.Count == 0) return false;
            if (!fuse.Envelope.IsWithinEnvelope(dc, pe, txpu)) return false;

            LevelTableParams lvl;
            if (!fuse.ReadLevelTable(linkRateCode, out lvl)) return false;

            bool alreadyMatches = true;
            for (int i = 0; i < slotIndices.Count; i++)
            {
                LevelEntry e = lvl.dpData[slotIndices[i]];
                if (e.driveCurrent != dc || e.preEmphasis != pe || e.preShoot != 0u || e.txPu != txpu)
                {
                    alreadyMatches = false;
                    break;
                }
            }
            if (alreadyMatches && !forceWrite)
                return true; // Zero AUX traffic / zero unnecessary writes in steady state

            LevelEntry target = new LevelEntry
            {
                preEmphasis = pe,
                driveCurrent = dc,
                preShoot = 0u,
                txPu = txpu
            };
            for (int i = 0; i < slotIndices.Count; i++)
                lvl.dpData[slotIndices[i]] = target;

            if (!fuse.WriteLevelTableSafe(lvl, false))
                return false;
            didWrite = true;

            if (fuse.Envelope.Pc2Supported)
            {
                Pc2TableParams pc2;
                if (fuse.ReadPc2Table(out pc2))
                {
                    for (int pc = 0; pc < 4; pc++)
                    {
                        int baseOff = pc * 16;
                        for (int i = 0; i < slotIndices.Count; i++)
                            pc2.dpData[baseOff + slotIndices[i]] = target;
                    }
                    fuse.WritePc2TableSafe(pc2);
                }
            }
            return true;
        }

        public static bool RestoreFactorySnapshot(MonitorInfo monitor, NvDisplayBinding binding, AntiBsodFuse fuse, uint linkRateCode, out string message)
        {
            message = "";
            if (monitor == null || binding == null || fuse == null || !fuse.CanWrite)
            {
                message = "Cannot restore: fuse not armed.";
                return false;
            }
            string key = AppConfig.BuildSnapshotKey(monitor.GpuShortHardwareKey, binding.DriverVersion, binding.OutputId, linkRateCode);
            VbiosSnapshotRecord rec = AppConfig.LoadSnapshot(key);
            if (rec == null || rec.Entries == null || rec.Entries.Length != 16)
            {
                message = "No saved snapshot found for this GPU/driver/output/rate.";
                return false;
            }

            LevelTableParams lvl = new LevelTableParams();
            lvl.subDeviceInstance = 0;
            lvl.displayId = binding.OutputId;
            lvl.padlinkIndex = rec.PadlinkIndex;
            lvl.linkRate = rec.LinkRateCode;
            lvl.dpData = new LevelEntry[16];
            for (int i = 0; i < 16; i++)
            {
                lvl.dpData[i] = new LevelEntry
                {
                    preEmphasis = rec.Entries[i].PreEmphasis,
                    driveCurrent = rec.Entries[i].DriveCurrent,
                    preShoot = rec.Entries[i].PreShoot,
                    txPu = rec.Entries[i].TxPu
                };
            }

            bool ok = fuse.WriteLevelTableSafe(lvl, true);
            if (ok)
                message = rec.IsCleanFactory
                    ? "Restored clean factory VBIOS snapshot."
                    : "Restored saved non-clean baseline snapshot (clean factory copy was unavailable).";
            else
                message = "Failed to restore snapshot: " + fuse.StatusReason;
            return ok;
        }

        public static void RetrainLink(MonitorInfo monitor, NvApiInterop nvApi, NvDisplayBinding binding, int targetHz)
        {
            if (monitor == null || string.IsNullOrEmpty(monitor.GdiDeviceName)) return;
            List<int> rates = NativeDisplayApi.ListAvailableRefreshRates(monitor.GdiDeviceName, monitor.Width, monitor.Height);
            int fallbackHz = 0;
            for (int i = rates.Count - 1; i >= 0; i--)
            {
                if (rates[i] < targetHz && rates[i] >= 60)
                {
                    fallbackHz = rates[i];
                    break;
                }
            }
            if (fallbackHz > 0)
            {
                NativeDisplayApi.SetDisplayMode(monitor.GdiDeviceName, monitor.Width, monitor.Height, fallbackHz, false);
                Thread.Sleep(450);
                NativeDisplayApi.SetDisplayMode(monitor.GdiDeviceName, monitor.Width, monitor.Height, targetHz, true);
                Thread.Sleep(550);
            }
            if (nvApi != null && binding != null && binding.DisplayId != 0)
            {
                nvApi.SetFullRgb8Bit(binding.DisplayId);
                Thread.Sleep(350);
            }
        }

        // Always rollback to the pre-operation known-good baseline AND actively trigger link recovery!
        public static void RollbackToKnownGoodBaseline(KnownGoodBaseline baseline, NvApiInterop nvApi, AntiBsodFuse fuse)
        {
            if (baseline == null) return;
            try
            {
                if (fuse != null && fuse.CanWrite)
                {
                    if (baseline.HasLevelTable)
                        fuse.WriteLevelTableSafe(baseline.LevelTable, true);
                    if (baseline.HasPc2Table && fuse.Envelope != null && fuse.Envelope.Pc2Supported)
                        fuse.WritePc2TableSafe(baseline.Pc2Table);
                }

                if (baseline.Monitor != null && baseline.Width > 0 && baseline.Height > 0 && baseline.Hz > 0)
                {
                    // Trigger active link recovery (pulse lower safe refresh rate if present, then restore exact baseline mode)
                    List<int> rates = NativeDisplayApi.ListAvailableRefreshRates(baseline.Monitor.GdiDeviceName, baseline.Width, baseline.Height);
                    int pulseHz = 0;
                    for (int i = rates.Count - 1; i >= 0; i--)
                    {
                        if (rates[i] < baseline.Hz && rates[i] >= 60)
                        {
                            pulseHz = rates[i];
                            break;
                        }
                    }
                    if (pulseHz > 0)
                    {
                        NativeDisplayApi.SetDisplayMode(baseline.Monitor.GdiDeviceName, baseline.Width, baseline.Height, pulseHz, false);
                        Thread.Sleep(400);
                    }
                    NativeDisplayApi.SetDisplayMode(baseline.Monitor.GdiDeviceName, baseline.Width, baseline.Height, baseline.Hz, true);
                    Thread.Sleep(500);
                }

                if (nvApi != null && baseline.Binding != null && baseline.Binding.DisplayId != 0 &&
                    baseline.ColorFormat >= 0 && baseline.Bpc >= 0 && baseline.DynamicRange >= 0)
                {
                    byte col = baseline.Colorimetry >= 0 ? (byte)baseline.Colorimetry : (byte)0;
                    nvApi.SetColorControl(baseline.Binding.DisplayId, (byte)baseline.ColorFormat, col, (byte)baseline.DynamicRange, (uint)baseline.Bpc);
                }
            }
            catch { }
        }

        public static List<TuningCandidate> BuildSafeOptimizerCandidates(LevelEntry[] table, SafeEnvelope env)
        {
            List<TuningCandidate> list = new List<TuningCandidate>();
            if (table == null || table.Length != 16 || env == null) return list;

            LevelEntry s30 = table[3 * 4 + 0];
            LevelEntry s21 = table[2 * 4 + 1];
            LevelEntry s20 = table[2 * 4 + 0];
            LevelEntry s12 = table[1 * 4 + 2];

            AddUniqueCandidate(list, env, "VBIOS [3][0] (Max Swing)", (int)s30.driveCurrent, (int)s30.preEmphasis, (int)s30.txPu, true);

            // Mild and light PE blends strictly clamped inside the joint peak envelope (2*DC + PE <= MaxFactoryPeak2x)
            AddUniqueCandidate(list, env, "Balanced High-DC + PE=4", (int)env.MaxFactoryDc - 2, 4, (int)s30.txPu, false);
            AddUniqueCandidate(list, env, "Balanced High-DC + PE=8", (int)env.MaxFactoryDc - 4, 8, (int)s30.txPu, false);

            AddUniqueCandidate(list, env, "VBIOS [2][1]", (int)s21.driveCurrent, (int)s21.preEmphasis, (int)s21.txPu, true);
            AddUniqueCandidate(list, env, "VBIOS [2][0]", (int)s20.driveCurrent, (int)s20.preEmphasis, (int)s20.txPu, true);
            AddUniqueCandidate(list, env, "VBIOS [1][2]", (int)s12.driveCurrent, (int)s12.preEmphasis, (int)s12.txPu, true);

            return list;
        }

        private static void AddUniqueCandidate(List<TuningCandidate> list, SafeEnvelope env, string name, int dc, int pe, int txpu, bool prioDc)
        {
            ClampToEnvelope(env, ref dc, ref pe, ref txpu, prioDc);
            foreach (TuningCandidate c in list)
            {
                if (c.Dc == (uint)dc && c.Pe == (uint)pe && c.TxPu == (uint)txpu)
                    return;
            }
            list.Add(new TuningCandidate
            {
                Name = name,
                Dc = (uint)dc,
                Pe = (uint)pe,
                TxPu = (uint)txpu
            });
        }
    }
}
