using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NvDpLinkDoctor
{
    internal sealed class SystemGuard : IDisposable
    {
        public const string TaskName = "NV_DP_Link_Doctor_Guard";

        private readonly Action<string> _log;
        private readonly Action<string> _onGuardTrigger;
        private readonly System.Windows.Forms.Timer _debounceTimer;
        private readonly System.Windows.Forms.Timer _secondResumeTimer;
        private bool _attached;
        private string _pendingReason = "";
        private bool _disposed;

        public bool IsAttached { get { return _attached; } }

        public SystemGuard(Action<string> logCallback, Action<string> triggerCallback)
        {
            _log = logCallback;
            _onGuardTrigger = triggerCallback;
            _debounceTimer = new System.Windows.Forms.Timer { Interval = 1200 };
            _debounceTimer.Tick += delegate
            {
                _debounceTimer.Stop();
                if (_onGuardTrigger != null)
                    _onGuardTrigger(_pendingReason);
            };
            _secondResumeTimer = new System.Windows.Forms.Timer { Interval = 4500 };
            _secondResumeTimer.Tick += delegate
            {
                _secondResumeTimer.Stop();
                if (_onGuardTrigger != null)
                    _onGuardTrigger("PowerResume-Followup");
            };
        }

        // Event-driven only: ZERO DPCD AUX polling timers while in tray!
        public void Attach()
        {
            if (_attached) return;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _attached = true;
            Log("Event-driven guard attached (PowerModeChanged + DisplaySettingsChanged, zero AUX polling).");
        }

        public void Detach()
        {
            if (!_attached) return;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _debounceTimer.Stop();
            _secondResumeTimer.Stop();
            _attached = false;
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                Log("System resumed from sleep/hibernate — scheduling RM table verification.");
                _pendingReason = "PowerResume";
                _debounceTimer.Stop();
                _debounceTimer.Start();
                _secondResumeTimer.Stop();
                _secondResumeTimer.Start();
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            Log("Display topology/settings changed — scheduling RM table verification.");
            _pendingReason = "DisplaySettingsChanged";
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }

        private void Log(string msg)
        {
            if (_log != null) _log(msg);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            _debounceTimer.Dispose();
            _secondResumeTimer.Dispose();
        }

        private static string RunPs(string script, Dictionary<string, string> envVars)
        {
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (envVars != null)
            {
                foreach (KeyValuePair<string, string> kv in envVars)
                    psi.EnvironmentVariables[kv.Key] = kv.Value;
            }
            using (Process p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd() + "\n" + p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return output.Trim();
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                string outStr = RunPs("if (Get-ScheduledTask -TaskName $env:TN -ErrorAction SilentlyContinue) { 'YES' } else { 'NO' }",
                    new Dictionary<string, string> { { "TN", TaskName } });
                return outStr.Contains("YES");
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enable)
        {
            try
            {
                if (enable)
                {
                    string exePath = Application.ExecutablePath;
                    RunPs("$a = New-ScheduledTaskAction -Execute $env:EXE -Argument '--tray'; " +
                          "$t = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME; " +
                          "$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew; " +
                          "Register-ScheduledTask -TaskName $env:TN -Action $a -Trigger $t -Settings $s -RunLevel Highest -Force | Out-Null",
                          new Dictionary<string, string> { { "TN", TaskName }, { "EXE", exePath } });
                }
                else
                {
                    RunPs("Unregister-ScheduledTask -TaskName $env:TN -Confirm:$false -ErrorAction SilentlyContinue",
                        new Dictionary<string, string> { { "TN", TaskName } });
                }
                return IsAutoStartEnabled() == enable;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetDisableDownspread(string gpuPnpInstanceId, bool enable, AppConfig cfg, out string message)
        {
            message = "";
            List<string> paths = NativeDisplayApi.FindNvidiaAdapterClassRegistryPaths(gpuPnpInstanceId);
            paths.Add(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
            paths.Add(@"SYSTEM\CurrentControlSet\Services\nvlddmkm\Parameters");
            paths.Add(@"SYSTEM\CurrentControlSet\Services\nvlddmkm\FTS");

            int touched = 0;
            foreach (string rp in paths)
            {
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(rp, true))
                    {
                        if (k == null) continue;
                        if (enable) k.SetValue("DISABLE_DOWNSPREAD", 1, RegistryValueKind.DWord);
                        else k.DeleteValue("DISABLE_DOWNSPREAD", false);
                        touched++;
                    }
                }
                catch { }
            }

            if (cfg != null)
            {
                cfg.SscPatchedByTool = enable;
                cfg.Save();
            }

            if (touched == 0)
            {
                message = "No writable NVIDIA registry keys found (Admin required).";
                return false;
            }
            message = enable
                ? "DISABLE_DOWNSPREAD=1 written. Restart GPU driver or reboot PC to take effect."
                : "DISABLE_DOWNSPREAD removed. Restart GPU driver or reboot PC to take effect.";
            return true;
        }

        public static bool RestartNvidiaGpu(string gpuPnpInstanceId, out string message)
        {
            message = "";
            if (string.IsNullOrEmpty(gpuPnpInstanceId))
            {
                message = "GPU PnP instance ID unavailable.";
                return false;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("pnputil.exe", "/restart-device \"" + gpuPnpInstanceId + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd() + " " + p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    message = output.Trim();
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        // Complete uninstall: ONLY removes artifacts owned/recorded by NV-DP-Link-Doctor.
        public static List<string> PerformCompleteFactoryReset(MonitorInfo monitor, NvDisplayBinding binding, AntiBsodFuse fuse, uint linkRateCode, AppConfig cfg)
        {
            List<string> summary = new List<string>();

            // 1. Scheduled task
            if (SetAutoStart(false))
                summary.Add("Scheduled task " + TaskName + " removed.");
            else
                summary.Add("Scheduled task removal attempted.");

            // 2. Restore factory RM snapshot (if armed)
            if (fuse != null && fuse.CanWrite && monitor != null && binding != null)
            {
                string rmMsg;
                SerdesTuner.RestoreFactorySnapshot(monitor, binding, fuse, linkRateCode, out rmMsg);
                summary.Add(rmMsg);
            }

            // 3. Remove tool-applied EDID_OVERRIDE keys only
            if (cfg != null && cfg.PatchedEdidRegistryPaths.Count > 0)
            {
                List<string> copy = new List<string>(cfg.PatchedEdidRegistryPaths);
                foreach (string key in copy)
                {
                    string msg;
                    EdidPatcher.RestoreFactoryEdid(key, cfg, out msg);
                    summary.Add("EDID: " + msg);
                }
            }

            // 4. Remove DISABLE_DOWNSPREAD only if set by this tool
            if (cfg != null && cfg.SscPatchedByTool)
            {
                string sscMsg;
                SetDisableDownspread(monitor != null ? monitor.GpuPnpInstanceId : "", false, cfg, out sscMsg);
                summary.Add("SSC: " + sscMsg);
            }

            // 5. Reset config tuning prefs
            if (cfg != null)
            {
                cfg.CustomDc = -1;
                cfg.CustomPe = -1;
                cfg.CustomTxPu = -1;
                cfg.GuardEnabled = false;
                cfg.Save();
                summary.Add("Configuration reset to defaults.");
            }

            return summary;
        }
    }
}
