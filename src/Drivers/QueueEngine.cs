using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    // Both installation paths take this lock on the WPF dispatcher thread.
    internal sealed class InstallationLock : IDisposable
    {
        // A Windows mutex is reentrant on its owner thread. A nested dispatcher
        // call must not start a second installation on that same thread.
        [ThreadStatic] static bool entered;
        readonly Mutex gate;
        bool released;
        public InstallationLock()
        {
            if (entered) throw new InvalidOperationException("В driv уже выполняется установка.");
            gate=new Mutex(false,@"Global\DriverScope.Installer.3");
            bool acquired;
            try { acquired=gate.WaitOne(0); } catch(AbandonedMutexException){ acquired=true; }
            if (!acquired)
            {
                gate.Dispose();
                throw new InvalidOperationException("В другом окне driv уже выполняется установка.");
            }
            entered=true;
        }
        public void Dispose()
        {
            if (released) return;
            gate.ReleaseMutex();
            released=true;
            entered=false;
            gate.Dispose();
        }
    }

    internal sealed class QueueEngine
    {
        readonly CancellationToken cancel;
        readonly Action<string> status;
        readonly Action<long,long> progress;

        public QueueEngine(CancellationToken cancel, Action<string> status, Action<long,long> progress)
        {
            this.cancel=cancel;
            this.status=status;
            this.progress=progress;
        }

        public Task<List<BatchEntry>> Resolve(string[] ids)
        {
            using (var user=WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("Для установки требуются права администратора.");
            return ResolveReads(ids,Inventory.Read,()=>WindowsUpdates.Search(null),pc=>CatalogSearch.Collect(pc,true),
                TimeSpan.FromMinutes(10),TimeSpan.FromMinutes(20));
        }

        // Only abandon read-only queries before confirmation. Installing a driver
        // must continue to hold the installation lock until Windows or the EXE exits.
        internal async Task<List<BatchEntry>> ResolveReads(string[] ids,Func<ComputerSnapshot> read,
            Func<List<DriverOffer>> windows,Func<ComputerSnapshot,List<VendorResult>> catalog,
            TimeSpan localTimeout,TimeSpan networkTimeout)
        {
            cancel.ThrowIfCancellationRequested();
            status("Проверяем состав компьютера…");
            var snapshot=await new ScanQuery<ComputerSnapshot>().Run(read,localTimeout,"Опрос устройств",cancel);
            cancel.ThrowIfCancellationRequested();
            status("Повторно сверяем выбранные версии с официальными источниками…");
            var w=ids.Any(x=>x[0]=='W') ? new ScanQuery<List<DriverOffer>>().Run(windows,networkTimeout,"Поиск Windows Update",cancel)
                : Task.FromResult(new List<DriverOffer>());
            var c=ids.Any(x=>x[0]=='V') ? new ScanQuery<List<VendorResult>>().Run(()=>catalog(snapshot),networkTimeout,"Поиск в каталоге",cancel)
                : Task.FromResult(new List<VendorResult>());
            // The user can stop a pending query after the other source has failed.
            // Keep this a pre-confirmation cancellation, not an installation error.
            try { await Task.WhenAll(w,c); }
            catch { cancel.ThrowIfCancellationRequested(); throw; }
            cancel.ThrowIfCancellationRequested();
            var plan=BatchEntry.Plan(snapshot,w.Result.Select(o=>new Review(snapshot,o)).ToList(),c.Result);
            cancel.ThrowIfCancellationRequested();
            var chosen=plan.Where(e=>ids.Contains(e.Id)).ToList();
            if (chosen.Count!=ids.Length || !BatchEntry.Consistent(chosen))
                throw new InvalidOperationException("Состав устройств или предложение изменились. Проверьте обновления заново.");
            return chosen;
        }

        static void Validate(BatchEntry expected, BatchEntry current)
        {
            if (!current.Available || current.Id!=expected.Id)
                throw new InvalidOperationException("Устройство или версия изменились. Обновите список.");
        }

        static string StageDirectory()
        {
            // Do not execute anything from a per-user downloads folder or a caller-provided path.
            var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (String.IsNullOrEmpty(root) || !Directory.Exists(root) || (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Недоступен системный каталог программ.");
            var folder=Path.Combine(root,"driv-"+Guid.NewGuid().ToString("N"));
            var security=new DirectorySecurity();
            security.SetAccessRuleProtection(true,false);
            var admin=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
            security.SetOwner(admin);
            foreach (var sid in new[]{admin,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
                security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            if (Directory.Exists(folder)) throw new IOException("Путь установщика уже занят.");
            Directory.CreateDirectory(folder,security);
            if ((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0 ||
                !Directory.GetAccessControl(folder).AreAccessRulesProtected)
                throw new IOException("Не удалось защитить каталог установки.");
            return folder;
        }

        internal static string Switches(string kind)
        {
            switch(kind)
            {
                case "amd-exe": return "-install";
                case "nvidia-exe": return "-s -n Display.Driver";
                case "intel-exe": return "";
                default: throw new InvalidOperationException("Нет поддерживаемого метода установки.");
            }
        }

        internal static bool ExitStatus(string kind,int code)
        {
            if (kind!="nvidia-exe" && kind!="amd-exe" && kind!="intel-exe")
                throw new InvalidOperationException("Неизвестный тип установщика.");
            if (code==0) return false;
            // NVIDIA documents only 0 and 1 as successful exits, not MSI codes.
            if (kind=="nvidia-exe" ? code==1 : code==3010 || code==1641) return true;
            if (code==1602 || code==1223) throw new OperationCanceledException();
            if (kind=="amd-exe" && code==173)
                throw new InvalidOperationException("Установщик AMD не обнаружил видеокарту AMD (код 173).");
            if (kind=="amd-exe" && (code==174 || code==175 || code==182))
                throw new InvalidOperationException("Пакет AMD не поддерживает эту видеокарту или конфигурацию (код " + code + ").");
            string value=code.ToString()+(code<0 ? " (0x"+code.ToString("X8")+")" : "");
            throw new InvalidOperationException("Установщик вернул код " + value + ". Проверьте состояние устройства.");
        }

        internal static bool Confirmed(BatchEntry item,Device now)
        {
            if (item==null || !item.Available || item.Vendor==null || item.Devices.Count!=1 || now==null ||
                now.ErrorCode!=0 || now.Signed!=true || DeviceDriver.SystemInf(now.Inf)==null ||
                !String.Equals(now.Id,item.Devices[0].Id,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(now.ClassName,item.Devices[0].ClassName,StringComparison.OrdinalIgnoreCase)) return false;
            Version before,after;
            if (!BatchEntry.DriverVersion(item.Devices[0].Version,out before) ||
                !BatchEntry.DriverVersion(now.Version,out after) || after<=before) return false;
            var vendor=item.Vendor;
            string provider;
            Support.ForDevice(now.Provider,null,out provider);
            if (provider!=vendor.Brand) return false;
            if ((vendor.Kind=="amd-exe" || vendor.Kind=="nvidia-exe") && !BatchEntry.MatchesGpu(now,vendor.Brand)) return false;
            if (vendor.Kind=="nvidia-exe")
                return !String.IsNullOrEmpty(vendor.Version) && after.Build>=10 && after.Build<20 && after.Revision>=0 && after.Revision<10000 &&
                    ((after.Build%10)*10000+after.Revision).ToString()==vendor.Version.Replace(".","");
            if (!String.IsNullOrEmpty(vendor.NativeVersion))
            {
                Version expected;
                return BatchEntry.DriverVersion(vendor.NativeVersion,out expected) && after==expected;
            }
            if (!String.IsNullOrEmpty(vendor.NativeFloor) && !String.IsNullOrEmpty(vendor.NativeChoices))
            {
                Version floor;
                return BatchEntry.DriverVersion(vendor.NativeFloor,out floor) && after>=floor &&
                    vendor.NativeChoices.Split('|').Any(value=>{ Version option; return BatchEntry.DriverVersion(value,out option) && option==after; });
            }
            return false;
        }

        // A successful WUA operation does not by itself identify the active driver.
        // Automatic batches have an exact hardware ID, version and calendar date.
        internal static bool FinishWindows(BatchEntry item,bool reboot,Func<ComputerSnapshot> read,Action<string> progress,
            Func<string,bool?> verify)
        {
            if (reboot) return true;
            progress("Сверяем активные драйверы с предложением Windows Update…");
            var snapshot=read();
            var offer=item.Windows.Offer;
            Version expected;
            if (!item.Available || item.Devices.Count==0 || !BatchEntry.DriverVersion(offer.Version,out expected))
                throw new InvalidOperationException("Не удалось определить ожидаемую версию драйвера.");
            var signed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var before in item.Devices)
            {
                var matches=snapshot.Devices.Where(d=>String.Equals(d.Id,before.Id,StringComparison.OrdinalIgnoreCase)).ToList();
                var now=matches.Count==1 ? matches[0] : null;
                Version actual;
                if (now==null || !now.ActiveBinding || now.ErrorCode!=0 || now.Signed!=true || DeviceDriver.SystemInf(now.Inf)==null ||
                    !String.Equals(now.ClassName,before.ClassName,StringComparison.OrdinalIgnoreCase) ||
                    now.HardwareIds==null || !now.HardwareIds.Any(id=>id!=null &&
                        String.Equals(id.Trim(),offer.HardwareId.Trim(),StringComparison.OrdinalIgnoreCase)) ||
                    !BatchEntry.DriverVersion(now.Version,out actual) || actual!=expected || now.Date!=offer.Date ||
                    (signed.Add(now.Inf) && verify(now.Inf)!=true))
                    throw new InvalidOperationException("Windows Update завершил операцию, но активный драйвер для «" +
                        before.Name + "» не подтверждён. Ожидалась версия " + offer.Version +
                        ". Проверьте устройство и повторите поиск после перезагрузки.");
            }
            return false;
        }

        public bool Install(BatchEntry item)
        {
            cancel.ThrowIfCancellationRequested();
            if (item.Windows!=null)
            {
                var old=item.Windows.Offer;
                bool pending=WindowsUpdates.Install(old.Id,old.Revision,status,fresh=>
                {
                    cancel.ThrowIfCancellationRequested();
                    var actual = new BatchEntry(new Review(Inventory.Read(),fresh));
                    Validate(item,actual);
                    Recovery.Protect(actual.Devices,status);
                    cancel.ThrowIfCancellationRequested();
                    return true;
                },()=>
                {
                    cancel.ThrowIfCancellationRequested();
                    Validate(item,new BatchEntry(new Review(Inventory.Read(),old)));
                    cancel.ThrowIfCancellationRequested();
                },cancel);
                return FinishWindows(item,pending,Inventory.Read,status,Inventory.VerifyBinding);
            }

            var vendor=item.Vendor;
            string args=Switches(vendor.Kind);
            Validate(item,new BatchEntry(Inventory.Read(),vendor));
            var folder=StageDirectory();
            string path=Path.Combine(folder,"DriverPackage.exe");
            try
            {
                status("Скачиваем пакет " + vendor.Brand + " и проверяем подпись…");
                string signer=PackageDownload.Fetch(vendor.Brand,vendor.DownloadUrl,vendor.SHA256,path,progress,cancel,vendor.Url);
                cancel.ThrowIfCancellationRequested();
                status("Подпись проверена. " + signer + "\nПроверяем подключённые устройства…");
                var pc=Inventory.Read();
                Validate(item,new BatchEntry(pc,vendor));
                var devices=pc.Devices.Where(d=>!Recovery.Firmware(d) &&
                    (String.Equals(d.Id,vendor.DeviceId,StringComparison.OrdinalIgnoreCase) ||
                    (d.HasDriver && BatchEntry.IsBrand(d,vendor.Brand)))).ToList();
                foreach(var device in devices)
                {
                    cancel.ThrowIfCancellationRequested();
                    Recovery.Protect(new[]{device},status);
                }
                var refreshed=Inventory.Read();
                Validate(item,new BatchEntry(refreshed,vendor));
                foreach(var d in refreshed.Devices.Where(d=>!Recovery.Firmware(d) && d.HasDriver && BatchEntry.IsBrand(d,vendor.Brand)))
                    if (!devices.Any(old=>Recovery.SameBinding(old,d)))
                        throw new InvalidOperationException("Изменился состав оборудования. Повторите поиск.");
                cancel.ThrowIfCancellationRequested();
                status("Запускаем установщик " + vendor.Brand + ". Завершите действия в его окне, если оно откроется.");
                var start=new ProcessStartInfo(path,args){UseShellExecute=false,WorkingDirectory=folder};
                bool reboot;
                using (var guard=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if (PackageDownload.Verify(vendor.Brand,path,vendor.SHA256)!=signer)
                        throw new InvalidDataException("Издатель установщика изменился.");
                    cancel.ThrowIfCancellationRequested();
                    using (var process=Process.Start(start))
                    {
                        if (process==null) throw new InvalidOperationException("Windows не запустила установщик.");
                        process.WaitForExit();
                        reboot=ExitStatus(vendor.Kind,process.ExitCode);
                    }
                }
                if (reboot) return true;
                status("Сверяем установленный драйвер с данными Windows…");
                var now=Inventory.Read().Devices.FirstOrDefault(d=>String.Equals(d.Id,vendor.DeviceId,StringComparison.OrdinalIgnoreCase));
                if (!Confirmed(item,now) || !now.ActiveBinding || Inventory.VerifyBinding(now.Inf)!=true)
                    throw new InvalidOperationException("Установка не подтверждена. До запуска — " + item.Devices[0].Version +
                        ". После — " + (now==null ? "устройство отсутствует" : Review.Show(now.Version) + (now.ErrorCode==0 ? "" : " (код " + now.ErrorCode + ")")) +
                        ". Проверьте устройство и повторите поиск после перезагрузки.");
                return false;
            }
            finally
            {
                // Remove only our own download. An OEM bootstrapper may leave other files.
                try { File.Delete(path); Directory.Delete(folder,false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
