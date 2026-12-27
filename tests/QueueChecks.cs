using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace DriverScope
{
    // Synthetic inventories and catalog entries only. No WMI, transport, or installer calls.
    internal static class QueueChecks
    {
        static int passed;
        static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: queue / " + title);
            ++passed;
        }

        static Device Adapter(string id, string brand = "NVIDIA")
        {
            string vendor = brand=="AMD" ? "1002" : brand=="NVIDIA" ? "10DE" : "1234";
            int model = id.ToUpperInvariant().Aggregate(0,(n,c)=>(n*31+c)&65535);
            string pci = @"PCI\VEN_"+vendor+"&DEV_"+model.ToString("X4");
            return new Device { Id = pci + @"\" + id, Name = brand + " adapter " + id, ClassName = "Display",
                Manufacturer = brand, Provider = brand, Version = "32.0.15.6094", Date = "01.03.2025",
                Inf = "oem1.inf", HardwareIds = new[] { pci }, CompatibleIds = new[] { @"PCI\CC_0300" } };
        }

        static ComputerSnapshot Computer(params Device[] devices)
        {
            return new ComputerSnapshot { Devices = devices.ToList(), Disconnected = new List<Device>(),
                Model = "Test", OS = "Windows 11", Cpu = "" };
        }

        static DriverOffer Offer(Device d, bool optional = false, int number = 1)
        {
            return new DriverOffer { Id = new Guid(number, 0, 0, new byte[8]), Revision = 7,
                HardwareId = d.HardwareIds[0], Title = d.Name, ClassName = d.ClassName, Optional = optional,
                Date = "02.03.2025", Version = "32.0.15.6200", Eula = "Terms", Bytes = 123 };
        }

        static VendorResult Nvidia(Device d, string version = "561.00")
        {
            return new VendorResult { Brand = "NVIDIA", Kind = "nvidia-exe", Package = true,
                DeviceId = d.Id, Current = d.Version, Title = "Game Ready", Version = version,
                Url = "https://www.nvidia.com/en-us/drivers/details/1/", DownloadBytes = 456,
                DownloadUrl = "https://us.download.nvidia.com/Windows/" + version + "/" + version +
                    "-desktop-win10-win11-64bit-international-dch-whql.exe" };
        }

        static void Decisions()
        {
            var d = Adapter("A");
            var pc = Computer(d);
            var offer = Offer(d);
            Func<BatchEntry> windows = () => new BatchEntry(new Review(pc, offer));
            Check(windows().Available && windows().Bytes == 123, "exact Windows upgrade");
            offer.HardwareId = d.CompatibleIds[0];
            Check(!windows().Available, "single compatible ID is not a hardware match");
            offer.HardwareId = d.HardwareIds[0];
            offer.Date = "";
            Check(!windows().Available, "incomplete date requires review");
            offer = Offer(d);
            offer.Version = "32.0.15.6093";
            Check(!windows().Available, "downgrade despite newer date");
            offer = Offer(d);
            offer.Title = "UEFI Firmware";
            Check(!windows().Available, "firmware title overrides class");
            offer = Offer(d);
            var exe = Nvidia(d);
            Func<BatchEntry> vendor = () => new BatchEntry(pc, exe);
            Check(vendor().Available && vendor().Bytes == 456, "exact NVIDIA upgrade");
            var ids = d.HardwareIds;
            d.HardwareIds = null;
            Check(!vendor().Available, "missing PCI identity");
            d.HardwareIds = new[]{ @"PCI\VEN_10DE&DEV_9999" };
            Check(!vendor().Available, "PCI device and instance disagree");
            d.HardwareIds = new[]{ ids[0].ToLowerInvariant()+"&SUBSYS_12345678&REV_01" };
            Check(vendor().Available, "case-insensitive PCI hardware ID with subsystem");
            d.HardwareIds = ids;
            var virtualGpu = Adapter("VGA", "QEMU");
            virtualGpu.Provider = virtualGpu.Manufacturer = "NVIDIA";
            Check(!new BatchEntry(Computer(virtualGpu),Nvidia(virtualGpu)).Available, "NVIDIA name on a QEMU device");
            d.ClassName = "Firmware";
            Check(!windows().Available && !vendor().Available, "firmware device");
            d.ClassName = "Display";
            d.ErrorCode = 22;
            Check(!windows().Available && !vendor().Available, "disabled device");
            d.ErrorCode = 0;
            d.Inf = "";
            Check(!windows().Available && !vendor().Available, "missing INF for installed driver");
            d.Inf = "oem1.inf";
            pc.Devices.Clear();
            pc.Disconnected.Add(d);
            Check(!windows().Available && !vendor().Available, "offline device");
            pc.Disconnected.Clear();
            Check(!windows().Available && !vendor().Available, "absent device");
            pc.Devices.Add(d);
            pc.Devices.Add(Adapter("B"));
            Check(!vendor().Available, "two displays of the same vendor");
            pc.Devices[1].Manufacturer = pc.Devices[1].Provider = "Microsoft";
            Check(!vendor().Available, "second NVIDIA display using Microsoft basic driver");
            pc.Devices[1] = Adapter("B", "AMD");
            Check(vendor().Available, "second display of another vendor");
            exe.Current = "32.0.15.6093";
            Check(!vendor().Available, "stale catalog result");
            exe = Nvidia(d, "560.94");
            Check(!vendor().Available, "NVIDIA release already installed");
            exe = Nvidia(d, "560.93");
            Check(!vendor().Available, "NVIDIA release downgrade");
            exe.Version = "561.00";
            Check(!vendor().Available, "NVIDIA release and URL disagree");
            exe = Nvidia(d);
            exe.Kind = "oem-pack";
            Check(!vendor().Available, "deployment packs cannot run automatically");
            exe = Nvidia(d);
            exe.DownloadUrl = "https://us.download.nvidia.com/Windows/manual-only.exe";
            Check(exe.Direct && !vendor().Available, "official host alone cannot authorize unattended install");
            exe = Nvidia(d);
            exe.Url = "https://www.nvidia.com.example.org/";
            Check(!vendor().Available, "untrusted support page");
        }

        static void NativeVersions()
        {
            var d = Adapter("GPU", "AMD");
            var pc = Computer(d);
            var exe = new VendorResult { Brand = "AMD", Kind = "amd-exe", Package = true, DeviceId = d.Id,
                Current = d.Version, Version = "25.9.1", Url = "https://www.amd.com/en/support/",
                DownloadUrl = "https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.9.1-win11-b.exe" };
            Func<bool> eligible = () => new BatchEntry(pc, exe).Available;
            Check(!eligible(), "marketing release alone is insufficient");
            exe.NativeFloor = "32.0.16.0";
            Check(!eligible(), "missing AMD native choices cannot be verified after install");
            exe.NativeChoices = "32.0.15.6000|32.0.16.0";
            Check(!eligible(), "AMD version below advertised minimum");
            exe.NativeChoices = "32.0.16.0|32.0.16.1";
            Check(eligible(), "all AMD native drivers newer");
            var virtualGpu = Adapter("VGA","QEMU");
            virtualGpu.Provider = virtualGpu.Manufacturer = "AMD";
            exe.DeviceId = virtualGpu.Id;
            Check(!new BatchEntry(Computer(virtualGpu),exe).Available, "AMD name on a QEMU device");
            exe.DeviceId = d.Id;
            exe.NativeFloor = d.Version;
            Check(!eligible(), "lowest AMD native driver already installed");
            exe.NativeFloor = "";
            exe.NativeVersion = "32.0.16.1";
            Check(eligible(), "single newer AMD driver");
            exe.Version = "25.9.2";
            Check(!eligible(), "AMD version mismatch");
            d.Manufacturer = d.Provider = "Intel";
            exe.Version = "25.9.1";
            Check(!eligible(), "wrong manufacturer");

            const string root = "https://downloadmirror.intel.com/12345/";
            exe.Brand = "Intel";
            exe.Kind = "intel-exe";
            exe.Url = "https://www.intel.com/content/www/us/en/download/12345/";
            exe.DownloadUrl = root + "WiFi-25.9.1-Driver64-Win10-Win11.exe";
            Check(!eligible(), "Wi-Fi installer for a display");
            d.ClassName = "Net";
            Check(eligible(), "Intel Wi-Fi device");
            exe.DownloadUrl = root + "BT-25.9.1-64UWD-Win10-Win11.exe";
            Check(!eligible(), "Bluetooth installer for a network adapter");
            d.ClassName = "Bluetooth";
            Check(eligible(), "Intel Bluetooth device");
            exe.DownloadUrl = root + "gfx_win_32.0.16.1.exe";
            Check(!eligible(), "graphics installer for Bluetooth");
            d.ClassName = "Display";
            Check(eligible(), "Intel graphics device");
            exe.Current = d.Version = "32.0";
            Check(!eligible(), "incomplete installed version");
        }

        static void Selection()
        {
            var a = Adapter("A");
            var b = Adapter("B", "AMD");
            var pc = Computer(a, b);
            var required = new Review(pc, Offer(a));
            var optional = new Review(pc, Offer(b, true, 2));
            var exe = Nvidia(a);
            var plan = BatchEntry.Plan(pc, new[] {optional, required, required}, new[] {exe, exe, new VendorResult()});
            Check(plan.Count == 3, "deduplicate both sources and skip support pages");
            Check(plan.Single(e => e.Selected).Windows == required, "Windows wins conflict, optional stays unchecked");
            Check(plan.Single(e => e.Vendor == exe).Available, "conflicting alternative remains available");
            Check(!BatchEntry.Consistent(plan), "overlapping Windows and EXE rejected");
            Check(BatchEntry.Consistent(plan.Where(e => e.Windows != null).ToList()), "manual optional selection");
            Check(!BatchEntry.Consistent(new BatchEntry[0]), "empty queue");
            Check(!BatchEntry.Consistent(new[] {plan[0], plan[0]}), "duplicate selection");
            Check(!BatchEntry.Consistent(new[] {new BatchEntry(pc, Nvidia(a, "560.94"))}), "blocked item");
            plan = BatchEntry.Plan(pc, new[] {new Review(pc, Offer(a, true))}, new[] {exe, Nvidia(a, "560.94")});
            Check(plan.Single(e => e.Selected).Vendor == exe, "eligible EXE selected over optional or blocked items");
            var second = Adapter("C");
            var other = new BatchEntry(Computer(second), Nvidia(second));
            Check(other.Available && !BatchEntry.Consistent(new[] {new BatchEntry(pc, exe), other}),
                "same installer on different devices");
            var alias = Adapter("c");
            Check(other.Conflict(new BatchEntry(Computer(alias), Nvidia(alias, "562.00"))),
                "device IDs compared case-insensitively");
            second.HardwareIds = a.HardwareIds;
            var group = new BatchEntry(new Review(Computer(a, second), Offer(a)));
            Check(group.Devices.Count == 2 && group.Conflict(other), "overlap on second device of a group");
        }

        static void LargeSelection()
        {
            var many = Enumerable.Range(1,257).Select(i => Adapter("GPU" + i)).ToArray();
            var snapshot = Computer(many);
            var candidates = many.Select((d,i)=>new Review(snapshot,Offer(d,false,i+1))).ToList();
            var alternative = new Review(snapshot,Offer(many[0],true,500));
            candidates.Add(alternative);
            var plan = BatchEntry.Plan(snapshot,candidates.Concat(candidates),new VendorResult[0]);
            var selected = plan.Where(e => e.Selected).ToList();
            Check(selected.Count == 128 && BatchEntry.Consistent(selected), "default selection respects queue limit");
            Check(plan.Count==258 && !BatchEntry.Consistent(plan.Take(129).ToList()), "deduplicate large queue without hiding items");
            var args = new[]{"--batch"}.Concat(selected.Select(e=>e.Id)).ToArray();
            Check(QueueView.Valid(args) && !QueueView.Valid(args.Concat(new[]{plan[128].Id}).ToArray()), "batch command limit");
            args[128]=args[1];
            Check(!QueueView.Valid(args),"duplicate package ID at opposite ends of command");
            var repeated = Offer(many[200],false,1);
            repeated.Revision++;
            var sameUpdate = new BatchEntry(new Review(snapshot,repeated));
            Check(sameUpdate.Available && !BatchEntry.Consistent(new[]{plan[0],sameUpdate}),
                "one Windows Update ID on different targets and revisions");

            // Wire actual WPF checkboxes without opening a window or invoking UAC.
            var boxes=plan.ToDictionary(e=>e,e=>new CheckBox{IsChecked=e.Selected});
            int changes=0;
            QueueView.BindChoices(boxes,()=>{
                ++changes;
                var picked=plan.Where(e=>e.Selected).ToList();
                if (!BatchEntry.Consistent(picked) || boxes.Any(p=>p.Value.IsChecked!=p.Key.Selected))
                    throw new Exception("Inconsistent checkboxes during selection change");
            });
            Check(plan.Take(128).All(e=>boxes[e].IsEnabled) &&
                plan.Skip(128).Take(129).All(e=>!boxes[e].IsEnabled), "only independent extras disabled at the limit");
            boxes[plan[128]].IsChecked=true;
            Check(!plan[128].Selected && boxes[plan[128]].IsChecked==false,"reject forced 129th checkbox");
            var replacement=plan.Single(e=>e.Windows==alternative);
            int before=changes;
            boxes[replacement].IsChecked=true;
            Check(changes==before+1 && replacement.Selected && !plan[0].Selected && boxes[plan[0]].IsEnabled &&
                plan.Count(e=>e.Selected)==128, "replace conflicting item at capacity in one change");
            boxes[plan[1]].IsChecked=false;
            Check(boxes.Values.All(b=>b.IsEnabled), "free slot makes remaining choices available");
            boxes[plan[256]].IsChecked=true;
            Check(plan[256].Selected && !boxes[plan[1]].IsEnabled && plan.Count(e=>e.Selected)==128,
                "last item can fill freed slot");
        }

        static void InvalidVersions()
        {
            var device=Adapter("GPU");
            var pc=Computer(device);
            var offer=Offer(device);
            Func<bool> eligible=()=>new BatchEntry(new Review(pc,offer)).Available;
            var bad=new[]{null,"","33.0","33.0.1","0.0.0.0","-1.0.0.0","+33.0.0.1","33.0.0.65535","65536.0.0.1","99999999999.0.0.0"};
            Check(bad.All(value=>{offer.Version=value;return !eligible();}),"invalid Windows package versions");
            offer=Offer(device);
            Check(bad.All(value=>{device.Version=value;return !eligible();}),"invalid installed driver versions");
            device.Version="32.0.15.6094";
            offer.Id=Guid.Empty;
            Check(!eligible(),"empty update identity");
            var nv=Nvidia(device);
            nv.Version=null;
            Check(!new BatchEntry(pc,nv).Available,"missing NVIDIA release");
            Version upper;
            Check(BatchEntry.DriverVersion("65534.0.0.0",out upper),"largest allowed DriverVer component");
        }

        static void Revalidation()
        {
            var a = Adapter("A");
            var b = Adapter("B");
            b.HardwareIds = a.HardwareIds;
            var pc = Computer(a, b);
            var offer = Offer(a);
            Func<string> windows = () => new BatchEntry(new Review(pc, offer)).Id;
            string original = windows();
            pc.Devices.Reverse();
            Check(windows() == original, "enumeration order does not invalidate selection");
            b.Provider = "Microsoft";
            Check(windows() != original, "provider changed on second target while waiting for confirmation");
            b.Provider = a.Provider;
            b.ClassName = "Net";
            Check(windows() != original, "PnP class changed after confirmation");
            b.ClassName = a.ClassName;
            b.ErrorCode = 43;
            Check(windows() != original && !new BatchEntry(new Review(pc,offer)).Available, "another target now reports a problem");
            b.ErrorCode = 0;
            string instance = b.Id;
            b.Id = a.Id.ToLowerInvariant();
            Check(!new BatchEntry(new Review(pc,offer)).Available, "duplicate PnP instance in one group");
            b.Id = "";
            Check(!new BatchEntry(new Review(pc,offer)).Available, "target without PnP instance");
            b.Id = instance;
            offer.ClassName = "Net";
            Check(windows() != original, "different package class on repeat search");
            offer = Offer(a);
            offer.Model = "Changed model";
            Check(windows() != original, "different model on repeat search");
            offer = Offer(a, false, 2);
            Check(windows() != original, "update identity changed");
            offer = Offer(a);
            offer.Revision++;
            Check(windows() != original, "revision changed");
            offer.Revision=0;
            Check(!new BatchEntry(new Review(pc,offer)).Available, "zero WU revision is not installable");
            offer = Offer(a);
            offer.Eula += " updated";
            Check(windows() != original, "license changed");
            offer = Offer(a, true);
            Check(windows() != original, "optional status changed");
            offer = Offer(a);
            b.Inf = "oem2.inf";
            Check(windows() != original, "second target changed driver");
            pc.Devices.Remove(b);
            Check(windows() != original, "target set changed");
            var exe = Nvidia(a);
            Func<string> vendor = () => new BatchEntry(pc, exe).Id;
            original = vendor();
            exe.SHA256 = new string('A', 64);
            Check(vendor() != original, "published digest changed");
            exe = Nvidia(a);
            exe.DownloadUrl = exe.DownloadUrl.Replace("us.download", "international.download");
            Check(vendor() != original, "installer URL changed");
            exe = Nvidia(a);
            a.Provider = "Microsoft";
            Check(vendor() != original, "changed provider on graphics target");
            a.Provider = "NVIDIA";
            a.Version = exe.Current = "32.0.15.6095";
            Check(vendor() != original, "installed version changed");
        }

        static void ResolveChecks()
        {
            var d=Adapter("A");
            var pc=Computer(d);
            var windows=Offer(d);
            var vendor=Nvidia(d);
            var w=new BatchEntry(new Review(pc,windows)).Id;
            var v=new BatchEntry(pc,vendor).Id;
            var limit=TimeSpan.FromSeconds(10);
            var quick=TimeSpan.FromMilliseconds(35);
            foreach(var id in new[]{w,v})
            {
                var engine=new QueueEngine(CancellationToken.None,_=>{},null);
                var entries=engine.ResolveReads(new[]{id},()=>pc,()=>{
                    if (id!=w) throw new Exception("Unrequested WUA search");
                    return new List<DriverOffer>{windows};
                },_=>{
                    if (id!=v) throw new Exception("Unrequested vendor lookup");
                    return new List<VendorResult>{vendor};
                },limit,limit).GetAwaiter().GetResult();
                Check(entries.Count==1 && entries[0].Id==id,"revalidate selected source "+id[0]);
            }
            foreach(var phase in new[]{"inventory","windows","catalog"})
            foreach(bool stop in new[]{true,false})
            using(var cancel=new CancellationTokenSource())
            using(var started=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var finished=new ManualResetEventSlim())
            {
                int reports=0;
                var engine=new QueueEngine(cancel.Token,_=>Interlocked.Increment(ref reports),null);
                Action<string> delay=name=>{
                    if(name!=phase)return;
                    started.Set();
                    try
                    {
                        if(!release.Wait(10000))throw new Exception("Test release failed");
                        if(!stop)throw new InvalidOperationException("Late source failure");
                    }
                    finally{finished.Set();}
                };
                var selected=new[]{phase=="catalog"?v:w};
                var job=engine.ResolveReads(selected,()=>{delay("inventory");return pc;},
                    ()=>{delay("windows");return new List<DriverOffer>{windows};},
                    _=>{delay("catalog");return new List<VendorResult>{vendor};},
                    !stop && phase=="inventory"?quick:limit,!stop && phase!="inventory"?quick:limit);
                try
                {
                    if(!started.Wait(5000))throw new Exception("Test worker did not start");
                    if(stop)cancel.Cancel();
                    Check(SpinWait.SpinUntil(()=>job.IsCompleted,4000),"bounded wait "+phase);
                    bool rejected=false;
                    try {job.GetAwaiter().GetResult();}
                    catch(OperationCanceledException){rejected=stop;}
                    catch(TimeoutException){rejected=!stop;}
                    Check(rejected && reports==(phase=="inventory"?1:2),"no plan after cancellation or timeout "+phase);
                }
                finally
                {
                    release.Set();
                    if(!finished.Wait(5000))throw new Exception("Worker stayed blocked");
                }
            }
            using(var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                var engine=new QueueEngine(cancel.Token,_=>{throw new Exception("Canceled query started");},null);
                var job=engine.ResolveReads(new[]{v},null,null,null,limit,limit);
                Check(job.IsCanceled,"canceled before revalidation");
            }
            // Task.WhenAll normally prioritizes a fault, even if the user stopped
            // the outstanding lookup before any installation was confirmed.
            foreach(bool failWindows in new[]{true,false})
            foreach(bool stop in new[]{false,true})
            using(var cancel=new CancellationTokenSource())
            using(var failed=new ManualResetEventSlim())
            using(var waiting=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            using(var returned=new ManualResetEventSlim())
            {
                var engine=new QueueEngine(cancel.Token,_=>{},null);
                Action<bool> source=isWindows=>{
                    if(isWindows==failWindows)
                    {
                        failed.Set();
                        throw new InvalidOperationException("Source failure");
                    }
                    waiting.Set();
                    try {if(!release.Wait(10000))throw new Exception("Test release failed");}
                    finally {returned.Set();}
                };
                var job=engine.ResolveReads(new[]{v,w},()=>pc,()=>{source(true);return new List<DriverOffer>{windows};},
                    _=>{source(false);return new List<VendorResult>{vendor};},limit,limit);
                try
                {
                    if(!failed.Wait(5000) || !waiting.Wait(5000))throw new Exception("Sources did not run");
                    if(stop)cancel.Cancel();else release.Set();
                    bool expected=false;
                    try {job.GetAwaiter().GetResult();}
                    catch(OperationCanceledException){expected=stop;}
                    catch(InvalidOperationException ex){expected=!stop && ex.Message=="Source failure";}
                    Check(expected,"cancellation while another source failed, stop="+stop+" WUA="+failWindows);
                }
                finally
                {
                    release.Set();
                    if(!returned.Wait(5000))throw new Exception("Worker stayed blocked");
                }
            }
        }

        static void DownloadHosts()
        {
            const string root = "https://drivers.amd.com/";
            Check(PackageDownload.Allowed("AMD", root + "package.exe"), "official AMD host");
            Check(!PackageDownload.Allowed("NVIDIA", root + "package.exe"), "host bound to brand");
            Check(!PackageDownload.Allowed("Unknown", root + "package.exe"), "unknown brand");
            foreach (string url in new[] { null, "", "http://drivers.amd.com/a.exe", "https://drivers.amd.com:8443/a.exe",
                "https://drivers.amd.com.example.org/a.exe", "https://user@drivers.amd.com/a.exe",
                "https://@drivers.amd.com/a.exe", @"https://drivers.amd.com\a.exe", root + "a.exe#x",
                root + "a.zip?name=a.exe", root + "a%00.exe", root + "a%2fb.exe", root + "a%5Cb.exe",
                root + "a%252fb.exe", root + "a b.exe", root + "a.exe\r\n", root + new string('x', 8192) + ".exe" })
                Check(!PackageDownload.Allowed("AMD", url), "invalid download URL " +
                    (url == null ? "(null)" : url.Substring(0, Math.Min(url.Length, 90))));
        }

        public static int Run()
        {
            passed = 0;
            Decisions();
            NativeVersions();
            Selection();
            LargeSelection();
            InvalidVersions();
            Revalidation();
            Task.Run((Action)ResolveChecks).GetAwaiter().GetResult();
            DownloadHosts();
            return passed;
        }
    }
}
