using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// NVML is opened only after an explicit keypress on a PC with an NVIDIA adapter.
sealed class NvidiaMeter : IDisposable
{
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr handle);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device,out uint milliwatts);
    IntPtr[] devices;
    bool initialized;
    public bool Enabled { get {return devices!=null;} }
    public string Toggle(bool present)
    {
        if (Enabled) { Dispose(); return "NVIDIA power sampling off."; }
        if (!present) return "No NVIDIA adapter enumerated. Select a GPU mode manually, then reopen PowerWatch.";
        try {
            if (nvmlInit_v2()!=0) return "NVIDIA telemetry unavailable.";
            initialized=true;
            uint count;
            if (nvmlDeviceGetCount_v2(out count)==0 && count>0 && count<=32) {
                var found=new IntPtr[count];
                for (uint i=0;i<count;i++) {
                    if (nvmlDeviceGetHandleByIndex_v2(i,out found[i])!=0) {Dispose(); return "NVIDIA sensor unavailable.";}
                }
                devices=found;
                return "NVIDIA sampling on. Press N again to stop.";
            }
        } catch (DllNotFoundException) {} catch (EntryPointNotFoundException) {}
        Dispose(); return "NVIDIA power sensor unavailable.";
    }
    public double Watts()
    {
        if (!Enabled) return double.NaN;
        double total=0;
        try {
            foreach (IntPtr device in devices) {
                uint mw;
                if (nvmlDeviceGetPowerUsage(device,out mw)!=0) return double.NaN;
                total+=mw/1000.0;
            }
        } catch (EntryPointNotFoundException) {return double.NaN;}
        return total;
    }
    public void Dispose()
    {
        devices=null;
        if (initialized) { try { nvmlShutdown(); } catch (EntryPointNotFoundException) {} initialized=false; }
    }
}

enum Page { Live, Battery, Controls, Tools, Help }

sealed class Dashboard
{
    public const string Menu="1 Live   2 Battery   3 Controls   4 GPU & fans   ? Help   Q Quit";
    public const string Guide=
        "PowerWatch 1.1   |   Quick guide\n\n"+
        "1  Live     Battery watts, time left, four-hour budget, top processes.\n"+
        "2  Battery  Battery health, cycles, capacity history and voltage.\n"+
        "3  Controls Compare the plan on battery and AC. Up/Down selects a row.\n"+
        "            Enter edits. Type a number, Enter saves, Esc cancels.\n"+
        "4  GPU/fans A opens AMD Software for a per-game frame limit.\n"+
        "            L opens Legion Space for fan profiles and manual GPU mode.\n"+
        "            N toggles optional NVIDIA watts when the adapter is present.\n"+
        "R  Refresh  Reload details on the current page.\n"+
        "PgUp/PgDn   Scroll a page in a short terminal. Q or Ctrl+C quits.\n\n"+
        "On battery, compare the rolling mean with the four-hour budget.\n"+
        "Outside APU includes the screen, memory, storage and other loads.\n"+
        "Process watts estimate CPU and Radeon activity shares.\n"+
        "Plugging in pauses discharge-based estimates.\n\n"+
        "PowerShell examples\n"+
        "  .\\PowerWatch.exe --interval 5 --samples 6\n"+
        "  .\\PowerWatch.exe --view battery --samples 1";
    public Page Current;
    public int Scroll;
    public string Live="Warming up the power counters...";
    public double GpuWatts=double.NaN, NvidiaWatts=double.NaN;
    readonly Graphics graphics;
    readonly Radeon radeon;
    readonly NvidiaMeter nvidia;
    readonly double[] dc=new double[Policy.Rows.Length], ac=new double[Policy.Rows.Length];
    int selected;
    Guid plan;
    string battery, panel, voltage, temperature, message="", input;
    string amdPath, lenovoPath, modes, amdPolicy;
    public Dashboard(Page initial,Graphics graphics,Radeon radeon,NvidiaMeter nvidia)
    {
        this.graphics=graphics; this.radeon=radeon; this.nvidia=nvidia;
        Show(initial);
    }
    public static bool ParsePage(string value,out Page page)
    {
        switch (value.ToLowerInvariant()) {
            case "live":page=Page.Live;return true; case "battery":page=Page.Battery;return true;
            case "controls":page=Page.Controls;return true; case "tools":page=Page.Tools;return true;
            case "help":page=Page.Help;return true; default:page=Page.Live;return false;
        }
    }
    void Show(Page next)
    {
        Current=next; Scroll=0; input=null; message="";
        if (next==Page.Controls) {
            ReadPolicy(); panel=HardwareDetails.Panel();
        } else if (next==Page.Tools) {
            amdPath=VendorApps.Find(true); lenovoPath=VendorApps.Find(false); amdPolicy=Power.AmdPreference();
        } else if (next==Page.Battery && battery==null) {
            battery=HardwareDetails.BatteryReport();
            var v=HardwareDetails.Numbers(@"root\wmi","SELECT Voltage FROM BatteryStatus WHERE Active=TRUE","Voltage");
            voltage=v.Length==1 && v[0]>0 && v[0]<100000 ? (v[0]/1000).ToString("0.00")+" V" : "n/a";
            var t=HardwareDetails.Numbers(@"root\wmi","SELECT Temperature FROM BatteryTemperature WHERE Active=TRUE","Temperature");
            temperature=t.Length==1 && t[0]>=2300 && t[0]<3800 ? (t[0]/10-273.15).ToString("0.0")+" C" : "n/a";
        }
    }
    void ReadPolicy()
    {
        plan=Power.ActivePlan();
        for(int i=0;i<Policy.Rows.Length;i++) {
            var p=Policy.Rows[i]; dc[i]=Power.Setting(p.Group,p.Id); ac[i]=Power.Setting(p.Group,p.Id,true);
        }
        modes="Battery mode   "+Power.OverlayName(false)+"     AC mode   "+Power.OverlayName(true);
    }
    public void Key(ConsoleKeyInfo key)
    {
        if (input!=null) {
            if (key.Key==ConsoleKey.Escape) {input=null; message="Edit cancelled."; return;}
            if (key.Key==ConsoleKey.Backspace) {if(input.Length>0)input=input.Substring(0,input.Length-1);return;}
            if (key.KeyChar>='0' && key.KeyChar<='9' && input.Length<6) {input+=key.KeyChar;return;}
            if (key.Key==ConsoleKey.Enter) {
                var p=Policy.Rows[selected]; uint value;
                if (!uint.TryParse(input,out value) || value<p.Minimum || value>p.Maximum) {
                    message="Enter a value in the displayed range.";return;
                }
                message=Power.ChangeBatteryPolicy(p,plan,dc[selected],value);
                input=null;ReadPolicy();
            }
            return;
        }
        if (key.Key==ConsoleKey.PageUp) { Scroll=Math.Max(0,Scroll-5);return; }
        if (key.Key==ConsoleKey.PageDown) { Scroll+=5;return; }
        switch(char.ToLowerInvariant(key.KeyChar)) {
            case '1':Show(Page.Live);return; case '2':Show(Page.Battery);return;
            case '3':Show(Page.Controls);return; case '4':Show(Page.Tools);return;
            case '?':case 'h':Show(Page.Help);return;
            case 'r':
                if(Current==Page.Battery)battery=null;
                Show(Current);return;
        }
        if (Current==Page.Controls) {
            if (key.Key==ConsoleKey.UpArrow) selected=Math.Max(0,selected-1);
            if (key.Key==ConsoleKey.DownArrow) selected=Math.Min(Policy.Rows.Length-1,selected+1);
            if (key.Key==ConsoleKey.Enter) {
                Power.Status s;
                if (!Power.GetSystemPowerStatus(out s) || s.Line!=0) message="Edits are available on battery power.";
                else if (double.IsNaN(dc[selected])) message="This setting is unavailable in the active plan.";
                else {input="";message="";}
            }
        } else if (Current==Page.Tools) {
            if (key.Key==ConsoleKey.A || key.Key==ConsoleKey.L) message=VendorApps.Open(key.Key==ConsoleKey.A);
            if (key.Key==ConsoleKey.N) {message=nvidia.Toggle(graphics.Nvidia); NvidiaWatts=nvidia.Watts();}
        }
    }
    static string Metric(double n,string unit) {return double.IsNaN(n) ? "n/a" : n.ToString("0.#",CultureInfo.InvariantCulture)+unit;}
    public string Text()
    {
        if (Current==Page.Live)return Live;
        if (Current==Page.Help)return Guide;
        var sb=new StringBuilder();
        if (Current==Page.Battery) {
            var b=Power.Read();
            sb.AppendLine("BATTERY HEALTH").AppendLine().AppendLine(battery);
            if(b.Present!=0 && b.Remaining!=uint.MaxValue) sb.AppendFormat("\nCharge now   {0:0.00} Wh\n",b.Remaining/1000.0);
            sb.AppendLine("At last detail read:  voltage "+voltage+"     battery temperature "+temperature);
            sb.AppendLine("R refreshes the report. Capacity history is estimated by the battery.");
        } else if (Current==Page.Controls) {
            sb.AppendLine("POWER PLAN  |  Saved policy").AppendLine();
            sb.AppendLine(panel).AppendLine(modes).AppendLine();
            sb.AppendLine("    Setting                    On battery         Plugged in");
            for (int i=0;i<Policy.Rows.Length;i++) {
                var p=Policy.Rows[i];
                sb.AppendFormat("{0}   {1,-26} {2,-18} {3}\n",i==selected ? ">" : " ",p.Name,p.Format(dc[i]),p.Format(ac[i]));
            }
            var row=Policy.Rows[selected];sb.AppendLine().AppendLine(row.Hint);
            if (input!=null) {
                sb.AppendLine(row.InputHint()).AppendLine("New battery value: "+input+"_   Enter saves / Esc cancels");
            } else sb.AppendLine("Up/Down selects   Enter edits battery value   R reloads settings");
        } else {
            sb.AppendLine("GPU AND FAN CONTROLS").AppendLine();
            sb.AppendLine("Radeon 780M   "+Metric(GpuWatts," W")+"    "+Metric(radeon.ClockMHz," MHz")+"    "+
                Metric(radeon.Load,"% load")+"    "+Metric(radeon.Temperature," C"));
            sb.AppendLine("NVIDIA        "+(!graphics.Nvidia ? "No adapter enumerated" : nvidia.Enabled ? Metric(NvidiaWatts," W") : "Available; polling off"));
            sb.AppendLine("AMD policy    "+amdPolicy+"   (R refreshes)");
            sb.AppendLine().AppendLine("A   AMD Software   "+(amdPath==null ? "(launcher unavailable)" : "(installed)"));
            sb.AppendLine("    Gaming > Games > choose game > Radeon Chill. Try 30 FPS on battery.");
            sb.AppendLine("    A per-game cap can apply on AC. Toggle it off for full performance.");
            sb.AppendLine().AppendLine("L   Legion Space   "+(lenovoPath==null ? "(launcher unavailable)" : "(installed)"));
            sb.AppendLine("    Plug in, open thermal settings > Custom, then look for fan controls.");
            sb.AppendLine("    On battery, Fn+Q cycles available profiles. Quiet uses firmware control.");
            sb.AppendLine("    Select Hybrid, dGPU or iGPU manually in GPU Working Mode.");
            sb.AppendLine().AppendLine("N   Toggle NVIDIA watt polling. Polling can keep a discrete GPU awake.");
            sb.AppendLine("    Reopen PowerWatch after a GPU mode switch to rescan adapters.");
            sb.AppendLine().AppendLine("Ryzen 7 250: AMD lists Curve Optimizer undervolting as unsupported.");
        }
        if(message.Length>0)sb.AppendLine().AppendLine(message);
        return sb.ToString().TrimEnd();
    }
}
