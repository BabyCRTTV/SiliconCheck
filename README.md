# SiliconCheck

SiliconCheck is a lightweight Windows desktop utility for hardware temperatures, drive SMART data, SSD endurance, and battery wear. The interface uses classic Windows tabs, menus, and tables.

[Download the Windows installer](https://github.com/BabyCRTTV/SiliconCheck/releases/latest/download/SiliconCheck-Setup.exe) · [Portable downloads and release notes](https://github.com/BabyCRTTV/SiliconCheck/releases/latest) · [Project website](https://babycrttv.github.io/SiliconCheck/)

## Run it

1. Run **SiliconCheck-Setup.exe**. It chooses the appropriate build and installs for your Windows account. Portable users can extract the ZIP for their architecture and launch **SiliconCheck.exe** from the extracted folder.
2. Select a row to see its readings and sources in the pane on the right. The temperature and health boxes show the selected item's status. Hover over the temperature box for its display ranges. Drag the divider to adjust the pane width.
3. Use **Options** to change refresh intervals or units, show raw SMART data, or read supported external cooling and power monitors. **View** has pause, rescan, and the temperature history reset.
4. Export a local CSV or JSON report from **File**. Select **Updates** to check for a stable release. Confirm to download and verify the package, update in place, and reopen SiliconCheck. Builds before 1.0.3 need one manual update to enable in-app installation.

The installer targets Windows 10 and 11 on x64 and x86, and Windows 11 on ARM64. It uses the .NET Framework already included on current Windows versions (4.8, or 4.8.1 on ARM64). Hardware polling runs while the app is open. Update checks contact GitHub on request. Scan reports are saved where you choose.

## What you can read

| Hardware | Readings when available |
| --- | --- |
| CPU | Per-core and package temperatures, usage, clocks, voltage and power |
| NVIDIA, AMD and Intel graphics | Core temperature, hot spot, VRAM temperature, load, clocks, power, memory and fans |
| NVMe SSD | Rated endurance used and remaining, controller and auxiliary temperatures, spare capacity, host writes and reads, power-on hours, shutdowns and media errors |
| SATA SSD and HDD | Model-aware SMART indicators, temperatures, usage hours and errors. SSDs can also report rated endurance and host writes |
| Battery | Design and full-charge capacities, capacity retained, wear and firmware-reported cycle count |
| Other hardware | Supported motherboard, fan, RAM, power supply and external controller readings, plus recent system-wide WHEA events and display driver recoveries |

A drive's rated endurance reflects its write budget. A laptop battery's capacity wear reflects its charge capacity relative to its design. GPU, CPU, and mechanical-drive failure dates are unavailable. Temperature, operating hours, and error flags can still help identify hardware that needs attention. [Microsoft NVMe documentation](https://learn.microsoft.com/windows/win32/api/nvme/ns-nvme-nvme_health_info_log) · [Microsoft storage counters](https://learn.microsoft.com/windows-hardware/drivers/storage/msft-storagereliabilitycounter)

Sensors vary by model, firmware, driver and Windows permissions. USB and RAID controllers can hide drive SMART data. **Options → Restart as administrator** can expose additional drive information. Some CPU and motherboard readings require the optional official signed PawnIO driver, available through **Help → Sensor access**. SiliconCheck's installer installs only the app. [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6) · [PawnIO](https://pawnio.eu/)

## Build and release

Install the .NET 8 SDK, Python 3, and NSIS 3.11 or later. Build the installer, portable ZIPs, and SHA-256 checksums into the out directory.

    python installer/package.py

The test program checks NVMe parsing, wear calculations, and update downloads. Windows CI also upgrades an earlier version in both installed and portable form and verifies the restart.

    dotnet run --project tests/SiliconCheck.Tests -c Release

To publish an update, change the version in Directory.Build.props and push the matching tag, such as v1.0.1. You can also run **Windows build and release** from the Actions tab on main with **publish** selected. The workflow builds all architectures, runs a Windows startup and install smoke test, and publishes the release assets. The Pages download button then serves the new installer automatically.
