// Build on x64 Windows using the command in README.md.
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// Windows Performance Data Helper samples all counters on one clock.
sealed class Counters : IDisposable
{
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr data);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    [StructLayout(LayoutKind.Sequential)] struct Item { public IntPtr Name; public uint Status; public double Value; }
    readonly IntPtr query;
    readonly Dictionary<string,IntPtr> counters = new Dictionary<string,IntPtr>();
    IntPtr buffer;
    uint capacity;
    public Counters()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return;
        Add("energy", @"\Energy Meter(*)\Power");
        Add("cpu", @"\Process V2(*)\% Processor Time");
        Add("gpu", @"\GPU Engine(*)\Utilization Percentage");
        Add("disk", @"\PhysicalDisk(*)\Disk Bytes/sec");
        Add("net", @"\Network Interface(*)\Bytes Total/sec");
    }
    void Add(string key, string path)
    {
        IntPtr counter;
        if (PdhAddEnglishCounter(query, path, IntPtr.Zero, out counter) == 0) counters.Add(key, counter);
    }
    public bool Collect() { return query != IntPtr.Zero && PdhCollectQueryData(query) == 0; }
    public Dictionary<string,double> Read(string key)
    {
        var values = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        IntPtr counter;
        if (!counters.TryGetValue(key, out counter)) return values;
        uint count, size = capacity;
        const uint format = 0x200 | 0x8000; // double, allow values above 100
        uint result = PdhGetFormattedCounterArray(counter, format, ref size, out count, buffer);
        if (result == 0x800007d2 && size > 0) // PDH_MORE_DATA
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            capacity = size + 4096;
            buffer = Marshal.AllocHGlobal((int)capacity);
            size = capacity;
            result = PdhGetFormattedCounterArray(counter, format, ref size, out count, buffer);
        }
        if (result != 0) return values;
        int stride = Marshal.SizeOf(typeof(Item));
        for (int i = 0; i < count; i++)
        {
            var item = (Item)Marshal.PtrToStructure(IntPtr.Add(buffer, i*stride), typeof(Item));
            if (item.Status <= 1 && item.Value >= 0 && !double.IsInfinity(item.Value))
                values[Marshal.PtrToStringUni(item.Name)] = item.Value;
        }
        return values;
    }
    public void Dispose() { if (query != IntPtr.Zero) PdhCloseQuery(query); if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
}

static class Power
{
    [StructLayout(LayoutKind.Sequential)] public struct Battery
    {
        public byte AC, Present, Charging, Discharging;
        uint reserved;
        public uint Max, Remaining;
        public int Rate;
        uint estimatedTime, alert1, alert2;
    }
    [StructLayout(LayoutKind.Sequential)] public struct Status
    {
        public byte Line, Flag, Percent, Saver;
        uint life, fullLife;
    }
    [DllImport("powrprof.dll")] static extern int CallNtPowerInformation(int level, IntPtr input, int inputSize, out Battery battery, int outputSize);
    [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out Status status);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr pointer);
    public static Battery Read()
    {
        Battery b;
        return CallNtPowerInformation(5,IntPtr.Zero,0,out b,Marshal.SizeOf(typeof(Battery))) == 0 ? b : new Battery();
    }
    public static Guid ActivePlan()
    {
        IntPtr ptr;
        if (PowerGetActiveScheme(IntPtr.Zero,out ptr)!=0) return Guid.Empty;
        try { return (Guid)Marshal.PtrToStructure(ptr,typeof(Guid)); }
        finally { LocalFree(ptr); }
    }
    public static string OverlayName(bool ac)
    {
        try {
            var raw=Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes",
                ac ? "ActiveOverlayAcPowerScheme" : "ActiveOverlayDcPowerScheme",null);
            Guid guid;
            if (raw==null || !Guid.TryParse(raw.ToString(),out guid)) return "n/a";
            switch(guid.ToString()) {
                case "961cc777-2547-4f9d-8174-7d86181b8a7a":return "Best efficiency";
                case "ded574b5-45a0-4f42-8737-46345c09c238":return "Best performance";
                case "00000000-0000-0000-0000-000000000000":return "Balanced";
                default:return "Custom";
            }
        } catch(UnauthorizedAccessException) {return "n/a";} catch(System.Security.SecurityException) {return "n/a";}
    }
    public static double Setting(string subgroup, string id, bool ac=false)
    {
        IntPtr scheme;
        if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return double.NaN;
        try {
            Guid sub = new Guid(subgroup), key = new Guid(id);
            uint value;
            uint error=ac ? PowerReadACValueIndex(IntPtr.Zero, scheme, ref sub, ref key, out value) :
                            PowerReadDCValueIndex(IntPtr.Zero, scheme, ref sub, ref key, out value);
            return error == 0 ? value : double.NaN;
        } finally { LocalFree(scheme); }
    }
    public static string AmdPreference()
    {
        Guid group=new Guid("c763b4ec-0e50-4b6b-9bed-2b92a6ee884e");
        Guid id=new Guid("7ec1751b-60ed-4588-afb5-9819d3d77d90");
        Status status;
        if (!GetSystemPowerStatus(out status) || status.Line>1) return "n/a";
        bool ac=status.Line==1;
        double level=Setting(group.ToString(),id.ToString(),ac);
        string source="plan";
        Guid overlay;
        if (PowerGetEffectiveOverlayScheme(out overlay)==0 && overlay!=Guid.Empty) {
            IntPtr ptr=Marshal.AllocHGlobal(16);
            try {
                Marshal.StructureToPtr(overlay,ptr,false); uint index;
                uint error=ac ? PowerReadACValueIndex(IntPtr.Zero,ptr,ref group,ref id,out index) :
                                PowerReadDCValueIndex(IntPtr.Zero,ptr,ref group,ref id,out index);
                if (error==0) {level=index;source="overlay";}
            } finally {Marshal.FreeHGlobal(ptr);}
        }
        string[] names={"Battery saver","Better battery","Better performance","Best performance"};
        return level>=0 && level<names.Length ? names[(int)level]+" ("+(ac ? "AC " : "battery ")+source+")" : "n/a";
    }
    public static string ChangeBatteryPolicy(Policy row, Guid plan, double original, uint value)
    {
        Status status;
        if (!GetSystemPowerStatus(out status) || status.Line!=0) return "Connect to battery power to edit.";
        if (plan==Guid.Empty || ActivePlan()!=plan || Setting(row.Group,row.Id)!=original)
            return "The plan or value changed. Reopen the editor.";
        if (value>row.Maximum || value<row.Minimum) return "Value outside the allowed range.";
        if (value==original) return "Already set to "+row.Format(value)+".";
        Guid group=new Guid(row.Group), id=new Guid(row.Id);
        uint error=PowerWriteDCValueIndex(IntPtr.Zero,ref plan,ref group,ref id,value);
        if (error!=0) return "Windows denied the write (code "+error+").";
        if (ActivePlan()==plan) error=PowerSetActiveScheme(IntPtr.Zero,ref plan);
        if (error!=0) {
            uint undo=PowerWriteDCValueIndex(IntPtr.Zero,ref plan,ref group,ref id,(uint)original);
            return undo==0 ? "Activation failed. Previous setting restored." : "Activation and rollback failed. Check Windows power options.";
        }
        if (ActivePlan()!=plan) return "Saved in the previous plan; active plan changed.";
        return Setting(row.Group,row.Id)==value ? "Battery setting saved: "+row.Name+" = "+row.Format(value)+"." : "Read-back differed. Review the displayed policy.";
    }
}

// Match GPU Engine counter LUIDs to the hardware adapter. Windows also lists software devices.
sealed class Graphics
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Description
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Name;
        public uint Vendor, Device, Subsystem, Revision;
        public UIntPtr Video, System, Shared;
        public uint Low, High, Flags;
    }
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Enumerate(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Describe(IntPtr self, out Description desc);
    static Delegate Method(IntPtr self, int index, Type signature)
    {
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size), signature);
    }
    public string RadeonLuid;
    public bool Nvidia;
    public Graphics()
    {
        IntPtr factory;
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref id, out factory) < 0) return;
        try {
            var enumerate = (Enumerate)Method(factory, 12, typeof(Enumerate));
            IntPtr adapter;
            for (uint i = 0; enumerate(factory, i, out adapter) == 0; i++)
            {
                try {
                    Description desc;
                    if (((Describe)Method(adapter, 10, typeof(Describe)))(adapter, out desc) != 0 || (desc.Flags & 2) != 0) continue;
                    if (desc.Vendor == 0x1002 && desc.Name.Contains("780M"))
                        RadeonLuid = String.Format("luid_0x{0:x8}_0x{1:x8}", desc.High, desc.Low);
                    if (desc.Vendor == 0x10de) Nvidia = true;
                } finally { Marshal.Release(adapter); }
            }
        } finally { Marshal.Release(factory); }
    }
}

sealed class Radeon : IDisposable
{
    const string Driver = "atiadlxx.dll";
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Allocate(int size);
    readonly Allocate allocate = Marshal.AllocCoTaskMem;
    [DllImport(Driver)] static extern int ADL2_Main_Control_Create(Allocate allocator, int connectedOnly, out IntPtr context);
    [DllImport(Driver)] static extern int ADL2_Main_Control_Destroy(IntPtr context);
    [DllImport(Driver)] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
    [DllImport(Driver)] static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, IntPtr adapters, int size);
    [DllImport(Driver)] static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int index, IntPtr sensors);
    IntPtr context, sensors;
    int index = -1;
    const int SensorBytes = 4 + 256 * 8;
    public Radeon(bool present)
    {
        if (!present) return;
        try {
            if (ADL2_Main_Control_Create(allocate, 1, out context) != 0) return;
            int count;
            if (ADL2_Adapter_NumberOfAdapters_Get(context, out count) != 0 || count < 1 || count > 256) return;
            // ADL AdapterInfo on Windows contains nine 32-bit integers and six 256-byte strings.
            const int stride = 9*4 + 6*256;
            IntPtr adapters = Marshal.AllocHGlobal(count*stride);
            try {
                if (ADL2_Adapter_AdapterInfo_Get(context, adapters, count*stride) != 0) return;
                for (int i = 0; i < count; i++)
                {
                    IntPtr entry = IntPtr.Add(adapters, i*stride);
                    string name = Marshal.PtrToStringAnsi(IntPtr.Add(entry, 8+256+16),256).TrimEnd('\0');
                    if (name.Contains("780M")) { index = Marshal.ReadInt32(entry, 4); break; }
                }
            } finally { Marshal.FreeHGlobal(adapters); }
            if (index >= 0) sensors = Marshal.AllocHGlobal(SensorBytes);
        } catch (DllNotFoundException) {} catch (EntryPointNotFoundException) {}
    }
    public double ClockMHz=double.NaN, Load=double.NaN, Temperature=double.NaN;
    double Sensor(int id)
    {
        int offset=4+id*8;
        int value=Marshal.ReadInt32(sensors,offset+4);
        return Marshal.ReadInt32(sensors,offset)==1 && value>=0 ? value : double.NaN;
    }
    public double Watts()
    {
        ClockMHz=Load=Temperature=double.NaN;
        if (sensors == IntPtr.Zero) return double.NaN;
        const int gfx = 4 + 30*8; // PMLOG_GFX_POWER
        Marshal.WriteInt32(sensors, SensorBytes);
        Marshal.WriteInt32(sensors,gfx,0);
        try {
            if (ADL2_New_QueryPMLogData_Get(context,index,sensors) != 0) return double.NaN;
            ClockMHz=Sensor(1);
            Load=Sensor(19);
            Temperature=Sensor(28);
            return Sensor(30);
        } catch (EntryPointNotFoundException) { return double.NaN; }
    }
    public void Dispose()
    {
        if (sensors != IntPtr.Zero) Marshal.FreeHGlobal(sensors);
        if (context != IntPtr.Zero) ADL2_Main_Control_Destroy(context);
        GC.KeepAlive(allocate);
    }
}

// On recent Windows builds the legacy battery-saver flag may be zero in Standard mode.
sealed class EnergySaver : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint Callback(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] struct Subscription { public IntPtr Function, Context; }
    [DllImport("powrprof.dll")] static extern uint PowerSettingRegisterNotification(ref Guid setting, uint flags, ref Subscription recipient, out IntPtr handle);
    [DllImport("powrprof.dll")] static extern uint PowerSettingUnregisterNotification(IntPtr handle);
    readonly Callback callback;
    IntPtr handle;
    volatile int state = -1;
    public EnergySaver()
    {
        var setting = new Guid("550e8400-e29b-41d4-a716-446655440000");
        callback = Receive;
        var recipient = new Subscription { Function = Marshal.GetFunctionPointerForDelegate(callback) };
        if (PowerSettingRegisterNotification(ref setting,2,ref recipient,out handle)!=0) handle=IntPtr.Zero;
    }
    uint Receive(IntPtr context,uint type,IntPtr setting)
    {
        if (type==0x8013 && setting!=IntPtr.Zero && Marshal.ReadInt32(setting,16)==4)
            state=Marshal.ReadInt32(setting,20);
        return 0;
    }
    public string Mode { get { switch(state) { case 0: return "off"; case 1: return "standard"; case 2: return "high savings"; default: return "n/a"; } } }
    public void Dispose() { if (handle!=IntPtr.Zero) PowerSettingUnregisterNotification(handle); GC.KeepAlive(callback); }
}

sealed class History
{
    struct Point { public double Time, Watts; }
    readonly List<Point> points = new List<Point>();
    public double Seconds;
    public double Update(double t, double watts, int interval)
    {
        Seconds = 0;
        if (double.IsNaN(watts)) { points.Clear(); return double.NaN; }
        if (points.Count > 0 && t - points[points.Count-1].Time > interval * 2 + 2) points.Clear();
        points.Add(new Point {Time=t, Watts=watts});
        double earliest = t - 300;
        while (points.Count > 1 && points[1].Time <= earliest) points.RemoveAt(0);
        double energy = 0;
        for (int i=1; i<points.Count; i++)
        {
            Point a=points[i-1], b=points[i];
            double start=Math.Max(earliest,a.Time), dt=b.Time-start;
            double startW = a.Watts+(b.Watts-a.Watts)*(start-a.Time)/(b.Time-a.Time);
            energy += (startW+b.Watts)*0.5*dt;
            Seconds += dt;
        }
        return Seconds > 0 ? energy/Seconds : double.NaN;
    }
}

static class PowerWatch
{
    static readonly ManualResetEvent Stop = new ManualResetEvent(false);
    static string W(double d) { return double.IsNaN(d) ? "n/a" : d.ToString("0.0")+" W"; }
    static string Eta(double wh,double watts)
    {
        if (!(watts > 0) || double.IsNaN(wh)) return "n/a";
        int min=(int)Math.Round(60*wh/watts);
        return String.Format("{0}h {1:00}m",min/60,min%60);
    }
    static double SumWatts(Dictionary<string,double> meters, string suffix)
    {
        var values=meters.Where(m => m.Key.StartsWith("rapl_package",StringComparison.OrdinalIgnoreCase) &&
                                    m.Key.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)).ToList();
        return values.Count == 0 ? double.NaN : values.Sum(x=>x.Value)/1000;
    }
    class App { public int Id; public string Name; public double CPU, GPU, EngineTime, Estimate; }
    static List<App> Activity(Dictionary<string,double> cpus, Dictionary<string,double> engines, string luid, double cpuW, double gpuW)
    {
        var rows=new Dictionary<int,App>();
        foreach (var kv in cpus)
        {
            int pos=kv.Key.LastIndexOf(':'), pid;
            if (pos < 1 || !int.TryParse(kv.Key.Substring(pos+1),out pid) || pid == 0) continue;
            rows[pid]=new App { Id=pid, Name=kv.Key.Substring(0,pos), CPU=kv.Value/Environment.ProcessorCount };
        }
        foreach (var kv in engines)
        {
            if (luid == null || kv.Value <= 0 || kv.Key.IndexOf(luid,StringComparison.OrdinalIgnoreCase)<0 ||
                !kv.Key.StartsWith("pid_",StringComparison.OrdinalIgnoreCase)) continue;
            int pos=kv.Key.IndexOf('_',4), pid;
            if (pos < 0 || !int.TryParse(kv.Key.Substring(4,pos-4),out pid)) continue;
            App app;
            if (!rows.TryGetValue(pid,out app)) rows[pid]=app=new App { Id=pid, Name="PID "+pid };
            app.EngineTime+=kv.Value;
            app.GPU=Math.Max(app.GPU,kv.Value);
        }
        var active=rows.Values.Where(a=>a.CPU>0 || a.EngineTime>0).ToList();
        double cpuTotal=active.Sum(a=>a.CPU), gpuTotal=active.Sum(a=>a.EngineTime);
        foreach (var a in active)
        {
            double cpuShare=cpuTotal>0 && !double.IsNaN(cpuW) ? cpuW*a.CPU/cpuTotal : 0;
            double gpuShare=gpuTotal>0 && !double.IsNaN(gpuW) ? gpuW*a.EngineTime/gpuTotal : 0;
            a.Estimate=cpuShare+gpuShare;
        }
        return active;
    }
    static int previousLines;
    static void Draw(Dashboard ui,bool interactive)
    {
        string screen=ui.Text();
        if (!interactive) { Console.WriteLine(screen); return; }
        int width=Math.Max(1,Console.WindowWidth-1), height=Math.Max(1,Console.WindowHeight-1);
        var content=screen.TrimEnd().Split('\n');
        int room=Math.Max(1,height-1);
        ui.Scroll=Math.Min(ui.Scroll,Math.Max(0,content.Length-room));
        var lines=new[]{Dashboard.Menu}.Concat(content.Skip(ui.Scroll).Take(room)).ToArray();
        Console.SetCursorPosition(0,Console.WindowTop);
        var buffer=new StringBuilder();
        int repaint=Math.Min(height,Math.Max(lines.Length,previousLines));
        for (int i=0;i<repaint;i++)
        {
            string line=i<lines.Length ? lines[i].TrimEnd('\r') : "";
            buffer.Append(line.Substring(0,Math.Min(width,line.Length)).PadRight(width));
            if (i+1<repaint) buffer.AppendLine();
        }
        Console.Write(buffer);
        previousLines=lines.Length;
    }
    static int Main(string[] args)
    {
        int interval=10, samples=0;
        Page page=Page.Live;
        for (int i=0;i<args.Length;i++)
        {
            string arg=args[i]; int n;
            if (arg=="--help") { Console.WriteLine(Arguments+"\n\n"+Dashboard.Guide); return 0; }
            if (arg=="--view") {
                if (++i>=args.Length || !Dashboard.ParsePage(args[i],out page))return Usage();
                continue;
            }
            if (i+1>=args.Length || !int.TryParse(args[++i],out n) || n<1) return Usage();
            if (arg=="--interval" && n>=2 && n<=120) interval=n;
            else if (arg=="--samples") samples=n;
            else return Usage();
        }
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        bool interactive=!Console.IsOutputRedirected && !Console.IsInputRedirected && samples==0;
        var input=new ConcurrentQueue<ConsoleKeyInfo>();
        var inputReady=new AutoResetEvent(false);
        var events=new WaitHandle[]{Stop,inputReady};
        Console.CancelKeyPress+=(s,e)=>{ e.Cancel=true; Stop.Set(); };
        try {
            if (interactive) {
                Console.Title="PowerWatch"; Console.Clear(); Console.CursorVisible=false;
                var keys=new Thread(delegate() {
                    try {
                        while(true) {
                            var pressed=Console.ReadKey(true);
                            if (pressed.Key==ConsoleKey.Q) {Stop.Set();break;}
                            input.Enqueue(pressed);inputReady.Set();
                        }
                    }
                    catch (InvalidOperationException) {} catch (System.IO.IOException) {}
                });
                keys.IsBackground=true;
                keys.Start();
            }
            Console.WriteLine("PowerWatch   |   Reading power sensors. First sample in "+interval+"s.");
            var graphics=new Graphics();
            using (var counters=new Counters())
            using (var radeon=new Radeon(graphics.RadeonLuid!=null))
            using (var nvidia=new NvidiaMeter())
            using (var saver=new EnergySaver())
            {
                var ui=new Dashboard(page,graphics,radeon,nvidia);
                var history=new History();
                var clock=Stopwatch.StartNew();
                Power.Battery first=Power.Read();
                double initial=BatteryWatts(first);
                history.Update(clock.Elapsed.TotalSeconds,initial,interval);
                counters.Collect();
                if(interactive) Draw(ui,true);
                double policyRead=-100, reserve=double.NaN, cap=double.NaN;
                for (int sample=0; samples==0 || sample<samples; sample++)
                {
                    long next=clock.ElapsedMilliseconds+interval*1000;
                    while(clock.ElapsedMilliseconds<next) {
                        int signaled=WaitHandle.WaitAny(events,(int)Math.Max(0,next-clock.ElapsedMilliseconds));
                        if(signaled==0) return 0;
                        if(signaled==1) {
                            ConsoleKeyInfo key;
                            while(input.TryDequeue(out key))ui.Key(key);
                            Draw(ui,interactive);
                        }
                    }
                    double now=clock.Elapsed.TotalSeconds;
                    if (now-policyRead>=60) {
                        cap=Power.Setting("54533251-82be-4824-96c1-47b60b740d00","bc5038f7-23e0-4960-96da-33abaf5935ec");
                        reserve=Power.Setting("e73a048d-bf27-4f12-9731-8b2076e8891f","9a66d8d7-4ff7-4ef9-b5a2-5a326ca2a469");
                        policyRead=now;
                    }
                    var b=Power.Read();
                    Power.Status status;
                    bool hasStatus=Power.GetSystemPowerStatus(out status);
                    double watts=BatteryWatts(b), mean=history.Update(now,watts,interval);
                    double remain=(b.Present==0 || b.Remaining==uint.MaxValue) ? double.NaN : b.Remaining/1000.0;
                    double full=b.Max==0 || b.Max==uint.MaxValue ? double.NaN : b.Max/1000.0;
                    double usable=Math.Max(0,remain-full*reserve/100);
                    bool valid=counters.Collect();
                    var empty=new Dictionary<string,double>();
                    var meters=valid ? counters.Read("energy") : empty;
                    var cpu=valid ? counters.Read("cpu") : empty;
                    var gpu=valid ? counters.Read("gpu") : empty;
                    double package=SumWatts(meters,"_pkg"), cores=SumWatts(meters,"_core"), igpu=radeon.Watts();
                    ui.GpuWatts=igpu;ui.NvidiaWatts=nvidia.Watts();
                    double disk=double.NaN;
                    var diskValues=valid ? counters.Read("disk") : empty;
                    if (diskValues.ContainsKey("_total"))disk=diskValues["_total"]/1024;
                    var net=valid ? counters.Read("net") : empty;
                    double netRate=net.Count>0 ? net.Values.Sum()/1024 : double.NaN;
                    double other=watts>=package ? watts-package : double.NaN;
                    var apps=Activity(cpu,gpu,graphics.RadeonLuid,cores,igpu);
                    bool ranked=(!double.IsNaN(cores) && cpu.Count>0) || (!double.IsNaN(igpu) && gpu.Count>0 && graphics.RadeonLuid!=null);
                    var sb=new StringBuilder();
                    string charge=hasStatus && status.Percent<=100 ? status.Percent+"%" : "n/a";
                    string source=b.Present==0 ? "Battery unavailable" : b.AC!=0 ? "Plugged in" : "On battery";
                    sb.AppendFormat("POWERWATCH    {0}  {1}    {2:HH:mm:ss}    {3}s refresh\n",source,charge,DateTime.Now,interval);
                    sb.AppendLine(new string('-',68));
                    sb.AppendFormat("Battery draw   {0,-13} Mean ({1,3:0}s)   {2}\n",W(watts),history.Seconds,W(mean));
                    sb.AppendFormat("Time at draw   {0,-13} Time at mean  {1}\n",Eta(usable,watts),Eta(usable,mean));
                    sb.AppendFormat("Remaining      {0:0.0} Wh        ETA to {1:0}% critical level\n",remain,reserve);
                    sb.AppendFormat("4h from full   {0,-13} 4h from now   {1}\n",W(full*(1-reserve/100)/4),W(usable/4));
                    sb.AppendLine();
                    sb.AppendFormat("Ryzen APU      {0,-13} Outside APU   {1} (est.)\n",W(package),W(other));
                    sb.AppendFormat("  CPU cores    {0,-13} Radeon 780M   {1}\n",W(cores),W(igpu));
                    sb.AppendLine("  CPU and Radeon use separate meters and sampling windows.");
                    sb.AppendLine("Discrete GPU   "+(graphics.Nvidia ? nvidia.Enabled ? W(ui.NvidiaWatts)+" (included in outside APU)" : "NVIDIA present; page 4 enables optional watts" : "No NVIDIA adapter enumerated"));
                    sb.AppendFormat("Disk I/O       {0,-13} Network I/O   {1}\n",Rate(disk),Rate(netRate));
                    sb.AppendFormat("Battery policy CPU max {0:0}%    Energy saver {1}\n",cap,saver.Mode);
                    sb.AppendLine();
                    sb.AppendLine("PROCESS                       PID      CPU      iGPU    Est. share");
                    var ordered=apps.OrderByDescending(a=>ranked ? a.Estimate : a.CPU).ThenByDescending(a=>a.GPU).Take(6).ToList();
                    for (int i=0;i<6;i++) {
                        if (i>=ordered.Count) { sb.AppendLine(i==0 ? "Waiting for process activity..." : " "); continue; }
                        var a=ordered[i];
                        sb.AppendFormat("{0,-25} {1,7}   {2,5}   {3,6}   {4,10}\n",a.Name.Substring(0,Math.Min(25,a.Name.Length)),a.Id,
                            cpu.Count==0 ? "n/a" : a.CPU.ToString("0.0")+"%",gpu.Count==0 || graphics.RadeonLuid==null ? "n/a" : a.GPU.ToString("0.0")+"%",ranked ? W(a.Estimate) : "n/a");
                    }
                    sb.AppendLine("Est. share allocates available CPU/iGPU watts by activity, including");
                    sb.AppendLine("idle power. iGPU % is the process's busiest Radeon engine.");
                    sb.Append("Mean spans up to 5 min on battery.   Q or Ctrl+C to quit");
                    ui.Live=sb.ToString();Draw(ui,interactive);
                }
            }
        } finally { if (interactive) { Console.CursorVisible=true; Console.WriteLine(); } }
        return 0;
    }
    static double BatteryWatts(Power.Battery b)
    {
        return b.Present!=0 && b.AC==0 && b.Discharging!=0 && b.Rate < -1 && b.Rate!=int.MinValue ? -b.Rate/1000.0 : double.NaN;
    }
    static string Rate(double kib){return double.IsNaN(kib) ? "n/a" : kib.ToString("0")+" KiB/s";}
    const string Arguments="PowerWatch [--interval 2..120] [--samples N] [--view live|battery|controls|tools|help]";
    static int Usage() { Console.Error.WriteLine(Arguments); return 2; }
}
