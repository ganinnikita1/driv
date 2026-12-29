#if !DRIVERSCOPE_VM_TEST
#error Build the isolated x64 lab runner with its own build.ps1.
#endif
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace DriverScope
{
    // Not included in the desktop app. No user-supplied device IDs, paths or operations.
    internal static class GuestTest
    {
        const string Lab = @"C:\DSLab\";
        const string Original = Lab + @"old\netkvm.inf", Update = Lab + @"new\netkvm.inf";
        const string Recheck = Lab + "recheck.txt";
        const string Replay = Lab + "repeat-cycle.txt";
        static readonly Regex VirtioNet = new Regex(@"^PCI\\VEN_1AF4&DEV_(1000|1041)(?:&|\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static SerialPort serial;
        static string deviceId;

        static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }

        static void CheckGuest()
        {
            Require(Environment.Is64BitProcess &&
                String.Equals(AppDomain.CurrentDomain.BaseDirectory, Lab, StringComparison.OrdinalIgnoreCase),
                "Only the x64 runner in the disposable guest lab is allowed.");
            const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
            Require((string)Registry.GetValue(bios, "SystemManufacturer", "") == "QEMU" &&
                (string)Registry.GetValue(bios, "SystemProductName", "") == "DriverScopeLab",
                "Wrong SMBIOS manufacturer or product.");
            Require(File.ReadAllText(Lab + "vm-only.txt").Trim() == "DriverScope-QEMU-Lab-v1",
                "Wrong QEMU lab marker.");
            using (var user = WindowsIdentity.GetCurrent())
                Require(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator),
                    "The guest account is not elevated.");
        }

        static void Log(string text)
        {
            string line = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " " +
                text.Replace("\r", "").Replace("\n", " | ") + "\r\n";
            File.AppendAllText(Lab + (File.Exists(Replay) ? "repeat-cycle.log" : "result.log"), line, Utf8);
            Console.Write(line);
            if (serial == null) return;
            try { serial.Write(line); }
            catch (Exception ex)
            {
                serial = null;
                Log("COM1 write failed: " + ex.Message);
            }
        }

        static bool TestAdapter(Device d)
        {
            return VirtioNet.IsMatch(d.Id) && d.HardwareIds.Any(s => VirtioNet.IsMatch(s)) &&
                d.HardwareIds.Concat(d.CompatibleIds).Any(s => s.IndexOf("CC_0200", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static Device Adapter()
        {
            var matches = Inventory.Read().Devices.Where(TestAdapter).ToArray();
            Require(matches.Length == 1, "Expected exactly one PCI virtio Ethernet test adapter.");
            var d = matches[0];
            Require(deviceId == null || d.Id == deviceId, "The test adapter changed.");
            return d;
        }

        static string Describe(Device d)
        {
            return d.Id + " version=" + d.Version + " date=" + d.Date + " inf=" + d.Inf +
                " provider=" + d.Provider + " class=" + d.ClassName + " signed=" + d.Signed + " error=" + d.ErrorCode;
        }

        static string Expected(string inf)
        {
            string signer = DeviceDriver.VerifySignature(inf);
            using (var driver = new DeviceDriver(deviceId))
            {
                driver.Select(inf);
                Log("PACKAGE " + inf + " version=" + driver.Version + " date=" + driver.Date +
                    " provider=" + driver.Provider + " signer=" + signer);
                return driver.Version;
            }
        }

        static Device VerifyInstalled(string label, string version, string source)
        {
            var elapsed = Stopwatch.StartNew();
            string previous = null;
            byte[] expectedSys = DeviceDriver.Hash(Path.Combine(Path.GetDirectoryName(source), "netkvm.sys"));
            do
            {
                var d = Adapter();
                string state = Describe(d);
                // Windows 11 uses DIRID 13 (run from DriverStore) instead of
                // DIRID 12 on Server 2022. Check the actual service image.
                string installedSys = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\netkvm",
                    "ImagePath", "") as string ?? "").Trim('"');
                if (installedSys.StartsWith(@"\SystemRoot\",StringComparison.OrdinalIgnoreCase))
                    installedSys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), installedSys.Substring(12));
                if (installedSys.StartsWith(@"System32\",StringComparison.OrdinalIgnoreCase))
                    installedSys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), installedSys);
                if (installedSys.StartsWith(@"\??\",StringComparison.Ordinal)) installedSys=installedSys.Substring(4);
                Require(installedSys.Length==0 || (Path.GetFullPath(installedSys).StartsWith(Environment.SystemDirectory+@"\",StringComparison.OrdinalIgnoreCase)
                    && String.Equals(Path.GetFileName(installedSys),"netkvm.sys",StringComparison.OrdinalIgnoreCase)), "Unexpected service path.");
                bool matches = File.Exists(installedSys) && DeviceDriver.Hash(installedSys).SequenceEqual(expectedSys);
                bool running = false;
                if (matches)
                {
                    using (var service = new ServiceController("netkvm"))
                        running = service.Status == ServiceControllerStatus.Running;
                }
                state += " SYS=" + (matches ? "match" : "mismatch") + " service-running=" + running;
                if (state != previous) Log("OBSERVE " + label + " " + state);
                previous = state;
                if (matches && running && d.Version == version && d.ErrorCode == 0 && d.Signed == true &&
                    String.Equals(d.ClassName, "Net", StringComparison.OrdinalIgnoreCase) &&
                    DeviceDriver.Published(d.Inf, source) != null)
                {
                    Log("PASS " + label + " active=" + version + " published-INF=match PnP=0 signed=true netkvm=running SYS-SHA256=" +
                        BitConverter.ToString(expectedSys).Replace("-", ""));
                    return d;
                }
                Thread.Sleep(1500);
            } while (elapsed.Elapsed < TimeSpan.FromMinutes(2));
            throw new InvalidOperationException("Failed " + label + ", expected " + version + ", observed " + previous);
        }

        static BackupRecord VerifiedBackup(string version, string source, Device before = null)
        {
            var records = BackupStore.ReadAll().Where(r => r.DeviceId == deviceId && r.Version == version &&
                (before == null || (r.Inf == before.Inf && r.Date == before.Date))).ToArray();
            Require(records.Length > 0, "Missing backup for " + version);
            foreach (var record in records)
            {
                string inf = BackupStore.Verify(record);
                Require(File.ReadAllBytes(inf).SequenceEqual(File.ReadAllBytes(source)), "Backup INF mismatch.");
                foreach (string file in new[] {"netkvm.sys","netkvm.cat","netkvmp.exe"})
                    Require(DeviceDriver.Hash(Path.Combine(Path.GetDirectoryName(inf), file)).SequenceEqual(
                        DeviceDriver.Hash(Path.Combine(Path.GetDirectoryName(source), file))), "Backup mismatch: " + file);
                Log("PASS auto-backup version=" + record.Version + " key=" + record.Key + " sha256=" + record.Digest);
            }
            return records[0];
        }

        static void CheckWritable(Device d)
        {
            CheckGuest();
            Require(!File.Exists(Recheck), "Read-only lab mode.");
            Require(TestAdapter(d) && d.Id == deviceId, "Refusing device outside lab.");
        }

        static void ExpectBlocked(Device before, string label, string activeInf, bool tamper)
        {
            CheckWritable(before);
            string input = Original;
            if (tamper)
            {
                var scratch = Path.Combine(Lab, "preview-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratch);
                foreach (string file in Directory.GetFiles(Path.GetDirectoryName(Update)))
                    File.Copy(file, Path.Combine(scratch, Path.GetFileName(file)));
                input = Path.Combine(scratch, "netkvm.inf");
                File.SetAttributes(input, FileAttributes.Normal);
            }
            bool prompted = false, rejected = false;
            Log("START reject-" + label + " active=" + before.Version);
            try
            {
                Recovery.RunCore(new[] { "--inf", Recovery.Token(before) }, IntPtr.Zero, Log, d =>
                {
                    CheckWritable(d);
                    return input;
                }, (title, summary) =>
                {
                    prompted = true;
                    if (!tamper) return false; // Never approve same-version or older drivers.
                    CheckWritable(Adapter());
                    Require(input != Update && input != Original, "Expected disposable preview copy.");
                    File.AppendAllText(input, "\r\n; altered after preview\r\n", Encoding.ASCII);
                    Require(!DeviceDriver.Hash(input).SequenceEqual(DeviceDriver.Hash(Update)),
                        "Could not alter the disposable preview copy.");
                    return true;
                });
            }
            catch (InvalidOperationException ex)
            {
                string expected = tamper
                    ? "После проверки файл INF изменился. Установка остановлена."
                    : "У выбранного драйвера более ранняя дата или версия не выше установленной. Для отката используйте резервные копии.";
                if (ex.Message != expected || prompted != tamper) throw;
                rejected = true;
                Log("BLOCKED " + label + " prompted=" + prompted + " reason=" + ex.Message);
            }
            Require(rejected, "Unexpected acceptance of " + label);
            var after = VerifyInstalled("unchanged-after-" + label, before.Version, activeInf);
            Require(after.Inf == before.Inf && after.Date == before.Date, "Active package changed after rejection.");
        }

        const string Pending = Lab + "pending.txt";
        sealed class RestartNeeded : Exception { }

        static int ResumePoint()
        {
            if (!File.Exists(Pending)) return 0;
            string[] pending = File.ReadAllLines(Pending);
            int step;
            Require(pending.Length == 3 && pending[0] == deviceId, "Pending operation belongs to another device.");
            Require(Int32.TryParse(pending[1],out step) && step >= 1 && step <= 6, "Invalid pending step.");
            var savedAt = new DateTime(Int64.Parse(pending[2],CultureInfo.InvariantCulture),DateTimeKind.Utc);
            using (var query = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem"))
            using (var rows = query.Get())
            {
                var boot = ManagementDateTimeConverter.ToDateTime((string)rows.Cast<ManagementObject>().Single()["LastBootUpTime"]);
                Require(boot.ToUniversalTime() > savedAt, "Reboot the lab guest before resuming.");
            }
            Log("RESUME after reboot step=" + step);
            return step;
        }

        // Repeat the exact pre-installation path on a fresh lab NIC. A separate
        // marker enables this only in the crash investigation, never in the app.
        static void StressPreview(Device before)
        {
            if (!File.Exists(Lab + "stress.txt")) return;
            Require(File.ReadAllText(Lab + "stress.txt").Trim() == "DSLab-preview-10", "Invalid stress marker.");
            CheckWritable(before);
            for (int i = 1; i <= 10; i++)
            {
                bool visited = false, cancelled = false;
                Log("PREVIEW BEGIN " + i);
                try
                {
                    Recovery.RunCore(new[] { "--inf", Recovery.Token(before) }, IntPtr.Zero, Log, d =>
                    {
                        CheckWritable(d);
                        return Original;
                    }, (title, text) =>
                    {
                        Log("PREVIEW signature and device selection returned, inventory starting " + i);
                        var now = Adapter();
                        CheckWritable(now);
                        Require(!now.HasDriver && now.ErrorCode == 28 && now.Id == before.Id,
                            "Device changed during preview.");
                        visited = true;
                        return false;
                    });
                }
                catch (OperationCanceledException) { cancelled = true; }
                Require(visited && cancelled, "Failed to cancel after preflight.");
                Log("PREVIEW CANCELLED " + i);
            }
            Require(!BackupStore.ReadAll().Any(r => r.DeviceId == deviceId), "Unexpected backup before installation.");
            Log("PREVIEW PASS 10 checked, 10 cancelled, device unchanged");
        }

        static void Change(int step, Device before, string command, string input = null)
        {
            CheckWritable(before);
            var token = Recovery.Token(before);
            var args = command == "--restore" ? new[] {command, token, input} : new[] {command, token};
            Log("START " + command + " " + input + " from=" + before.Version);
            bool restart = Recovery.RunCore(args, IntPtr.Zero, Log, d =>
            {
                Require(command == "--inf" && (input == Original || input == Update) &&
                    TestAdapter(d) && d.Id == deviceId, "Unexpected INF request.");
                Log("LAB INF selected for preview step=" + step);
                return input;
            }, (title, summary) =>
            {
                Log("LAB entering confirmation, inventory starting step=" + step);
                var now = Adapter();
                CheckWritable(now);
                Require(now.Inf == before.Inf && now.Version == before.Version && now.ErrorCode == before.ErrorCode,
                    "Driver changed before confirmation.");
                Log("LAB CONFIRM " + title + " " + summary);
                return true;
            });
            Log("RETURN " + command + " reboot=" + restart);
            if (restart)
            {
                File.WriteAllLines(Pending,new[] { deviceId, step.ToString(CultureInfo.InvariantCulture),
                    DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) });
                Log("REBOOT REQUIRED step=" + step);
                throw new RestartNeeded();
            }
        }

        static void PrepareRestoreFromFiles(Device baseline, BackupRecord newer)
        {
            CheckWritable(baseline);
            string source = BackupStore.Verify(newer);
            Require(newer.DeviceId == deviceId && newer.Version != baseline.Version &&
                DeviceDriver.Hash(source).SequenceEqual(DeviceDriver.Hash(Update)),
                "Only the lab's own backed-up update may be staged again.");
            if (DeviceDriver.Published(newer.Inf,source) != null)
            {
                // Only an inactive copy in this disposable guest. No /force or /uninstall.
                Require(Regex.IsMatch(newer.Inf,@"\Aoem[0-9]+\.inf\z",RegexOptions.IgnoreCase) &&
                    !Inventory.Read().Devices.Any(d => String.Equals(d.Inf,newer.Inf,StringComparison.OrdinalIgnoreCase)),
                    "Refusing to remove a package in use.");
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe"),
                    "/delete-driver " + newer.Inf) { UseShellExecute = false, CreateNoWindow = true };
                using (var proc = Process.Start(start))
                {
                    proc.WaitForExit();
                    Require(proc.ExitCode == 0, "PnPUtil could not remove the inactive test update.");
                }
                Log("LAB removed inactive test package " + newer.Inf);
            }
            Require(DeviceDriver.Published(newer.Inf, source) == null, "Update is still published.");
            Log("PASS backup-file-source version=" + newer.Version + " published-INF=absent");
        }

        // Lab-only observation. This builds an in-memory WUA offer from the two
        // verified driver states. No Windows Update session or network is used.
        static bool postCheckPassed;
        static BatchEntry SimulatedOffer(Device before, Device current, string version)
        {
            string id=before.HardwareIds.First(s=>!String.IsNullOrEmpty(s) && VirtioNet.IsMatch(s) &&
                current.HardwareIds.Any(h=>String.Equals(h,s,StringComparison.OrdinalIgnoreCase)));
            var snapshot=new ComputerSnapshot {
                Devices=new[]{before}.ToList(), Disconnected=new Device[0].ToList()
            };
            var offer=new DriverOffer {
                Id=new Guid("bc375b1a-9dbb-41fd-953c-67233c4b1423"), Revision=1,
                Deployment=1, Title="LAB synthetic NetKVM offer", ClassName=current.ClassName,
                Model=current.Name, Manufacturer=current.Manufacturer, HardwareId=id,
                Version=version, Date=current.Date, Description="", Eula=""
            };
            var item=new BatchEntry(new Review(snapshot,offer));
            Require(item.Available && item.Devices.Count==1 && item.Devices[0]==before,
                "Synthetic offer failed preflight "+item.Block);
            return item;
        }

        static void CheckFinish(Device before,Device current)
        {
            try
            {
                Require(before!=null && current!=null && before.Id==deviceId && current.Id==deviceId &&
                    before.Version=="100.101.104.28400" && current.Version=="100.103.104.30200",
                    "Expected the actual adapter before and after the signed update.");
                var signature=Inventory.VerifyBinding(current.Inf);
                Log("POSTCHECK OBSERVE ActiveBinding="+current.ActiveBinding+" VerifyBinding="+
                    (signature.HasValue ? signature.Value.ToString() : "null")+" inf="+current.Inf+
                    " before="+before.Version+" current="+current.Version+" date="+current.Date);
                Require(current.Date=="22.07.2026","Expected the signed update's calendar date.");
                var item=SimulatedOffer(before,current,current.Version);
                Log("POSTCHECK virtual offer only, actual inventory, no WUA call");
                bool restart=QueueEngine.FinishWindows(item,false,Inventory.Read,Log,Inventory.VerifyBinding);
                Require(!restart && current.ActiveBinding && signature==true,"Active binding was not confirmed.");
                Log("POSTCHECK PASS FinishWindows expected="+current.Version+" active INF signature confirmed");

                const string wrong="100.103.104.30201";
                var mismatch=SimulatedOffer(before,current,wrong);
                bool blocked=false;
                try { QueueEngine.FinishWindows(mismatch,false,Inventory.Read,Log,Inventory.VerifyBinding); }
                catch (InvalidOperationException ex)
                {
                    if (!ex.Message.Contains("не подтверждён") || !ex.Message.Contains(wrong)) throw;
                    blocked=true;
                    Log("POSTCHECK BLOCKED expected="+wrong+" actual="+current.Version+" reason="+ex.Message);
                }
                Require(blocked,"Mismatching expected version accepted.");
                postCheckPassed=true;
                Log("POSTCHECK RESULT PASS");
            }
            catch(Exception ex)
            {
                // Continue the rollback and restore cycle even if this extra check fails.
                Log("POSTCHECK RESULT FAIL "+ex);
            }
        }

        static void Test()
        {
            var initial = Adapter();
            deviceId = initial.Id;
            Log("INITIAL " + Describe(initial));
            int step = ResumePoint();
            bool repeat = File.Exists(Replay);
            if (repeat)
            {
                Require(File.ReadAllText(Replay,Encoding.ASCII).Trim()=="driv-NetKVM-repeat-v4" &&
                    step==0 && !File.Exists(Pending) && !File.Exists(Recheck), "Invalid repeat marker or pending reboot.");
                Require(initial.ErrorCode==0 && initial.Signed==true &&
                    initial.Version=="100.101.104.28400", "Expected the original Windows 11 lab adapter.");
                Log("REPEAT existing baseline, preserving published driver packages");
                step=1;
            }
            if (step == 0)
            {
                Require(!initial.HasDriver && initial.ErrorCode == 28, "Use a fresh guest with an unconfigured virtio NIC.");
                Require(!BackupStore.ReadAll().Any(r => r.DeviceId == deviceId), "Expected a clean lab profile.");
            }
            string baseline = Expected(Original), update = Expected(Update);
            Require(Version.Parse(update) > Version.Parse(baseline), "Expected a newer update package.");
            if (repeat)
            {
                Require(baseline==initial.Version && update=="100.103.104.30200","Unexpected test set.");
                VerifiedBackup(baseline, Original, initial);
                VerifiedBackup(update, Update);
            }

            Device old = null, current = null;
            if (step == 0)
            {
                StressPreview(initial);
                Change(1,initial, "--inf", Original);
            }
            if (step <= 1)
            {
                old = VerifyInstalled("baseline", baseline, Original);
                ExpectBlocked(old, "same-version", Original, false);
                Change(2,old, "--inf", Update);
            }
            var saved = VerifiedBackup(baseline, Original, old);
            bool native = step != 6;
            if (step <= 2)
            {
                current = VerifyInstalled("update", update, Update);
                if (repeat) CheckFinish(old,current);
                ExpectBlocked(current, "downgrade", Update, false);
                try { Change(3,current, "--rollback"); }
                catch (InvalidOperationException ex)
                {
                    if (!Object.Equals(ex.Data["Win32Error"], 259)) throw;
                    native = false;
                    Log("UNAVAILABLE native-rollback Win32=259 ERROR_NO_MORE_ITEMS");
                }
            }
            var newer = VerifiedBackup(update, Update, current);
            if (native && step <= 3)
            {
                var rolledBack = VerifyInstalled("native-rollback", baseline, Original);
                if (!repeat) PrepareRestoreFromFiles(rolledBack, newer);
                Change(4,rolledBack, "--restore", newer.Key);
            }
            if (step <= 4)
            {
                current = VerifyInstalled(native ? "restore-update" : "unchanged-after-no-history", update, Update);
                Change(native ? 5 : 6,current, "--restore", saved.Key);
            }
            var final = VerifyInstalled("restore-baseline", baseline, Original);
            // Exercise the post-confirmation guard only after proving that the
            // successful update itself created the first baseline backup.
            ExpectBlocked(final, "modified-INF", Original, true);
            BackupStore.Verify(saved);
            BackupStore.Verify(newer);
            if (!repeat && File.Exists(Pending)) File.Delete(Pending);
            Log("RESULT PASS baseline=" + baseline + " update=" + update + " native=" +
                (native ? "PASS" : "UNAVAILABLE") + " backup-restore=PASS final=" + baseline);
        }

        static void VerifyAfterReboot()
        {
            Require(File.ReadAllText(Recheck, Encoding.ASCII).Trim() == "DriverScope-recheck-v1",
                "Invalid read-only marker.");
            Log("RECHECK read-only");
            deviceId = Adapter().Id;
            string baseline = Expected(Original), update = Expected(Update);
            Require(Version.Parse(update) > Version.Parse(baseline), "Expected distinct backup versions.");
            VerifyInstalled("post-reboot-baseline", baseline, Original);
            VerifiedBackup(baseline, Original);
            VerifiedBackup(update, Update);
            Log("RECHECK PASS active=" + baseline + " copies=" + baseline + "," + update);
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                Require(args.Length == 0, "Arguments are not allowed.");
                CheckGuest();
            }
            catch (Exception e) { Console.Error.WriteLine("REFUSED " + e.Message); return 2; }

            try
            {
                try
                {
                    var port = new SerialPort("COM1", 115200) { WriteTimeout = 5000, Encoding = Utf8 };
                    port.Open();
                    serial = port;
                }
                catch (Exception e) { Log("COM1 unavailable: " + e.Message); }
                Log("BEGIN DriverScopeLab QEMU x64 " + Environment.OSVersion + " app=" +
                    typeof(Recovery).Assembly.GetName().Version + " native-rollback=NO_UI");
                if (File.Exists(Recheck)) VerifyAfterReboot();
                else Test();
                if (File.Exists(Replay) && !postCheckPassed) return 3;
                return 0;
            }
            catch (RestartNeeded) { return 3010; }
            catch (Exception ex) { Log("RESULT FAIL " + ex); return 1; }
            finally { if (serial != null) serial.Dispose(); }
        }
    }
}
