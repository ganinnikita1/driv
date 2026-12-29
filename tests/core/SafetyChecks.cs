using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml;

namespace DriverScope
{
    // Exercise changes between confirmation and installation using fake WUA
    // objects, in-memory XML and snapshots. No driver handles or live backups.
    internal static class SafetyChecks
    {
        static int passed;
        static void Check(bool success, string title)
        {
            if (!success) throw new Exception("FAIL: " + title);
            ++passed;
        }

        static void Expect<T>(Action action, string title) where T : Exception
        {
            try { action(); }
            catch (T) { ++passed; return; }
            throw new Exception("FAIL: expected " + typeof(T).Name + " for " + title);
        }

        static void ChangedUpdate(string title, Action<Checks.Fake> change)
        {
            var service = new Checks.Fake();
            Expect<InvalidOperationException>(() => WindowsUpdates.InstallOne(service.Key, 20, s => {}, offer => true,
                service.Create, () => change(service)), title);
            Check(service.Steps == "AD", "downloaded but never installed after " + title);
        }

        static void Updates()
        {
            ChangedUpdate("concurrent installation", w => w.IsBusy = true);
            ChangedUpdate("system reboot pending", w => w.RebootRequired = true);
            ChangedUpdate("installer reboot pending", w => w.RebootRequiredBeforeInstallation = true);
            ChangedUpdate("package hidden", w => w.IsHidden = true);
            ChangedUpdate("already installed", w => w.IsInstalled = true);
            ChangedUpdate("download no longer available", w => w.IsDownloaded = false);
            ChangedUpdate("deployment switched to removal", w => w.DeploymentAction = 2);
            ChangedUpdate("package identity changed", w => w.Key = Guid.NewGuid());
            var service = new Checks.Fake();
            Expect<InvalidOperationException>(() => WindowsUpdates.InstallOne(service.Key, 20, s => {}, offer =>
            {
                service.RebootRequired = true;
                return true;
            }, service.Create), "reboot requested while waiting for consent");
            Check(service.Steps == "", "no license or download when reboot requested during consent");

            // Cancel during the UI progress callback immediately preceding a WUA call.
            foreach (string phase in new[] {"search","accept","download","install"})
            using (var stop = new CancellationTokenSource())
            {
                var fake = new Checks.Fake();
                bool deviceChecked = false;
                Expect<OperationCanceledException>(() => WindowsUpdates.InstallOne(fake.Key, 20, s =>
                {
                    if (phase == "search" || (phase == "download" && fake.Steps == "A") ||
                        (phase == "install" && deviceChecked)) stop.Cancel();
                }, offer =>
                {
                    if (phase == "accept") stop.Cancel();
                    return true;
                }, fake.Create, () => deviceChecked = true, stop.Token), "cancel before " + phase);
                Check(fake.Steps == (phase == "install" ? "AD" : phase == "download" ? "A" : ""),
                    "no extra WUA calls after cancellation before " + phase);
            }
        }

        static Device Device()
        {
            return new Device { Name = "Wi-Fi", Id = @"PCI\EXAMPLE\1", ClassName = "Net", Provider = "Vendor",
                Inf = "oem1.inf", Version = "2.0.0.1", Date = "29.02.2024", ActiveBinding = true };
        }

        static void RecoveryGate()
        {
            var original = Device();
            string token = Recovery.Token(original);
            Check(!Recovery.ValidCommand(null) && !Recovery.ValidCommand(new[]{"--rollback",null}), "missing recovery command");
            Check(!Recovery.ValidCommand(new[]{"--restore",token,Guid.Empty.ToString("D")}), "empty backup key");
            Check(!Recovery.ValidCommand(new[]{"--restore",token,Guid.NewGuid().ToString("D")+" "}), "noncanonical backup key");
            Check(!Recovery.ValidCommand(new[]{"--rollback",token+"\n"}), "extra data after token");
            var now = Device();
            now.Id = now.Id.ToLowerInvariant();
            Check(Recovery.Token(now) == token && Recovery.SameBinding(original,now), "case-insensitive recovery ID");
            now.ErrorCode = 22;
            Check(!Recovery.SameBinding(original,now), "device disabled while preparing rollback");
            now = Device();
            now.ClassName = "Firmware";
            Check(!Recovery.SameBinding(original,now), "PnP class changed before change");
            now = Device();
            now.Provider = "Different";
            Check(!Recovery.SameBinding(original,now), "provider changed before rollback");
            var absent = DeviceDriver.RollbackError(259);
            Check(absent is InvalidOperationException && (int)absent.Data["Win32Error"] == 259 &&
                absent.Message.Contains("Резервные копии"), "no prior driver offers backup recovery");
            Check(DeviceDriver.RollbackError(1223) is OperationCanceledException, "cancel native rollback");
            Check((int)DeviceDriver.RollbackError(5).Data["Win32Error"] == 5, "rollback preserves Windows errors");
            foreach (string value in new[] {"0.0.0.0","1.2.3","1.2.3.65535","+1.2.3.4"})
            {
                var invalid = Device();
                invalid.Version = value;
                Expect<InvalidOperationException>(() => Recovery.SaveBeforeChange(new[]{invalid}, s => {},
                    d => {throw new Exception("unexpected backup for " + value);}, r => ""), "invalid installed version " + value);
            }
            var record = Record();
            Expect<InvalidDataException>(() => Recovery.SaveBeforeChange(new[]{original}, s => {}, d => record, r => " "),
                "integrity verifier returned no file");
            record.Date = "01.03.2024";
            Expect<InvalidDataException>(() => Recovery.SaveBeforeChange(new[]{original}, s => {}, d => record,
                r => {throw new Exception("verified stale backup");}), "backup date is stale");
        }

        static BackupRecord Record()
        {
            var d = Device();
            return new BackupRecord { Name = "Адаптер & \"Wi-Fi\"", DeviceId = d.Id, Provider = d.Provider,
                Version = d.Version, Inf = d.Inf, OriginalInf = "driver.inf", Date = d.Date, Key = Guid.NewGuid().ToString("D"),
                Created = new DateTime(2025, 5, 12, 12, 0, 0, DateTimeKind.Local), Digest = new string('b', 64) };
        }

        static BackupRecord RoundTrip(BackupRecord record, string key)
        {
            using (var stream = new MemoryStream())
            {
                BackupStore.WriteManifest(stream,record);
                stream.Position = 0;
                return BackupStore.ReadManifest(stream,key);
            }
        }

        static void Backups()
        {
            var r = Record();
            var copy = RoundTrip(r,r.Key);
            Check(copy.DeviceId == r.DeviceId && copy.Name == r.Name && copy.Key == r.Key && copy.Created == r.Created &&
                copy.Date == r.Date && copy.Provider == r.Provider && copy.Version == r.Version && copy.Inf == r.Inf &&
                copy.OriginalInf == r.OriginalInf && copy.Digest == r.Digest, "round trip Unicode backup manifest");
            Expect<InvalidDataException>(() => RoundTrip(r,Guid.NewGuid().ToString("D")), "different backup key");
            foreach (string name in new[] { @"..\driver.inf", @"c:\driver.inf", "CON.inf", "COM1.inf", "driver.inf.exe", ".inf" })
            {
                r.OriginalInf = name;
                Expect<InvalidDataException>(() => RoundTrip(r,r.Key), "invalid original INF " + name);
            }
            r = Record();
            r.Inf = @"folder\oem1.inf";
            Expect<InvalidDataException>(() => RoundTrip(r,r.Key), "invalid published INF");
            r = Record();
            r.Digest = new string('a',63);
            Expect<InvalidDataException>(() => RoundTrip(r,r.Key), "truncated package digest");
            r = Record();
            r.DeviceId = "  ";
            Expect<InvalidDataException>(() => RoundTrip(r,r.Key), "missing instance ID");
            r = Record();
            r.Name = new string('a',66000);
            Expect<XmlException>(() => RoundTrip(r,r.Key), "oversized manifest");
            using (var input = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE x><x/>")))
                Expect<XmlException>(() => BackupStore.ReadManifest(input,r.Key), "manifest DTD refused");
        }

        public static int Run()
        {
            passed = 0;
            Backups();
            RecoveryGate();
            Updates();
            return passed;
        }
    }
}
