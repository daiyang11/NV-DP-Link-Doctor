using System;
using System.Collections.Generic;
using System.Globalization;

namespace NvDpLinkDoctor
{
    internal static class I18n
    {
        private static bool _isChinese;
        private static readonly Dictionary<string, string[]> Table = new Dictionary<string, string[]>(StringComparer.Ordinal);

        static I18n()
        {
            _isChinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            Init();
        }

        public static bool IsChinese { get { return _isChinese; } }

        public static void SetLanguage(bool zh)
        {
            _isChinese = zh;
        }

        public static void ApplyConfiguredLanguage(string lang)
        {
            if (string.Equals(lang, "zh", StringComparison.OrdinalIgnoreCase))
                _isChinese = true;
            else if (string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
                _isChinese = false;
            else
                _isChinese = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        public static string T(string key)
        {
            string[] pair;
            if (Table.TryGetValue(key, out pair))
                return _isChinese ? pair[0] : pair[1];
            return key;
        }

        private static void Add(string key, string zh, string en)
        {
            Table[key] = new string[] { zh, en };
        }

        private static void Init()
        {
            Add("app_title", "NV-DP-Link-Doctor · DisplayPort 链路诊断与信号调校工具", "NV-DP-Link-Doctor · DisplayPort Link Diagnostic & Signal Tuner");
            Add("lang_toggle", "English", "中文");
            Add("admin_yes", "管理员权限已启用", "Elevated (Admin)");
            Add("admin_no", "只读模式（普通权限）", "Read-Only (Standard User)");
            Add("btn_elevate", "以管理员重启解锁", "Restart as Admin");
            Add("btn_refresh", "刷新", "Refresh");
            Add("lbl_monitor", "目标显示器：", "Target Display:");
            Add("no_monitor", "未检测到活跃显示器", "No active display detected");

            // Tabs
            Add("tab_diag", "链路体检（只读）", "Diagnostics (Read-Only)");
            Add("tab_tuner", "HBR 信号增强", "Signal Tuner");
            Add("tab_edid", "Full RGB 微调", "Full RGB EDID");
            Add("tab_guard", "守护与卸载", "Guard & Reset");

            // Diagnostic Tab
            Add("diag_mode_card", "当前显示模式与驱动链路", "Current Display Mode & Driver Link");
            Add("diag_cap_card", "硬件能力探测 (DPCD)", "Hardware Capabilities (DPCD)");
            Add("diag_health_card", "物理信号健康度与误码计数", "Signal Health & Symbol Errors");
            Add("diag_table_card", "本机 VBIOS 发射表（只读，当前链路速率）", "Local VBIOS Tx Level Table (Read-Only)");
            Add("btn_clear_err", "清零误码计数", "Clear Errors");
            Add("btn_copy_md", "复制脱敏报告", "Copy Report");
            Add("btn_export_md", "导出 Markdown 报告", "Export Markdown");
            Add("diag_non_nv_notice", "仅支持只读基础信息，不支持信号注入（非 NVIDIA 独显直连或非外接 DisplayPort）。", "Read-only basic info only. Signal injection is disabled (not direct NVIDIA GPU output or not external DisplayPort).");
            Add("diag_elev_needed", "需要管理员权限读取底层 RM / 发射表信息（未触发熔断）。", "Administrator privileges required to read low-level RM / Tx table (fuse NOT tripped).");
            Add("diag_aux_no_resp", "显示器 AUX 未响应（可能处于熄屏省电、混合输出直连或断开状态）。", "Monitor AUX did not respond (display may be asleep, disconnected, or routed via iGPU).");
            Add("diag_non_clean_banner", "检测到部分槽位已偏离线性基线，可能被其他工具改写；快照已标记为“非纯净基线”，上限仅按纯净槽位计算。", "Some slots deviate from the linear baseline (possibly modified externally). Snapshot tagged as non-clean; safe peak ceiling uses clean anchor slots only.");

            // Fuse status
            Add("fuse_na", "不可用：仅支持 NVIDIA 独显直连的外接 DisplayPort 显示器。", "Unavailable: only direct NVIDIA GPU external DisplayPort displays are supported.");
            Add("fuse_elev", "需要管理员权限：当前为普通用户权限，底层接口读取/写入已暂停（非驱动不兼容，未触发熔断）。", "Elevation required: standard user mode cannot access RM table reliably (NOT a driver incompatibility; fuse NOT tripped).");
            Add("fuse_tripped", "安全熔断已触发：写入功能已永久锁定为只读，以防蓝屏。", "Anti-BSOD Fuse TRIPPED: write operations are permanently locked for safety.");
            Add("fuse_armed_ro", "校验通过（只读预览）：请以管理员权限重启后解锁信号调校。", "Validation passed (Read-Only preview): restart as Administrator to enable tuning.");
            Add("fuse_armed", "6 道防蓝屏校验全部通过，安全写入已就绪。", "All 6 Anti-BSOD safety gates passed. Safe write armed.");

            // Tuner Tab
            Add("tuner_params_card", "安全限幅微调（基于本机原厂表 + 联合峰值上限）", "Safe Envelope Tuning (Local VBIOS + Joint Peak Cap)");
            Add("tuner_slots_card", "加固映射槽位（防止唤醒/温漂切换至相邻请求档位）", "Reinforced Mapping Slots (Prevent drift across adjacent requests)");
            Add("btn_apply_signal", "应用并重训（10秒自动回滚）", "Apply & Retrain (10s Rollback)");
            Add("btn_wizard", "安全寻优向导", "Auto-Optimizer Wizard");
            Add("btn_restore_rm", "还原原厂 RM 内存表", "Restore Factory RM Table");
            Add("lbl_peak_budget", "联合峰值预算 (DC + PE/2)：", "Joint Peak Budget (DC + PE/2):");
            Add("tuner_readonly_hint", "当前无法写入，所有参数控件已锁定。", "Write access is unavailable. Controls are locked.");

            // EDID Tab
            Add("edid_warn_banner", "高级可选功能（默认关闭）：仅当最高刷新率略微超出 NVIDIA 驱动 0.6% 链路开销红线而被迫退回 YCbCr 4:2:2 时建议开启。写入或还原后需重启显卡驱动或重启电脑才会生效。", "Advanced optional feature (OFF by default): only recommended when max refresh rate slightly exceeds NVIDIA's 0.6% link overhead redline and falls back to YCbCr 4:2:2. GPU driver restart or PC reboot is required after apply or restore.");
            Add("edid_timings_card", "解析到的 EDID / DisplayID 时序", "Parsed EDID / DisplayID Timings");
            Add("edid_action_card", "最小像素时钟微调与 SSC 选项", "Minimal Pixel Clock Trim & SSC Option");
            Add("btn_edid_apply", "写入最小微调 EDID", "Apply Minimal EDID Patch");
            Add("btn_edid_restore", "一键还原原厂 EDID", "Restore Factory EDID");
            Add("chk_ssc", "写入禁用扩频时钟 (DISABLE_DOWNSPREAD=1，需重启驱动生效)", "Disable Downspread SSC (DISABLE_DOWNSPREAD=1, requires driver restart)");
            Add("edid_restart_prompt", "EDID / 注册表已更新。必须重启显卡驱动或重启电脑才会生效。\n\n是否现在自动重启 NVIDIA 显卡驱动？（屏幕将黑屏约 4 秒）", "EDID / registry updated. A GPU driver restart or PC reboot is required for changes to take effect.\n\nRestart the NVIDIA GPU driver now? (Screen will go blank for ~4 seconds)");

            // Guard Tab
            Add("guard_card", "事件驱动低干扰后台守护", "Event-Driven Low-Overhead Guard");
            Add("guard_desc", "最小化到系统托盘后仅监听 Windows 休眠唤醒与显示拓扑变化事件，零 DPCD AUX 轮询，不干扰显示器熄屏省电并降低内核反作弊冲突风险。", "While minimized to tray, the guard only listens to Windows power resume and display topology events. Zero DPCD AUX polling prevents waking monitors and minimizes anti-cheat interference.");
            Add("chk_autostart", "开机自动在托盘启动低干扰守护（计划任务）", "Start low-overhead guard at logon (Scheduled Task)");
            Add("cold_boot_warn", "冷启动风险提示：\n\n启用开机自启后，如果在冷启动锁屏界面出现外接屏黑屏，请先拔掉外接 DP/Type-C 线、或合盖/切回笔记本内屏登录，然后运行本工具一键关闭开机自启或还原默认设置。\n\n确定开启开机自启吗？", "Cold-Boot Notice:\n\nIf the external display stays black on the lock screen after a cold boot, unplug the DP/USB-C cable (or open the laptop lid / switch to internal screen) to log in, then disable auto-start or reset defaults.\n\nEnable auto-start?");
            Add("btn_complete_reset", "一键彻底恢复全部默认并卸载守护", "Complete Factory Reset & Remove Guard");
            Add("reset_confirm", "将执行以下清理操作（仅限本工具创建的项目）：\n1. 移除本工具开机计划任务\n2. 还原 RM 内存表至原厂快照\n3. 删除本工具写入的 EDID_OVERRIDE\n4. 清除本工具设置的 DISABLE_DOWNSPREAD\n\n确定继续吗？", "This will remove only items created by this tool:\n1. Remove this tool's scheduled task\n2. Restore RM table to factory snapshot\n3. Remove tool-applied EDID_OVERRIDE\n4. Clear tool-set DISABLE_DOWNSPREAD\n\nContinue?");
            Add("guard_log_card", "事件日志", "Event Log");

            // Tray & Exit
            Add("tray_open", "打开主界面", "Open Window");
            Add("tray_exit", "彻底退出守护", "Exit Guard");
            Add("tray_balloon", "已最小化到系统托盘继续静默守护（事件驱动，零 AUX 轮询）。", "Minimized to tray. Event-driven guard active with zero AUX polling.");

            // Rollback dialog
            Add("rollback_title", "确认显示与信号设置", "Confirm Display & Signal Settings");
            Add("rollback_keep", "保留此设置", "Keep Settings");
            Add("rollback_revert", "立即回滚", "Rollback Now");

            // Optimizer Wizard
            Add("wiz_title", "安全多档位寻优向导", "Safe Multi-Profile Optimizer Wizard");
            Add("wiz_desc", "基于本机原厂 VBIOS 表及联合峰值上限生成合法候选档位。每次切换均带 10 秒未确认自动回滚保护（超时将回滚到操作前的已知稳定基线并触发链路恢复）。", "Generates legal candidate profiles derived from your local VBIOS table and joint peak cap. Every step uses a 10-second auto-rollback guard that restores your known-good baseline and triggers link recovery.");
            Add("wiz_start", "开始自动试探", "Start Probing");
            Add("wiz_apply_best", "应用推荐最优档", "Apply Best Profile");
            Add("wiz_close", "关闭", "Close");

            // Misc
            Add("status_ready", "就绪。", "Ready.");
            Add("msg_saved_report", "脱敏诊断报告已保存：", "Sanitized diagnostic report saved to: ");
            Add("msg_copied_report", "脱敏诊断报告已复制到剪贴板。", "Sanitized diagnostic report copied to clipboard.");
        }
    }
}
