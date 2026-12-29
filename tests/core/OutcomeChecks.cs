using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    internal static class OutcomeChecks
    {
        static int passed;

        static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: " + title);
            ++passed;
        }

        static T Rejected<T>(Action action, string title) where T : Exception
        {
            try { action(); }
            catch (T error) { ++passed; return error; }
            throw new Exception("FAIL: " + title + " (expected " + typeof(T).Name + ")");
        }

        static void InstallerResults()
        {
            Check(QueueEngine.Switches("amd-exe") == "-install", "AMD install arguments");
            Check(QueueEngine.Switches("nvidia-exe") == "-s -n Display.Driver", "NVIDIA display-only arguments");
            Check(QueueEngine.Switches("intel-exe") == "", "Intel interactive setup");
            Rejected<InvalidOperationException>(() => QueueEngine.Switches("oem-pack"), "deployment pack cannot run");
            Rejected<InvalidOperationException>(() => QueueEngine.Switches("unknown"), "unknown package cannot run");

            foreach (string kind in new[] { "amd-exe", "intel-exe" })
            {
                Check(!QueueEngine.ExitStatus(kind, 0), kind + " success without reboot");
                Check(QueueEngine.ExitStatus(kind, 3010), kind + " reboot required");
                Check(QueueEngine.ExitStatus(kind, 1641), kind + " reboot initiated");
            }
            Check(!QueueEngine.ExitStatus("nvidia-exe", 0), "NVIDIA zero requires driver verification");
            Check(QueueEngine.ExitStatus("nvidia-exe", 1), "NVIDIA reboot code");
            foreach (int code in new[]{-1,3010,1641})
                Rejected<InvalidOperationException>(()=>QueueEngine.ExitStatus("nvidia-exe",code),"NVIDIA failure " + code);
            foreach (int code in new[]{173,174,175,182})
                Rejected<InvalidOperationException>(()=>QueueEngine.ExitStatus("amd-exe",code),"AMD hardware failure " + code);
            Rejected<InvalidOperationException>(() => QueueEngine.ExitStatus("amd-exe", 1), "AMD code 1 is an error");
            Rejected<InvalidOperationException>(() => QueueEngine.ExitStatus("intel-exe", 1), "Intel code 1 is an error");
            Rejected<OperationCanceledException>(() => QueueEngine.ExitStatus("intel-exe", 1602), "installer cancelled");
            Rejected<OperationCanceledException>(() => QueueEngine.ExitStatus("amd-exe", 1223), "operation cancelled");
            var failure = Rejected<InvalidOperationException>(() => QueueEngine.ExitStatus("nvidia-exe", 1603), "installer error");
            Check(failure.Message.Contains("1603"), "preserve installer error code");
            var guestFailure = Rejected<InvalidOperationException>(
                () => QueueEngine.ExitStatus("nvidia-exe", unchecked((int)0xE6000100)), "NVIDIA 621.47 in Windows 11 QEMU");
            Check(guestFailure.Message.Contains("-436207360") && guestFailure.Message.Contains("0xE6000100"),
                "preserve the actual NVIDIA installer diagnostic in decimal and hex");
            Rejected<InvalidOperationException>(()=>QueueEngine.ExitStatus("unknown",0),"unknown installer must not report success");
            int[] errors={Int32.MinValue,unchecked((int)0xC0000005),unchecked((int)0x80070005),-1};
            Check(new[]{"nvidia-exe","amd-exe","intel-exe"}.All(kind=>errors.All(code=>{
                try { QueueEngine.ExitStatus(kind,code); }
                catch (InvalidOperationException ex) { return ex.Message.Contains(code.ToString()) && ex.Message.Contains("0x"+code.ToString("X8")); }
                return false;
            })), "signed installer failures retain both decimal and hex codes");
        }

        static Exception OnOtherThread(Action action)
        {
            Exception failure=null;
            var thread=new Thread(()=>{
                try { action(); }
                catch (Exception ex) { failure=ex; }
            }){IsBackground=true};
            thread.Start();
            if (!thread.Join(5000)) throw new TimeoutException("Contending installation did not return");
            return failure;
        }

        static void ExclusiveInstallation()
        {
            int launches=0;
            Action attempt=()=>{
                using (new InstallationLock()) Interlocked.Increment(ref launches);
            };
            // Replace process creation with a counter inside the production lock.
            try
            {
                using (new InstallationLock())
                {
                    Interlocked.Increment(ref launches);
                    Check(OnOtherThread(attempt) is InvalidOperationException && launches==1,
                        "another thread cannot start a second installer");
                    Rejected<InvalidOperationException>(attempt,"dispatcher re-entry must also be blocked");
                    throw new IOException("Synthetic failure after acquiring the lock");
                }
            }
            catch (IOException) { }
            Check(OnOtherThread(attempt)==null && launches==2,"failed install releases lock for another thread");
            attempt();
            Check(launches==3,"original thread can retry after failure");
        }

        static Device Adapter(string version,string brand="Intel")
        {
            string pci = @"PCI\VEN_" + (brand=="NVIDIA" ? "10DE" : brand=="AMD" ? "1002" : "8086") + "&DEV_1234";
            return new Device { Id = pci + @"\TEST", ClassName = "Display", Version = version, Inf = "oem1.inf",
                HardwareIds = new[]{pci}, Provider = brand, Manufacturer = brand, Signed = true };
        }

        static BatchEntry Offer(string before, VendorResult vendor)
        {
            var device = Adapter(before,vendor.Brand);
            vendor.DeviceId = device.Id;
            vendor.Current = before;
            vendor.Package = true;
            vendor.Url = "https://www."+vendor.Brand.ToLowerInvariant()+".com/";
            if (vendor.Brand=="NVIDIA")
                vendor.DownloadUrl = "https://us.download.nvidia.com/Windows/"+vendor.Version+"/"+vendor.Version+"-desktop-win10-win11-64bit-international-dch-whql.exe";
            else if (vendor.Brand=="AMD")
            {
                vendor.Version = "25.9.1";
                vendor.DownloadUrl = "https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-25.9.1-win11-b.exe";
            }
            else vendor.DownloadUrl = "https://downloadmirror.intel.com/12345/gfx_win_32.0.101.6123.exe";
            var snapshot = new ComputerSnapshot { OS = "Windows 11", Devices = new List<Device> { device } };
            var entry = new BatchEntry(snapshot, vendor);
            Check(entry.Available,vendor.Brand + " candidate is eligible");
            return entry;
        }

        static async Task ExerciseQueue(BatchEntry[] entries)
        {
            // P = progress, I = installer callback, D = confirmed completion.
            string trace="";
            Func<BatchEntry,int> index=entry=>Array.IndexOf(entries,entry)+1;
            Func<CancellationToken,Func<int,bool>,Task<bool>> run=(token,result)=>
                QueueView.RunSelected(entries,token,async entry=>{
                    await Task.Yield();
                    trace+="I"+index(entry);
                    return result(index(entry));
                },entry=>trace+="P"+index(entry),entry=>trace+="D"+index(entry));

            const string first="P1I1D1", secondStarted=first+"P2I2";
            var failure=new IOException("Second installer failed");
            try
            {
                await run(CancellationToken.None,i=>{if (i==2) throw failure; return false;});
                throw new Exception("FAIL: swallowed installer failure");
            }
            catch (IOException ex)
            {
                Check(ex==failure && trace==secondStarted,"failed second item is not completed and third never starts");
            }

            trace="";
            bool reboot=await run(CancellationToken.None,i=>false);
            Check(!reboot && trace==secondStarted+"D2P3I3D3","retry after failure completes all three in order");
            trace="";
            reboot=await run(CancellationToken.None,i=>i==2);
            Check(reboot && trace==secondStarted,"reboot stops queue without crediting pending item");

            trace="";
            var cancelled=new CancellationToken(true);
            try
            {
                await run(cancelled,i=>false);
                throw new Exception("FAIL: pre-cancelled queue returned success");
            }
            catch (OperationCanceledException ex)
            {
                Check(ex.CancellationToken==cancelled && trace=="","cancellation before first progress or launch");
            }
            using (var stop=new CancellationTokenSource())
            {
                trace="";
                try
                {
                    await run(stop.Token,i=>{stop.Cancel(); return false;});
                    throw new Exception("FAIL: cancellation during first install ignored");
                }
                catch (OperationCanceledException ex)
                {
                    Check(ex.CancellationToken==stop.Token && trace==first,
                        "accepted in-flight install finishes before cancellation blocks next item");
                }
            }
            using (var stop=new CancellationTokenSource())
            {
                trace="";
                try
                {
                    await run(stop.Token,i=>{
                        if (i==2) stop.Cancel();
                        stop.Token.ThrowIfCancellationRequested();
                        return false;
                    });
                    throw new Exception("FAIL: installer cancellation was swallowed");
                }
                catch (OperationCanceledException ex)
                {
                    Check(ex.CancellationToken==stop.Token && trace==secondStarted,
                        "cancelled second installer is not completed and third never starts");
                }
            }
            using (var stop=new CancellationTokenSource())
            {
                trace="";
                try
                {
                    await QueueView.RunSelected(entries,stop.Token,entry=>{trace+="I";return Task.FromResult(false);},
                        entry=>{trace+="P";stop.Cancel();},entry=>trace+="D");
                    throw new Exception("FAIL: cancellation before launch ignored");
                }
                catch (OperationCanceledException ex)
                {
                    Check(ex.CancellationToken==stop.Token && trace=="P","cancel between progress and launch");
                }
            }
        }

        static void Verification()
        {
            const string target = "32.0.101.6123";
            var intel = Offer("31.0.101.5000", new VendorResult { Kind = "intel-exe", Brand = "Intel", NativeVersion = target });
            Check(QueueEngine.Confirmed(intel, Adapter(target)), "expected driver installed");
            Check(QueueEngine.Confirmed(intel, Adapter("32.00.101.06123")), "equivalent numeric driver version");
            var now = Adapter(target);
            now.Id = now.Id.ToLowerInvariant();
            Check(QueueEngine.Confirmed(intel, now), "case-insensitive device instance");
            now.Id += "2";
            Check(!QueueEngine.Confirmed(intel, now), "same driver on another instance");
            now = Adapter(target);
            now.ErrorCode = 43;
            Check(!QueueEngine.Confirmed(intel, now), "device reports an error");
            Check(!QueueEngine.Confirmed(intel, null), "missing device");
            Check(!QueueEngine.Confirmed(intel, Adapter("unknown")), "unreadable version");
            Check(new[]{null,"","0.0.0.0","32.0.101","32.0.101.65535","32.0.101.6123 "}.All(value=>
                !QueueEngine.Confirmed(intel,Adapter(value))),"unverifiable installed version after nominal success");
            Check(!QueueEngine.Confirmed(intel, Adapter("32.0.101.6124")), "different newer driver");
            now = Adapter(target);
            now.Inf = "";
            Check(!QueueEngine.Confirmed(intel,now), "missing active INF");
            now = Adapter(target);
            now.ClassName = "Net";
            Check(!QueueEngine.Confirmed(intel,now), "device class changed");
            now = Adapter(target);
            now.Signed = false;
            Check(!QueueEngine.Confirmed(intel,now), "unsigned installed driver");
            now.Signed = null;
            Check(!QueueEngine.Confirmed(intel,now), "unconfirmed installed driver signature");

            var amd = Offer("32.0.100.1", new VendorResult { Kind = "amd-exe", Brand = "AMD", NativeFloor = "32.0.100.10",
                NativeChoices = "32.0.100.10|32.0.100.11" });
            var nv = Offer("31.0.15.5123", new VendorResult { Kind = "nvidia-exe", Brand = "NVIDIA", Version = "560.94" });
            // Keep the async test independent of the test runner's STA dispatcher.
            Task.Run(()=>ExerciseQueue(new[]{intel,amd,nv})).GetAwaiter().GetResult();
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.9","AMD")), "newer but below minimum");
            Check(QueueEngine.Confirmed(amd, Adapter("32.0.100.10","AMD")), "minimum included");
            Check(QueueEngine.Confirmed(amd, Adapter("32.0.100.011","AMD")), "alternate listed driver, numeric comparison");
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.12","AMD")), "unlisted driver above minimum");
            now = Adapter("32.0.100.10","AMD");
            now.Provider = "Microsoft";
            Check(!QueueEngine.Confirmed(amd,now), "unexpected driver provider despite matching manufacturer");
            amd.Vendor.NativeChoices = "";
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.10","AMD")), "minimum alone does not confirm a package");
            amd.Vendor.NativeChoices = null;
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.10","AMD")), "missing choices do not throw or confirm");
            amd.Vendor.NativeChoices = "32.0.100.0|32.0.100.1|32.0.100.9";
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.9","AMD")), "listed version below minimum");
            amd.Vendor.NativeFloor = "32.0.100.0";
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.1","AMD")), "driver unchanged despite installer success");
            Check(!QueueEngine.Confirmed(amd, Adapter("32.0.100.0","AMD")), "downgrade despite meeting minimum");

            Check(QueueEngine.Confirmed(nv, Adapter("32.0.15.6094","NVIDIA")), "NVIDIA package and Windows versions match");
            Check(!QueueEngine.Confirmed(nv, Adapter("32.0.15.6095","NVIDIA")), "NVIDIA package mismatch");
            Check(!QueueEngine.Confirmed(nv, Adapter("32.0.14.16094","NVIDIA")), "invalid NVIDIA revision cannot alias a release");
            Check(!QueueEngine.Confirmed(nv, Adapter("32.0.105.6094","NVIDIA")), "invalid NVIDIA build cannot alias a release");
            now = Adapter("32.0.15.6094","NVIDIA");
            now.HardwareIds = new[]{@"PCI\VEN_1234&DEV_1111"};
            Check(!QueueEngine.Confirmed(nv,now), "virtual hardware with matching NVIDIA version");
        }

        static void OfflinePackage()
        {
            // The unsigned test runner already exists, so even a missed cancellation
            // would hit the no-overwrite check before opening a network connection.
            string path = Assembly.GetExecutingAssembly().Location;
            var cancelled = new CancellationToken(true);
            var stopped = Rejected<OperationCanceledException>(() => PackageDownload.Fetch("AMD",
                "https://drivers.amd.com/drivers/test.exe", "", path, null, cancelled), "pre-cancelled download");
            Check(stopped.CancellationToken == cancelled, "propagate cancellation token");

            var mismatch = Rejected<InvalidDataException>(() => PackageDownload.Verify("AMD", path, new string('0', 64)),
                "reject wrong package digest");
            Check(mismatch.Message.Contains("SHA-256"), "report digest mismatch before signature verification");
            var unsigned = Rejected<InvalidDataException>(() => PackageDownload.Verify("AMD", path, ""),
                "reject unsigned PE");
            Check(unsigned.Message.Contains("0x800B0100"), "Windows reports TRUST_E_NOSIGNATURE");
        }

        public static int Run()
        {
            passed = 0;
            InstallerResults();
            ExclusiveInstallation();
            Verification();
            OfflinePackage();
            return passed;
        }
    }
}
