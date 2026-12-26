using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace NvDpLinkDoctor
{
    internal static class Program
    {
        private const string ShowEventName = @"Local\NV_DP_Link_Doctor_ShowWindow";
        private const string MutexName = @"Local\NV_DP_Link_Doctor_Mutex";

        [STAThread]
        private static int Main(string[] args)
        {
            bool startInTray = false;
            string exportDiagPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--tray", StringComparison.OrdinalIgnoreCase))
                {
                    startInTray = true;
                }
                else if (string.Equals(args[i], "--export-diag", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    exportDiagPath = args[i + 1];
                    i++;
                }
            }

            // Headless pure read-only diagnostic export mode (safe for CLI / CI / troubleshooting)
            if (!string.IsNullOrEmpty(exportDiagPath))
                return RunHeadlessDiagnosticExport(exportDiagPath);

            // Zero-UAC single-instance wakeup (isolated mutex & event namespace)
            if (!startInTray)
            {
                try
                {
                    EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                    existing.Set();
                    existing.Close();
                    return 0;
                }
                catch { }
            }

            bool createdNew;
            Mutex mtx = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                if (!startInTray)
                {
                    try
                    {
                        EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                        existing.Set();
                        existing.Close();
                    }
                    catch { }
                }
                return 0;
            }

            EventWaitHandle showEvent = CreateShowEvent();

            NativeDisplayApi.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(startInTray, showEvent));

            GC.KeepAlive(mtx);
            if (showEvent != null) showEvent.Close();
            return 0;
        }

        private static EventWaitHandle CreateShowEvent()
        {
            try
            {
                if (NativeDisplayApi.IsRunningAsAdmin())
                {
                    EventWaitHandleSecurity sec = new EventWaitHandleSecurity();
                    sec.AddAccessRule(new EventWaitHandleAccessRule(
                        new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                        EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                        AccessControlType.Allow));
                    bool created;
                    return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out created, sec);
                }
                return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            }
            catch
            {
                return null;
            }
        }

        private static int RunHeadlessDiagnosticExport(string outputPath)
        {
            try
            {
                bool isAdmin = NativeDisplayApi.IsRunningAsAdmin();
                List<MonitorInfo> monitors = NativeDisplayApi.EnumerateMonitors();
                NvApiInterop nvApi = new NvApiInterop();
                StringBuilder sb = new StringBuilder();

                if (monitors.Count == 0)
                {
                    sb.AppendLine("# NV-DP-Link-Doctor Diagnostic Report");
                    sb.AppendLine();
                    sb.AppendLine("No active display detected.");
                }
                else
                {
                    for (int i = 0; i < monitors.Count; i++)
                    {
                        MonitorInfo m = monitors[i];
                        NvDisplayBinding bind = (m.GpuVendor == GpuVendor.Nvidia)
                            ? nvApi.BindMonitor(m.GdiDeviceName)
                            : new NvDisplayBinding { Error = "Non-NVIDIA GPU" };
                        AntiBsodFuse fuse = new AntiBsodFuse();
                        DiagnosticReport report = DpcdDiagnostics.Collect(m, nvApi, bind, fuse, isAdmin);
                        if (i > 0) sb.AppendLine("\n---\n");
                        sb.Append(DpcdDiagnostics.GenerateSanitizedMarkdownReport(report));
                    }
                }

                string dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(outputPath, "Diagnostic export failed: " + ex.Message, Encoding.UTF8); } catch { }
                return 1;
            }
        }
    }
}
