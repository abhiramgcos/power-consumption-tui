# Power Consumption TUI

PowerWatch is a small Windows terminal monitor for laptop battery draw. It shows current watts, a rolling five-minute average, runtime at both rates, and the power budget for four hours of use. Hardware-level readings were tested on a Ryzen 7 250 with Radeon 780M graphics in a Lenovo LOQ.

## Run

Download **PowerWatch.exe** from the [latest release](https://github.com/abhiramgcos/power-consumption-tui/releases/latest) and double-click it on 64-bit Windows 11. You can also open PowerShell in the download folder and run `.\PowerWatch.exe`. The first power sample takes ten seconds at the default interval. Navigation keys work immediately.

| Key | Page | What you can do |
| --- | --- | --- |
| **1** | Live | Compare total watts with your four-hour budget. See estimated time left, the most active processes, disk I/O, and network throughput. |
| **2** | Battery | Read design and full-charge capacity, cycles, remaining charge, and recent capacity history. Voltage and pack temperature appear when exposed by the driver. Press **R** for fresh details. |
| **3** | Controls | Compare battery and AC settings side by side, including CPU maximum state and frequency, Wi-Fi, PCIe and USB power saving. Read current brightness and refresh rate. |
| **4** | GPU and fans | See Radeon watts, clock, load, temperature, and AMD power preference. Press **A** to open AMD Software or **L** to open Lenovo Legion Space. |
| **?** | Help | Show the key guide. Use **PgUp/PgDn** in short windows and **Q** or **Ctrl+C** to quit. |

### Change a battery setting

Unplug, press **3**, and select a row with **Up/Down**. Press **Enter**, type the new number shown in the allowed range, and press **Enter** again to save. **Esc** cancels. PowerWatch writes the DC value to the current Windows plan and checks it after applying. The AC column is read-only. The CPU percentage requests a performance state. Firmware chooses the actual clock. A maximum frequency of zero removes the Windows frequency ceiling.

### Adjust graphics and fans manually

- For a game on Radeon graphics, press **4**, then **A**. Under **Gaming → Games**, choose the game and enable **Radeon Chill**. Start with a 30 FPS limit for battery gaming. Per-game settings can remain active on AC. [AMD's Radeon Chill guide](https://www.amd.com/en/resources/support-articles/faqs/DH3-033.html)
- For fan settings, press **4**, then **L**. On a supported LOQ, plug in and look under the **Custom** thermal mode for the fan curve. On battery, **Fn+Q** cycles available thermal profiles. Select GPU working modes manually in Legion Space and restart PowerWatch after switching adapters. The launchers open the vendor apps at their normal entry points. [Lenovo Legion Space](https://pcsupport.lenovo.com/us/en/products/laptops-and-netbooks/gaming-series/loq-15ahp10/83jg/solutions/ht517560)
- Press **N** on page 4 to opt into discrete-GPU watts when an NVIDIA adapter and a supported NVML power sensor are present. **N** again stops polling. Polling can keep the discrete GPU awake. The Ryzen 7 250 has no AMD-supported Curve Optimizer voltage offset. [AMD processor specifications](https://www.amd.com/en/products/processors/laptop/ryzen/200-series/amd-ryzen-7-250.html)

For six snapshots at five-second intervals, run this in PowerShell from the download folder.

```powershell
.\PowerWatch.exe --interval 5 --samples 6
```

Open directly on a page with `--view live|battery|controls|tools|help`. For a single noninteractive battery report use `.\PowerWatch.exe --view battery --samples 1 --interval 2`. Detail queries run on demand. The battery page reads a temporary Windows battery report and removes it after parsing.

## Read the numbers

| Reading | How PowerWatch gets it |
| --- | --- |
| Battery draw | The battery's discharge rate reported by Windows. This reading is available while discharging on battery. |
| Time at draw / time at mean | Usable remaining energy divided by the latest or average discharge rate. Both estimates allow for the active plan's critical battery threshold. The average builds over up to five minutes and resets across interruptions. |
| Ryzen APU / CPU cores | Windows Energy Meter package and core readings on supported hardware. |
| Radeon 780M | The AMD display driver's graphics-power sensor, when available. CPU, graphics, and package meters can update at different times. |
| Outside APU | Battery draw minus package power. This combines the panel, memory, storage, radios, conversion losses, and any other loads outside the package, including a discrete GPU. Disk and network readings show throughput in KiB/s. |
| Process share | An estimate that distributes available CPU-core watts by CPU time and Radeon watts by GPU engine activity. It includes idle component power. A process's actual energy impact can differ, especially at light load. |

The monitor reads the saved battery CPU limit and the live Windows Energy saver mode. Other systems may expose fewer sensors. NVIDIA adapter presence is shown separately. Battery runtime and outside-APU watts require a usable discharge reading.

## Build

Run the following in PowerShell at the repository root on a 64-bit Windows system with the .NET Framework 4.x compiler.

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /r:System.Management.dll /r:System.Xml.Linq.dll /out:PowerWatch.exe PowerWatch.cs Details.cs Dashboard.cs
.\PowerWatch.exe --help
```
