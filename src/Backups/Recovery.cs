using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace DriverScope
{
    internal static class Recovery
    {
        public static string Token(Device d)
        {
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(d.Id.ToUpperInvariant()))).Replace("-", "");
        }

        public static bool ValidCommand(string[] args)
        {
            Guid key;
            return args != null && args.Length >= 2 && args[1] != null && Regex.IsMatch(args[1], @"\A[A-F0-9]{64}\z") &&
                ((args.Length == 2 && (args[0] == "--rollback" || args[0] == "--inf")) ||
                 (args.Length == 3 && args[0] == "--restore" && Guid.TryParseExact(args[2],"D",out key) &&
                  key != Guid.Empty && args[2] == key.ToString("D")));
        }

        public static bool Firmware(Device d)
        {
            return String.Equals("Firmware",d.ClassName,StringComparison.OrdinalIgnoreCase);
        }

        internal static void SaveBeforeChange(IEnumerable<Device> devices, Action<string> status,
            Func<Device,BackupRecord> save, Func<BackupRecord,string> verify)
        {
            foreach (Device d in devices)
            {
                if (Firmware(d)) throw new InvalidOperationException("Резервная копия драйвера не сохраняет прошивку. Для прошивки используйте средства производителя.");
                if (!d.HasDriver && d.ErrorCode == 28) continue;
                if (String.IsNullOrWhiteSpace(d.Inf))
                    throw new InvalidOperationException("Windows не указала INF для " + d.Name + ". Без копии замена остановлена.");
                Version installed;
                if (!BatchEntry.DriverVersion(d.Version,out installed))
                    throw new InvalidOperationException("Для «" + d.Name + "» нет полной версии драйвера. Пригодность копии для восстановления не подтверждена.");
                // Identical WMI snapshots can both describe a previous driver.
                if (!d.ActiveBinding)
                    throw new InvalidOperationException("Windows не подтвердила активный INF и версию драйвера для «" + d.Name + "». Замена остановлена. Повторите поиск устройств.");
                status("Сохраняем и проверяем текущий пакет…\n" + d.Name);
                BackupRecord record = save(d);
                if (record == null || !String.Equals(d.Id,record.DeviceId,StringComparison.OrdinalIgnoreCase)
                    || record.Version != d.Version || record.Date != d.Date
                    || !String.Equals(record.Inf,d.Inf,StringComparison.OrdinalIgnoreCase) || String.IsNullOrWhiteSpace(verify(record)))
                    throw new InvalidDataException("Проверка резервной копии не пройдена. Замена остановлена.");
            }
        }

        public static void Protect(IEnumerable<Device> devices, Action<string> status)
        {
            SaveBeforeChange(devices, status, BackupStore.Save, BackupStore.Verify);
        }

        // The guest and desktop both enter through RunCore. The in-memory tests
        // provide all operations explicitly, with no native fallback.
        internal sealed class Services
        {
            public Func<ComputerSnapshot> Read;
            public Func<Device,BackupRecord> Save;
            public Func<BackupRecord,string> Verify;
            public Func<string,BackupRecord> Lookup;
            public Func<string,string,string> Published;
            public Func<string,bool> LocalFile;
            public Func<string,byte[]> Hash;
            public Func<string,string> Signer, Stage;
            public Func<string,IDriverTarget> Open;
        }

        static Device Find(string token, Services services)
        {
            var device = services.Read().Devices.SingleOrDefault(d => Token(d) == token);
            if (device == null) throw new InvalidOperationException("Устройство больше не подключено. Обновите список.");
            if (Firmware(device)) throw new InvalidOperationException("Восстановление прошивки через пакет драйвера недоступно.");
            return device;
        }

        internal static bool SameBinding(Device before, Device now)
        {
            // WMI can keep the old version and INF after an active binding is lost.
            return before!=null && now!=null && !String.IsNullOrWhiteSpace(before.Id)
                && before.ErrorCode == now.ErrorCode && before.ActiveBinding==now.ActiveBinding && before.Signed==now.Signed
                && String.Equals(before.Id,now.Id,StringComparison.OrdinalIgnoreCase)
                && String.Equals(before.ClassName,now.ClassName,StringComparison.OrdinalIgnoreCase)
                && String.Equals(before.Provider,now.Provider,StringComparison.OrdinalIgnoreCase)
                && String.Equals(before.Inf,now.Inf,StringComparison.OrdinalIgnoreCase)
                && before.Version == now.Version && before.Date == now.Date
                && SameIds(before.HardwareIds,now.HardwareIds) && SameIds(before.CompatibleIds,now.CompatibleIds)
                && (before.HasDriver || before.ErrorCode == 28);
        }

        static bool SameIds(string[] before,string[] now)
        {
            if (before==null || now==null) return before==now;
            return new HashSet<string>(before,StringComparer.OrdinalIgnoreCase).SetEquals(now);
        }

        static void CheckCurrent(Device d, string token, Services services)
        {
            if (!SameBinding(d,Find(token,services)))
                throw new InvalidOperationException("Состояние устройства или установленный драйвер изменились. Повторите проверку.");
        }

        static void SaveCurrent(Device d,string token,Action<string> status,Services services)
        {
            // Confirmation may have been open for minutes. Re-read just before
            // exporting so a replacement is never backed up under the old identity.
            SaveBeforeChange(new[]{d},status,current=>{
                CheckCurrent(current,token,services);
                return services.Save(current);
            },services.Verify);
        }

        internal static bool OlderOrSame(Device d, string version, string date)
        {
            Version current, next;
            DateTime oldDate, newDate;
            if (Version.TryParse(d.Version,out current) && Version.TryParse(version,out next) && next <= current) return true;
            return DateTime.TryParseExact(d.Date,"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out oldDate) &&
                DateTime.TryParseExact(date,"dd.MM.yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out newDate) && newDate < oldDate;
        }

        static bool Ask(Window owner, string title, string summary)
        {
            return owner.Dispatcher.Invoke(() => MessageBox.Show(owner,summary + "\n\nСохраните работу. После операции может потребоваться перезагрузка.\n\nПродолжить?",
                title + "   ·   driv",MessageBoxButton.YesNo, MessageBoxImage.Warning,MessageBoxResult.No) == MessageBoxResult.Yes);
        }

        public static bool Run(string[] args, Window owner, Action<string> status)
        {
            var handle = owner.Dispatcher.Invoke(() => new WindowInteropHelper(owner).Handle);
            return RunCore(args, handle, status, d => owner.Dispatcher.Invoke(() =>
            {
                var pick = new OpenFileDialog { Filter = "Драйвер Windows (*.inf)|*.inf", Title = "Выберите распакованный INF для " + d.Name, CheckFileExists = true };
                return pick.ShowDialog(owner) == true ? pick.FileName : null;
            }), (title,summary) => Ask(owner,title,summary));
        }

        internal static bool RunCore(string[] args, IntPtr handle, Action<string> status,
            Func<Device,string> pickInf, Func<string,string,bool> confirm)
        {
            if (!ValidCommand(args)) throw new ArgumentException("Неверная команда.");
            using (var identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("Для изменения драйвера требуются права администратора.");
            return Execute(args,handle,status,pickInf,confirm,new Services {
                Read=Inventory.ReadPresent, Save=BackupStore.Save, Verify=BackupStore.Verify,
                Lookup=key=>BackupStore.ReadAll().SingleOrDefault(r=>r.Key==key),
                Published=DeviceDriver.Published, Hash=DeviceDriver.Hash, Signer=DeviceDriver.VerifySignature,
                Stage=DeviceDriver.Stage, Open=id=>new DeviceDriver(id),
                LocalFile=path=>File.Exists(path) && new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Network
            });
        }

        internal static bool Execute(string[] args, IntPtr handle, Action<string> status,
            Func<Device,string> pickInf, Func<string,string,bool> confirm, Services services)
        {
            status("Проверяем устройство и текущий драйвер…");
            var d = Find(args[1],services);
            string prompt = d.Name + "\nСейчас установлено — " + Review.Show(d.Version) + "   ·   " + Review.Show(d.Date);
            prompt += d.ErrorCode == 28 && !d.HasDriver ? "\nДрайвера для резервной копии пока нет." : "\nСначала будет сохранена и проверена копия текущего пакета.";
            if (args[0] == "--rollback")
            {
                if (!d.HasDriver)
                    throw new InvalidOperationException("На устройстве нет установленного драйвера для отката.");
                if (!confirm("Откат средствами Windows",prompt + "\n\nWindows попробует вернуть предыдущий драйвер этого устройства. Если Windows не сохранила версию, используйте раздел «Резервные копии».")) throw new OperationCanceledException();
                SaveCurrent(d,args[1],status,services);
                status("Просим Windows вернуть предыдущий драйвер…");
                using (var target = services.Open(d.Id))
                {
                    CheckCurrent(d,args[1],services);
                    return target.Rollback(handle);
                }
            }

            BackupRecord record = null;
            bool restoring = args[0] == "--restore";
            string source, published = null;
            if (restoring)
            {
                status("Проверяем целостность выбранной копии…");
                record = services.Lookup(args[2]);
                if (record == null) throw new InvalidOperationException("Копия не найдена в этом профиле. Запустите восстановление в той же учётной записи Windows.");
                if (!String.Equals(record.DeviceId,d.Id,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Копия относится к другому экземпляру устройства.");
                source = services.Verify(record);
                published = services.Published(record.Inf,source);
            }
            else
            {
                source = pickInf(d);
                if (source == null) throw new OperationCanceledException();
                if (source.StartsWith(@"\\") || !source.EndsWith(".inf",StringComparison.OrdinalIgnoreCase)
                    || !services.LocalFile(source))
                    throw new InvalidOperationException("Выберите локальный файл INF из распакованного пакета.");
            }
            status("Проверяем подпись и совместимость с устройством…");
            string verified = published ?? source;
            // Different signed packages can share the signer, version and date.
            byte[] approvedInf = services.Hash(verified);
            string signer = services.Signer(verified);
            string version, date, provider, description;
            using (var preview = services.Open(d.Id))
            {
                preview.Select(verified);
                version = preview.Version; date = preview.Date; provider = preview.Provider; description=preview.Description;
                Version parsed;
                if (!BatchEntry.DriverVersion(version,out parsed))
                    throw new InvalidOperationException("В INF нет полной версии драйвера. Восстановление этого пакета не подтверждено.");
                if (restoring && (record.Version != version || (!String.IsNullOrEmpty(record.Date) && record.Date != date)))
                    throw new InvalidOperationException("Версия или дата внутри пакета не совпадает с записью о резервной копии.");
                if (!restoring && OlderOrSame(d, version, date))
                    throw new InvalidOperationException("У выбранного драйвера более ранняя дата или версия не выше установленной. Для отката используйте резервные копии.");
                if (restoring && d.Version == version && d.Date == date &&
                    String.Equals(d.Inf,record.Inf,StringComparison.OrdinalIgnoreCase) && published != null)
                    throw new InvalidOperationException("Этот драйвер уже установлен.");
                prompt += "\n\nВыбранный драйвер — " + description + "\n" + provider + "   ·   " + version + "   ·   " + date
                    + "\nПодпись — " + signer + "\nФайл — " + Path.GetFileName(source);
            }
            CheckCurrent(d,args[1],services);
            if (!confirm(restoring ? "Восстановить из копии" : "Установить из INF",prompt)) throw new OperationCanceledException();
            SaveCurrent(d,args[1],status,services);
            status("Подготавливаем проверенный пакет в Windows…");
            if (restoring) services.Verify(record);
            CheckCurrent(d,args[1],services);
            if (!approvedInf.SequenceEqual(services.Hash(verified)))
                throw new InvalidOperationException("После проверки файл INF изменился. Установка остановлена.");
            if (published==null && services.Signer(source)!=signer)
                throw new InvalidOperationException("Подпись пакета изменилась.");
            string inf = published ?? services.Stage(source);
            if (published == null && !approvedInf.SequenceEqual(services.Hash(inf)))
                throw new InvalidOperationException("INF в хранилище не совпадает с подтверждённым файлом. Установка остановлена.");
            if (services.Signer(inf) != signer) throw new InvalidOperationException("Подпись пакета изменилась.");
            // Staging publishes a candidate. Check the original active binding again
            // before opening the installation handle in case another installer ran.
            CheckCurrent(d,args[1],services);
            using (var target = services.Open(d.Id))
            {
                target.Select(inf);
                status("Устанавливаем выбранный драйвер…");
                CheckCurrent(d,args[1],services);
                if (target.Version != version || target.Date != date || target.Provider != provider ||
                    target.Description!=description || !approvedInf.SequenceEqual(services.Hash(inf)) ||
                    services.Signer(inf)!=signer)
                    throw new InvalidOperationException("После проверки пакет изменился. Установка остановлена.");
                return target.Install(handle);
            }
        }
    }
}
