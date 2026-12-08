using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Xml;
using System.Xml.Linq;

sealed class Policy
{
    public readonly string Name, Group, Id, Unit, Hint;
    public readonly uint Minimum, Maximum;
    readonly string[] choices;
    Policy(string name,string group,string id,string unit,uint min,uint max,string hint,params string[] options)
    {
        Name=name; Group=group; Id=id; Unit=unit; Minimum=min; Maximum=max; Hint=hint; choices=options;
    }
    public string Format(double value)
    {
        if (double.IsNaN(value)) return "n/a";
        if (choices.Length>0 && value>=0 && value<choices.Length) return choices[(int)value];
        if (Unit==" MHz" && value==0) return "Unlimited";
        return value.ToString("0",CultureInfo.InvariantCulture)+Unit;
    }
    public string InputHint()
    {
        if (choices.Length==0) return Minimum+" to "+Maximum+Unit;
        return String.Join("  ",choices.Select((name,index)=>index+"="+name));
    }
    const string Processor="54533251-82be-4824-96c1-47b60b740d00";
    public static readonly Policy[] Rows={
        new Policy("CPU maximum state",Processor,"bc5038f7-23e0-4960-96da-33abaf5935ec","%",1,100,"A performance request. All CPU cores can still be busy."),
        new Policy("CPU frequency limit",Processor,"75b0ae3f-bce0-45a7-8c89-c9611c25e100"," MHz",0,10000,"0 removes the frequency ceiling. The processor can run below it."),
        new Policy("Wi-Fi power saving","19cbb8fa-5279-450e-9fac-8a3d5fedd0c1","12bbebe6-58d6-4636-95bb-3217ef867c1a","",0,3,"Higher saving can affect network latency.","Performance","Low","Medium","Maximum"),
        new Policy("PCIe link saving","501a4d13-42af-4429-9fd1-a8218c268e20","ee12f906-d277-404b-b6da-e5fa1a576df5","",0,2,"Controls idle link power for compatible PCIe devices.","Off","Moderate","Maximum"),
        new Policy("USB selective suspend","2a737441-1930-4402-8d77-b2bebba308a3","48e6b7a6-50f5-4782-a5d4-53bb8f07e226","",0,1,"Allows Windows to suspend idle USB devices.","Off","On"),
        new Policy("USB 3 link saving","2a737441-1930-4402-8d77-b2bebba308a3","d4e98f31-5ffe-4ce1-be31-1b38b384c009","",0,3,"Applies to supported SuperSpeed links.","Off","Minimum","Moderate","Maximum")
    };
}

static class HardwareDetails
{
    // Run these WMI queries only when the user opens or refreshes a detail page.
    public static double[] Numbers(string scope,string query,string property)
    {
        try {
            var options=new EnumerationOptions {Timeout=TimeSpan.FromSeconds(2)};
            using (var search=new ManagementObjectSearcher(new ManagementScope(scope),new ObjectQuery(query),options))
            using (var result=search.Get()) {
                var values=new List<double>();
                foreach (ManagementObject item in result) using(item) {
                    object raw=item[property];
                    if (raw!=null) values.Add(Convert.ToDouble(raw,CultureInfo.InvariantCulture));
                }
                return values.ToArray();
            }
        } catch (ManagementException) {} catch (UnauthorizedAccessException) {}
          catch (System.Runtime.InteropServices.COMException) {} catch (TimeoutException) {}
        return new double[0];
    }
    public static string Panel()
    {
        var bright=Numbers(@"root\wmi","SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE","CurrentBrightness");
        var rates=Numbers(@"root\cimv2","SELECT CurrentRefreshRate FROM Win32_VideoController WHERE CurrentRefreshRate>1","CurrentRefreshRate");
        return "Display   "+(bright.Length==1 ? bright[0]+"% brightness" : "brightness n/a")+"     "+
            (rates.Length==0 ? "refresh n/a" : String.Join(", ",rates.Distinct().Select(r=>r+" Hz")));
    }
    public static string BatteryReport()
    {
        string file=null;
        try {
            file=Path.GetTempFileName();
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"powercfg.exe"),
                "/batteryreport /xml /output \""+file+"\"") { UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true };
            using (var process=Process.Start(info)) {
                if (!process.WaitForExit(8000)) { process.Kill(); process.WaitForExit(); return "Windows battery report timed out. Press R to retry."; }
                if (process.ExitCode!=0) return "Windows battery report unavailable. Live readings are on page 1.";
            }
            var settings=new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null};
            using (var reader=XmlReader.Create(file,settings)) return FormatReport(XDocument.Load(reader));
        } catch (IOException) {} catch (UnauthorizedAccessException) {} catch (System.ComponentModel.Win32Exception) {}
          catch (XmlException) {} catch (InvalidOperationException) {}
        finally { if (file!=null) try { File.Delete(file); } catch(IOException) {} catch(UnauthorizedAccessException) {} }
        return "Windows battery report unavailable. Press R to retry.";
    }
    static double Num(string text)
    {
        double value;
        return double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value) && value>=0 && value<uint.MaxValue ? value : double.NaN;
    }
    static string Wh(double n) {return double.IsNaN(n) ? "n/a" : (n/1000).ToString("0.00")+" Wh";}
    public static string FormatReport(XDocument doc)
    {
        var ns=doc.Root.Name.Namespace;
        var packs=doc.Descendants(ns+"Battery").Where(p=>p.Parent.Name==ns+"Batteries").ToList();
        if (packs.Count==0) return "No installed battery in the Windows report.";
        var lines=new StringBuilder();
        foreach (var pack in packs) {
            double design=Num((string)pack.Element(ns+"DesignCapacity")), full=Num((string)pack.Element(ns+"FullChargeCapacity"));
            bool relative=(string)pack.Element(ns+"RelativeCapacity")=="1";
            double cycles=Num((string)pack.Element(ns+"CycleCount"));
            lines.AppendLine("Battery   "+((string)pack.Element(ns+"Id")??"Unknown"));
            string maker=(string)pack.Element(ns+"Manufacturer"), chemistry=(string)pack.Element(ns+"Chemistry");
            if (!String.IsNullOrWhiteSpace(maker) || !String.IsNullOrWhiteSpace(chemistry))
                lines.AppendLine("Pack      "+String.Join(" / ",new[]{maker,chemistry}.Where(s=>!String.IsNullOrWhiteSpace(s))));
            string built=(string)pack.Element(ns+"ManufactureDate");
            if (!String.IsNullOrWhiteSpace(built)) lines.AppendLine("Manufactured   "+built);
            if (!relative) lines.AppendLine("Design    "+Wh(design)+"     Full charge   "+Wh(full));
            string health=design>0 && !double.IsNaN(full) ? (100*full/design).ToString("0.0")+"% of design" : "n/a";
            lines.AppendLine("Health    "+health+"     Cycles   "+(double.IsNaN(cycles) ? "n/a" : cycles.ToString("0")));
        }
        if (packs.Count==1 && (string)packs[0].Element(ns+"RelativeCapacity")!="1") {
            var entries=doc.Descendants(ns+"HistoryEntry").ToList();
            // Do not combine the capacity trend across battery replacements.
            int lastChange=entries.FindLastIndex(e=>(string)e.Attribute("BatteryChanged")=="1");
            var changes=new List<string>();
            string prior="";
            foreach (var e in entries.Skip(Math.Max(0,lastChange))) {
                string capacity=(string)e.Attribute("FullChargeCapacity"), date=(string)e.Attribute("LocalStartDate");
                if (capacity==prior || String.IsNullOrEmpty(date) || date.Length<10 || double.IsNaN(Num(capacity))) continue;
                changes.Add("  "+date.Substring(0,10)+"     "+Wh(Num(capacity))); prior=capacity;
            }
            if (changes.Count>0) {
                lines.AppendLine().AppendLine("Recent changes in estimated full-charge capacity (period start)");
                foreach (string change in changes.Skip(Math.Max(0,changes.Count-5))) lines.AppendLine(change);
            }
        }
        return lines.ToString().TrimEnd();
    }
}

static class VendorApps
{
    public static string Find(bool amd)
    {
        string program=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (amd) {
            string path=Path.Combine(program,@"AMD\CNext\CNext\RadeonSoftware.exe");
            return File.Exists(path) ? path : null;
        }
        string root=Path.Combine(program,@"Lenovo\LegionSpace");
        string direct=Path.Combine(root,"LegionSpace.exe");
        if (File.Exists(direct)) return direct;
        if (!Directory.Exists(root)) return null;
        try {
            Version best=null; string found=null;
            foreach (string folder in Directory.EnumerateDirectories(root)) {
                Version version; string path=Path.Combine(folder,"LegionSpace.exe");
                if (Version.TryParse(Path.GetFileName(folder),out version) && (best==null || version>best) && File.Exists(path)) {
                    found=path; best=version;
                }
            }
            return found;
        } catch (IOException) {return null;} catch(UnauthorizedAccessException) {return null;}
    }
    public static string Open(bool amd)
    {
        string path=Find(amd);
        if (path==null) return "Launcher unavailable here. Search the Start menu for the vendor app.";
        try {
            using(var app=Process.Start(new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)})) {}
            return amd ? "Opened AMD Software. Select Gaming > Games > your game." : "Opened Legion Space. Select thermal mode > Custom for fan controls.";
        } catch (System.ComponentModel.Win32Exception e) {return "Could not open vendor app ("+e.NativeErrorCode+").";}
          catch (InvalidOperationException) {return "Vendor app could not be started.";}
    }
}
