# Power Consumption TUI

PowerWatch is a small Windows terminal monitor for laptop battery draw. It shows current watts, a rolling five-minute average, runtime at both rates, and the power budget for four hours of use. Hardware-level readings were tested on a Ryzen 7 250 with Radeon 780M graphics in a Lenovo LOQ.

## Run

Download **PowerWatch.exe** from the [latest release](https://github.com/abhiramgcos/power-consumption-tui/releases/latest) and open it on 64-bit Windows 11. The default refresh interval is ten seconds. Press **Q** or **Ctrl+C** to quit.

For six snapshots at five-second intervals, run this in PowerShell from the download folder.

```powershell
.\PowerWatch.exe --interval 5 --samples 6
```

## Read the numbers

| Reading | How PowerWatch gets it |
| --- | --- |
| Battery draw | The battery's discharge rate reported by Windows. This reading is available while discharging on battery. |
| Time at draw / time at mean | Usable remaining energy divided by the latest or average discharge rate. Both estimates allow for the active plan's critical battery threshold. The average builds over up to five minutes and resets across interruptions. |
| Ryzen APU / CPU cores | Windows Energy Meter package and core readings on supported hardware. |
| Radeon 780M | The AMD display driver's graphics-power sensor, when available. CPU, graphics, and package meters can update at different times. |
| Outside APU | Battery draw minus package power. This combines the panel, memory, storage, radios, conversion losses, and any other loads outside the package. |
| Process share | An estimate that distributes available CPU-core watts by CPU time and Radeon watts by GPU engine activity. It includes idle component power. A process's actual energy impact can differ, especially at light load. |

The monitor reads the saved battery CPU limit and the live Windows Energy saver mode. Other systems may expose fewer sensors. NVIDIA adapter presence is shown separately. Battery runtime and outside-APU watts require a usable discharge reading.

## Build

Run the following in PowerShell at the repository root on a 64-bit Windows system with the .NET Framework 4.x compiler.

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /out:PowerWatch.exe PowerWatch.cs
.\PowerWatch.exe --help
```
