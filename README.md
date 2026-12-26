# NV-DP-Link-Doctor

**English & 中文双语开源工具** — A safe, generic, zero-dependency 64-bit Windows utility for diagnosing and troubleshooting **DisplayPort HBR2/HBR3 black screen, flickering, symbol errors, and rejected Full RGB** on laptops / non-Thunderbolt USB-C DP Alt Mode setups powered by direct NVIDIA dGPU outputs.

一款面向“笔记本 / 非雷电 Type-C (DP Alt Mode) 外接高刷 DisplayPort 显示器出现 **HBR3 黑屏、闪屏、符号误码或无法开启 Full RGB**”场景的通用、安全、零外部依赖 64 位 Windows 开源排查与调校工具。

---

## What Problem Does It Solve? / 解决什么痛点？

On many gaming laptops and compact PCs, external DisplayPort / USB-C DP outputs suffer high insertion loss across motherboard traces, mux chips, retimers (LTTPR), and long/thin cables. At **HBR3 (8.10 Gbps/lane)**, marginal signal integrity causes:
- Intermittent black screens or flickering during link training / wake-from-sleep.
- Elevated DPCD symbol errors (`0x0210..0x0217`).
- Fallback to `YCbCr 4:2:2` when a monitor's native high-refresh timing slightly exceeds NVIDIA's ~0.6% link overhead redline.

在不少游戏本和迷你主机上，外接 DP / 非雷电 Type-C (DP Alt Mode) 链路经过主板长走线、独显直连切换芯片、LTTPR 重定时器及较长线材后存在较大高频衰减。在 **HBR3 (8.10 Gbps/通道)** 速率下容易出现：
- 休眠唤醒或高刷切换时黑屏、闪屏、失锁；
- DPCD 硬件符号误码（`0x0210..0x0217`）持续上升；
- 显示器原厂高刷时序像素时钟略超 NVIDIA 驱动约 `0.6%` 开销红线时被迫退回 `YCbCr 4:2:2`。

---

## Key Features / 核心功能

1. **Read-Only DP Link Diagnostics (Zero Risk, Default Tab) / 只读 DP 链路体检（默认页，零风险）**
   - Dynamically enumerates all active displays via Win32 CCD (`QueryDisplayConfig`) and correlates NVIDIA direct outputs via `nvapi64.dll` (zero hardcoded display IDs or GPU PCI IDs).
   - Displays resolution, exact refresh rate, pixel clock, `HT x VT`, color format/bpc/dynamic range, DPCD revision, max & active link rate/lanes, **DSC (`0x0060`)**, **LTTPR retimer (`0xF0000`)**, **SSC**, negotiated **VS/PE**, 4-lane **CR/EQ/SL lock**, and **symbol errors (`0x0210..0x0217`)** with one-click clear.
   - Displays your local `4x4` VBIOS Tx level table (highlighting the currently parked slot and warning if externally modified).
   - One-click **sanitized Markdown report export** (GUI button or `--export-diag <file>`) that redacts Windows username, machine name, profile paths, serial numbers, and instance hashes.

2. **Safe-Envelope HBR3 Signal Tuning & Auto-Optimizer / 安全限幅信号增强与自动寻优**
   - Reads **your own GPU's** live `4x4` VBIOS Tx table via `0x00731388` — no hardcoded `DC/PE` targets.
   - Enforces **individual bounds AND joint peak cap**: `DC + PE / 2 <= maxFactoryPeak` computed strictly from clean factory anchor slots.
   - Multi-slot reinforcement (e.g. `[2][1]`, `[2][0]`, `[1][2]`) prevents drift across adjacent requests after wake or temperature change.
   - **Auto-Optimizer Wizard** tests safe candidates derived from your local VBIOS table, each guarded by a **10-second auto-rollback dialog** that restores your pre-operation **known-good baseline** and actively triggers link recovery if unconfirmed.

3. **Optional Minimal Full RGB EDID Trim (OFF by Default) / 可选最小像素时钟微调（默认关闭）**
   - Parses EDID Block 0 DTDs, CTA-861 DTDs, and DisplayID 1.3/2.0 Type I/VII timings.
   - Suggests patching **only** when the highest refresh timing slightly exceeds the driver's `0.6%` overhead redline.
   - Preserves 100% factory `HT/VT` blanking, trims only the minimal pixel clock, recomputes DisplayID & EDID checksums, permanently backs up your factory EDID, and provides one-click restore. **Requires GPU driver restart or PC reboot to take effect.**

4. **Event-Driven Low-Overhead Guard & Clean Uninstall / 事件驱动守护与一键彻底卸载**
   - Tray guard listens only to `SystemEvents.PowerModeChanged` (resume) and `SystemEvents.DisplaySettingsChanged` — **zero DPCD AUX polling** while minimized/in tray, so monitors sleep normally.
   - Optional scheduled task auto-start (`NV_DP_Link_Doctor_Guard`) with explicit **cold-boot black-screen recovery warning**.
   - One-click **Complete Factory Reset** removes only artifacts created by this tool (scheduled task, tool-tracked `EDID_OVERRIDE`, tool-set `DISABLE_DOWNSPREAD`, and restores RM snapshot).

---

## 6-Gate Anti-BSOD Fuse / 6 道防蓝屏熔断机制

Every write operation is gated by `AntiBsodFuse`. Any failure locks the session to read-only immediately — it never blindly writes kernel driver memory:

1. **Gate 1 (Topology & Vendor)**: Verifies direct NVIDIA dGPU + External DisplayPort output. Non-NVIDIA, iGPU/Optimus, HDMI, and embedded eDP panels stay strictly read-only.
2. **Gate 2 (PE Header & Dynamic Signature)**: Parses `MZ` / `PE\0\0` / `PE32+` headers safely and locates bounded `.text` candidates for `0x00731341` -> `E8 rel32` without hardcoded DLL offsets.
3. **Gate 3 (Read-Only Handshake)**: Verifies candidate pointer via read-only `0x00730107` and confirms `displayMaskAll` contains the target `outputId`. **Distinguishes standard-user permission limits (`ElevationRequired`) from true driver incompatibility (`FuseTripped`).**
4. **Gate 4 (Struct & 4x4 VBIOS Sanity)**: Asserts struct sizes (`272 / 1032 / 44`), probes `padlinkIndex` safely for the target `outputId`, validates DAC bounds & monotonicity across clean anchor slots, tags externally modified tables as **non-clean baselines** (snapshot anti-pollution), and derives `maxFactoryPeak = max(DC + PE / 2)` from clean slots only.
5. **Gate 5 (PC2 Read-Check)**: Probes `0x00731352` read-only and bounds-checks before allowing PC2 updates.
6. **Gate 6 (Runtime Fuse & Rollback)**: Any unexpected write status trips a permanent session fuse; interactive tuning always wraps changes with a 10-second rollback to known-good baseline + active link recovery.

---

## Supported vs Unsupported / 支持与不支持范围

| Scenario / 场景 | Diagnostics (Read-Only) | Signal Tuning | EDID Trim |
| :--- | :---: | :---: | :---: |
| NVIDIA dGPU direct → External DP / USB-C DP Alt Mode | Full (DPCD + VBIOS) | Yes (if Admin & Fuse PASS) | Yes (DisplayID) |
| NVIDIA dGPU + Standard User (Non-Admin) | Basic + DPCD | Prompt to elevate | Disabled |
| Intel / AMD GPU or Optimus iGPU-routed output | Basic CCD info only | Disabled | Disabled |
| HDMI / Embedded eDP / Internal laptop panel | Basic CCD info only | Disabled | Disabled |

---

## Build / 一键编译

No external NuGet packages or .NET SDK required. Works with either Visual Studio BuildTools Roslyn `csc.exe` **or** Windows built-in `.NET Framework 4.x x64 csc.exe`:

```powershell
# Auto-detect compiler (Roslyn or built-in Framework64 csc.exe)
.\build.ps1

# Or force built-in Windows compiler (zero SDK)
.\build.ps1 -Compiler NetFx
```

Output binary: `dist\NV-DP-Link-Doctor.exe` (64-bit native Windows executable).

### Headless CLI Export / 命令行只读导出脱敏报告

```powershell
.\dist\NV-DP-Link-Doctor.exe --export-diag .\report.md
```

---

## Anti-Cheat & Risk Disclaimer / 内核反作弊与风险免责声明

- **Zero Warranty / 无担保声明**: This software interacts with undocumented display driver control paths when signal tuning is explicitly invoked by an administrator. Although protected by the 6-Gate Anti-BSOD Fuse and 10-second rollback, **use at your own risk**.
- **Anti-Cheat Notice / 反作弊提示**: While this tool does **not** inject into games, read/write game memory, or run continuous polling loops in the tray, kernel-level anti-cheat systems may flag unfamiliar elevated utilities or driver-level calls. If you play competitive games with strict kernel anti-cheat, consider running read-only diagnostics only or exiting the guard before launching those games.
- **Cold-Boot Recovery / 冷启动恢复**: If enabling auto-start causes a black screen on the lock screen after a cold boot, unplug the external DP/USB-C cable (or use your laptop's internal display) to log in, then disable auto-start or use **Complete Factory Reset**.

---

## License / 开源协议

MIT License — see [LICENSE](LICENSE).
