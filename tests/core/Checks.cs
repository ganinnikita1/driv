using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace DriverScope
{
    // Tests have no dependency on WMI, the real update service, or elevation.
    internal static class Checks
    {
        static int passed;
        static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: " + title);
            ++passed;
        }

        static Device Local(string id)
        {
            return new Device { Name = "Adapter", ClassName = "Net", Category = "Network", Id = id, ActiveBinding = true,
                HardwareIds = new[] { @"USB\VID_AAAA&PID_BBBB" }, CompatibleIds = new[] {"USB_CLASS_05"},
                Provider = "Vendor", Manufacturer = "Example", Version = "2.1.0.1", Date = "01.03.2025", Inf = "test.inf" };
        }

        static void ActiveBinding()
        {
            var d = Local("device");
            d.Inf = d.Version = d.Date = d.Provider = "";
            d.ActiveBinding = false;
            var verified = new List<string>();
            bool? signature = true;
            Func<string,bool?> verify = inf => { verified.Add(inf); return signature; };
            Inventory.ApplyBinding(d, "oem1.inf", "1.0.0.1", "08.12.2025", "First", verify);
            Check(d.HasDriver && d.Inf == "oem1.inf" && d.Version == "1.0.0.1" &&
                d.Date == "08.12.2025" && d.Provider == "First", "active binding before WMI sees the driver");
            Check(d.Signed == true && verified.SequenceEqual(new[]{"oem1.inf"}), "verify published INF filename");

            signature = null;
            Inventory.ApplyBinding(d, "oem2.inf", "1.0.0.1", "22.07.2026", "Second", verify);
            Check(d.Inf == "oem2.inf" && d.Date == "22.07.2026" && d.Provider == "Second" &&
                d.Signed == null && verified.SequenceEqual(new[]{"oem1.inf","oem2.inf"}), "INF changed, old signature cleared");

            signature = false;
            Inventory.ApplyBinding(d, "oem2.inf", "2.0.0.1", "23.07.2026", "Second", verify);
            Check(d.Version == "2.0.0.1" && d.Signed == false &&
                verified.SequenceEqual(new[]{"oem1.inf","oem2.inf","oem2.inf"}), "version changed, recheck same INF");

            verified.Clear();
            d.Signed=true;
            Inventory.ApplyBinding(d, "OEM2.INF", "2.0.0.1", "24.07.2026", "Second", verify);
            Check(d.Date == "24.07.2026" && d.Signed == false && d.ActiveBinding &&
                verified.SequenceEqual(new[]{"OEM2.INF"}),"date-only change must not reuse old signature");
            verified.Clear();
            Inventory.ApplyBinding(d, "oem2.inf", "2.0.0.1", "24.07.2026", "Second", verify);
            Check(d.ActiveBinding && verified.Count==0,"unchanged date with case-insensitive INF");
            Inventory.ApplyBinding(d, "oem2.inf", "2.0.0.1", "", "Second", verify);
            Check(d.Date == "24.07.2026" && d.Signed == false && verified.Count == 0, "keep date when active date is absent");

            foreach (bool missingInf in new[]{true,false})
            {
                d = Local("device");
                d.Signed = true;
                Inventory.ApplyBinding(d, missingInf ? "" : "oem3.inf", missingInf ? "3.0.0.1" : "", "25.07.2026", "Third", verify);
                Check(d.Inf == "test.inf" && d.Version == "2.1.0.1" && d.Date == "01.03.2025" &&
                    d.Provider == "Vendor" && d.Signed == true && !d.ActiveBinding && verified.Count == 0,
                    missingInf ? "ignore binding without INF" : "ignore binding without version");
            }
        }

        static void Matching()
        {
            var d = Local("device");
            var pc = new ComputerSnapshot { Model = "Test", OS = "Test", Cpu = "", Devices = new List<Device> {d}, Disconnected = new List<Device>() };
            var p = new DriverOffer { HardwareId = d.HardwareIds[0].ToLowerInvariant(), Date = "02.03.2025",
                Version = "2.1.0.2", Title = "Package", ClassName = "Net", Model = "Test", Optional = true };
            Check(new Review(pc,p).Allowed, "case-insensitive hardware match");
            p.Version = "2.0.0.2";
            Check(!new Review(pc,p).Allowed, "lower version rejected even with newer date");
            p.Version = "3.0.0.0"; p.Date = "01.02.2025";
            Check(!new Review(pc,p).Allowed, "older date rejected");
            p.Date = d.Date; p.Version = d.Version;
            Check(!new Review(pc,p).Allowed, "identical package rejected");
            p.Version = ""; p.Date = "";
            var unknown = new Review(pc,p);
            Check(unknown.Allowed && unknown.Warning.Length > 0, "missing metadata flagged");
            p.HardwareId = "USB_CLASS_05";
            Check(new Review(pc,p).CompatibleOnly, "compatible match");
            pc.Devices.Add(Local("two"));
            Check(!new Review(pc,p).Allowed, "ambiguous compatible match");
            pc.Devices.Clear();
            pc.Disconnected.Add(d);
            p.HardwareId = d.HardwareIds[0]; p.Version = "1.1.0.0";
            var offline = new Review(pc,p);
            Check(offline.Offline && !offline.Allowed && offline.Note.Contains("ниже"), "offline with lower version");
            p.HardwareId = "USB"; pc.Devices.Add(Local("present"));
            Check(!new Review(pc,p).Allowed, "partial ID never matches");
            p.HardwareId = ""; Check(!new Review(pc,p).Allowed, "missing hardware ID");
            var board = new Dashboard();
            board.Display(pc,new List<DriverOffer>{p});
            var search = (TextBox)board.Window.FindName("SearchBox");
            var list = (ListBox)board.Window.FindName("Rows");
            Check(list.Items.Count == 1, "visible device rows");
            search.Text = "not-a-match";
            Check(list.Items.Count == 0, "empty search");
            search.Text = "VID_aaaa";
            Check(list.Items.Count == 1, "search by id");
            string file = Path.GetTempFileName();
            try
            {
                d.Name = "  =1+1;\"test\"";
                Report.Write(file, new[]{new DeviceRow(d,true,new List<Review>())},new List<Review>(),false);
                string[] csv = File.ReadAllLines(file);
                Check(csv.Length == 2 && csv[1].StartsWith("\"'  =1+1;\"\"test\"\"\";"), "CSV escaping");
            }
            finally
            {
                if (Environment.GetEnvironmentVariable("DRIVERSCOPE_KEEP_TEST_FILES") == "1")
                    Console.WriteLine("Saved test CSV: " + file);
                else File.Delete(file);
            }
            board.Window.Close();
        }

        internal class Fake
        {
            public Guid Key = Guid.NewGuid();
            public object Identity { get { return new {UpdateID = Key.ToString(), RevisionNumber = 20}; } }
            public string Title = "Test - Net - 2.10.11.123";
            public DateTime DriverVerDate = new DateTime(2026, 8, 2);
            public string Description = "", DriverManufacturer = "", DriverModel = null, DriverClass = null, DriverHardwareID = null;
            public bool EulaAccepted = false, BrowseOnly = false, IsHidden = false, IsInstalled = false;
            public bool IsDownloaded = false, IsBusy = false, RebootRequiredBeforeInstallation = false;
            public bool RebootRequired = false, AllowSourcePrompts = true;
            public string EulaText = "License", ClientApplicationID = "";
            public int DeploymentAction = 4, Type = 2, DownloadCode = 2, InstallCode = 2, SearchCode = 2;
            public decimal MaxDownloadSize = 4343611;
            public bool Online = false, IncludePotentiallySupersededUpdates = true;
            public List<object> Updates = new List<object>();
            public string Steps = "";
            public object Create(string component)
            {
                if (component == "UpdateColl") return new List<object>();
                if (component == "Session" || component == "SystemInfo") return this;
                throw new Exception("Unexpected component");
            }
            public Fake CreateUpdateSearcher() {return this;}
            public Fake CreateUpdateInstaller() {return this;}
            public Fake CreateUpdateDownloader() {return this;}
            public dynamic Search(string criteria)
            {
                bool targeted = criteria.Contains(" AND UpdateID='") && criteria.EndsWith("' AND RevisionNumber=20",StringComparison.Ordinal);
                if (Online==targeted || IncludePotentiallySupersededUpdates || !criteria.Contains("Type='Driver'"))
                    throw new Exception("Search criteria");
                return new { ResultCode = SearchCode, Updates = new List<Fake>{new Fake(), this}, Warnings = new List<object>() };
            }
            public void AcceptEula() { Steps += "A"; EulaAccepted = true; }
            public Outcome Download()
            {
                if (Updates.Count != 1 || Updates[0] != this || !EulaAccepted) throw new Exception("Wrong batch or license");
                Steps += "D"; IsDownloaded = true;
                return new Outcome {ResultCode=DownloadCode};
            }
            public Outcome Install()
            {
                if (Updates.Count != 1 || Updates[0] != this || !IsDownloaded || AllowSourcePrompts) throw new Exception("Install safeguards");
                Steps += "I";
                return new Outcome {ResultCode=InstallCode, RebootRequired=true};
            }
            public bool Run(bool allow = true, int revision = 20)
            {
                return WindowsUpdates.InstallOne(Key, revision, message => {}, offer =>
                {
                    Steps += "C";
                    if (offer.Id != Key || offer.Version != "2.10.11.123" || offer.Optional != (DeploymentAction == 4) || offer.Date != "02.08.2026")
                        throw new Exception("Unexpected offer");
                    return allow;
                }, Create);
            }
        }

        internal sealed class Outcome
        {
            public int ResultCode;
            public int HResult { get { return ResultCode==2 ? 0 : unchecked((int)0x80240016); } }
            public bool RebootRequired;
            public Outcome GetUpdateResult(int index) { if (index != 0) throw new Exception(); return this; }
        }

        static void Blocked(Fake f, string title, int revision = 20, string expected = "")
        {
            try { f.Run(true,revision); }
            catch (InvalidOperationException) { Check(f.Steps == expected, title); return; }
            throw new Exception("Expected rejection: " + title);
        }

        static void Installation()
        {
            var ok = new Fake();
            Check(ok.Run() && ok.Steps == "CADI", "ordered confirm, license, download, install, reboot");
            var cached = new Fake {EulaAccepted = true, IsDownloaded = true, DeploymentAction = 1};
            Check(cached.Run() && cached.Steps == "CI", "cached package");
            var cancel = new Fake();
            try { cancel.Run(false); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { Check(cancel.Steps == "C", "cancel before license and download"); }
            var late = new Fake();
            try
            {
                WindowsUpdates.InstallOne(late.Key,20,s=>{},p=>true,late.Create,()=>{throw new OperationCanceledException();});
                throw new Exception("Install after late cancellation");
            }
            catch(OperationCanceledException) { Check(late.Steps=="AD","stop after WUA download, before installation"); }
            string id = "V"+new string('A',64);
            Check(QueueView.Valid(new[]{"--batch",id}),"valid opaque queue selection");
            Check(!QueueView.Valid(new[]{"--batch",id,id}),"repeated selection");
            Check(!QueueView.Valid(new[]{"--batch",id,"C:\\tmp\\setup.exe"}),"batch refuses local executable");
            Check(!QueueView.Valid(new[]{"--batch","https://www.amd.com/a.exe"}),"batch refuses external URL");
            Blocked(new Fake { IsHidden = true }, "hidden");
            Blocked(new Fake { IsInstalled = true }, "installed");
            Blocked(new Fake { DeploymentAction = 2 }, "uninstall");
            Blocked(new Fake { Type = 1 }, "software");
            Blocked(new Fake { IsBusy = true }, "busy");
            Blocked(new Fake { EulaText = "" }, "empty license");
            Blocked(new Fake { RebootRequired = true }, "restart pending");
            Blocked(new Fake(), "wrong revision", 21);
            Blocked(new Fake { SearchCode = 3 }, "partial search");
            Blocked(new Fake { DownloadCode = 4 }, "failed download", 20, "CAD");
            Blocked(new Fake { InstallCode = 3 }, "partial installation", 20, "CADI");
        }

        static void Protection()
        {
            var d = Local("device");
            string key = Recovery.Token(d), recordId = Guid.NewGuid().ToString("D");
            Check(Recovery.ValidCommand(new[]{"--inf",key}),"local INF selector");
            Check(Recovery.ValidCommand(new[]{"--restore",key,recordId}),"backup selector");
            Check(Recovery.ValidCommand(new[]{"--rollback",key}),"windows rollback");
            Check(!Recovery.ValidCommand(new[]{"--inf",key,@"D:\file.inf"}),"refuse paths in elevated command");
            Check(!Recovery.ValidCommand(new[]{"--restore",key,"bad"}),"malformed record");
            Check(!Recovery.ValidCommand(new[]{"--rollback","device"}),"no raw device id");
            Check(Recovery.OlderOrSame(d,"1.0.0.0","03.03.2025"),"INF downgrade");
            var installFailed = DeviceDriver.ChangeError("Install", unchecked((int)0xCFFFFFFF));
            Check(installFailed.Message.Contains("0xCFFFFFFF") && installFailed.Message.Contains("setupapi.dev.log")
                && installFailed.Message.Contains("перезагрузите") && !installFailed.Message.Contains("Истекло"),
                "partial installation guidance without assuming a timeout");
            var timeout = DeviceDriver.ChangeError("Rollback",480);
            Check((int)timeout.Data["Win32Error"] == 480 && timeout.Message.Contains("Истекло")
                && timeout.Message.Contains("setupapi.dev.log"),"PnP query-remove timeout guidance");
            Check(!DeviceDriver.ChangeError("Install",5).Message.Contains("перезагрузите"),"access error does not imply a hang");
            Check(Recovery.OlderOrSame(d,"3.0.0.0","28.02.2025"),"older date");
            Check(!Recovery.OlderOrSame(d,"3.0.0.0","01.03.2025"),"upgrade");
            var now = Local("DEVICE");
            now.Inf = "TEST.INF";
            Check(Recovery.SameBinding(d,now),"unchanged active binding after staging, case insensitive");
            Check(!Recovery.SameBinding(d,Local("other")),"different device with the same driver");
            now.Version = "2.1.0.2";
            Check(!Recovery.SameBinding(d,now),"active version changed while staging");
            now = Local(d.Id);
            now.Inf = "oem2.inf";
            Check(!Recovery.SameBinding(d,now),"active INF changed while staging");
            now = Local(d.Id);
            now.Date = "02.03.2025";
            Check(!Recovery.SameBinding(d,now),"active date changed while staging");
            var r = new BackupRecord{DeviceId=d.Id,Version=d.Version,Date=d.Date,Inf=d.Inf};
            var fake = new Fake();
            string trace="";
            Func<Device,BackupRecord> save = current => { trace+="S"; return r; };
            Func<BackupRecord,string> verify = record => { trace+="V"; return "verified.inf"; };
            WindowsUpdates.InstallOne(fake.Key,20,s=>{},p=>{
                Recovery.SaveBeforeChange(new[]{d},s=>{},save,verify);
                Check(trace=="SV" && fake.Steps=="","verify before license/download");
                return true;
            },fake.Create);
            Check(fake.Steps=="ADI","download after successful backup");
            foreach (string failure in new[]{"write","integrity","device","version","missing","firmware","stale WMI"})
            {
                var test = new Fake();
                var target=Local("device");
                if(failure=="device") target.Id="other";
                if(failure=="version") target.Version="4.0.0.1";
                if(failure=="missing") target.Inf="";
                if(failure=="firmware") target.ClassName="Firmware";
                if(failure=="stale WMI") target.ActiveBinding=false;
                bool stopped=false;
                try
                {
                    WindowsUpdates.InstallOne(test.Key,20,s=>{},p=>{
                        Recovery.SaveBeforeChange(new[]{target},s=>{},
                            t=>{if(failure=="write")throw new IOException(); return r;},
                            b=>{if(failure=="integrity")throw new InvalidDataException();return "ok";});
                        return true;
                    },test.Create);
                }
                catch(IOException){stopped=true;}
                catch(InvalidDataException){stopped=true;}
                catch(InvalidOperationException){stopped=true;}
                Check(stopped && test.Steps=="","blocked before package change: " + failure);
            }
            trace="";
            var missing=Local("empty");
            missing.Inf=missing.Version="";
            missing.ErrorCode=28;
            missing.ActiveBinding=false;
            Recovery.SaveBeforeChange(new[]{missing},s=>{},save,verify);
            Check(trace=="","first install without a previous driver");
            now = Local(missing.Id);
            Check(!Recovery.SameBinding(missing,now),"another installer configured the device while staging");
            now.Inf = now.Version = "";
            now.ErrorCode = 28;
            now.ActiveBinding = false;
            Check(Recovery.SameBinding(missing,now),"still unconfigured after staging");
            now.ErrorCode = 22;
            Check(!Recovery.SameBinding(missing,now),"lost code 28 while still missing driver metadata");
            var link=new VendorResult{ Url="https://www.amd.com/en/support/" };
            Check(link.HasLink,"official host");
            foreach (string url in new[]{"https://www.amd.com.invalid/file","http://www.amd.com","file:///c:/path","https://user@www.honor.com/","https://www.amd.com:444/"})
            {
                link.Url=url;
                Check(!link.HasLink,"non-catalogue URI");
            }
            var history=(System.Windows.Window)Program.Load("Backups.xaml");
            Check(history.FindName("Restore")!=null && history.FindName("Verify")!=null,"recovery interface");
            history.Close();
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Program.Setup();
                ActiveBinding();
                Installation();
                Protection();
                passed += QueueChecks.Run();
                passed += OutcomeChecks.Run();
                passed += SafetyChecks.Run();
                passed += CatalogFreshnessChecks.Run();
                passed += WatchChecks.Run();
                passed += LicenseChecks.Run();
                passed += AppPackageChecks.Run();
                passed += DiskReviewChecks.Run();
                passed += CleanupChecks.Run();
                passed += ProcessChecks.Run();
                Matching();
#if DRIV_STRESS
                Console.WriteLine("Passed {0} regular checks.",passed);
                int catalog=CatalogStressChecks.Run();
                Console.WriteLine("Passed {0} catalog and scheduling stress checks.",catalog);
                passed+=catalog;
                int admin=AdminStressChecks.Run();
                Console.WriteLine("Passed {0} admin stress checks.",admin);
                passed+=admin;
                int drivers=DriverStressChecks.Run();
                Console.WriteLine("Passed {0} driver stress checks.",drivers);
                passed+=drivers;
                int backup=BackupStressChecks.Run();
                Console.WriteLine("Passed {0} backup stress checks.",backup);
                passed+=backup;
                int states=UpdateFaultChecks.Run();
                Console.WriteLine("Passed {0} Windows Update fault checks.",states);
                passed+=states;
                int transfer=TransferFaultChecks.Run();
                Console.WriteLine("Passed {0} download fault checks.",transfer);
                passed+=transfer;
#endif
                Console.WriteLine("Passed {0} checks. No system or network operations.", passed);
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}
