using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DriverScope
{
    // Identifiers passed across the UAC boundary describe a selection, never an executable or its arguments.
    internal sealed class BatchEntry
    {
        internal const int Limit=128;
        // Only compare recognized setup class identifiers. WUA also supplies
        // translated class descriptions, which cannot be matched as identifiers.
        static readonly HashSet<string> SetupClasses=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Bluetooth","Camera","DiskDrive","Display","Extension","HDC","HIDClass","Image",
            "Keyboard","Monitor","Mouse","Media","Net","Printer","SCSIAdapter","System","USB","SoftwareComponent"
        };
        public Review Windows;
        public VendorResult Vendor;
        public List<Device> Devices;
        public string Id, Title, Summary, Block = "";
        public bool Available { get { return String.IsNullOrEmpty(Block); } }
        public bool Selected;
        public long Bytes { get { return Vendor == null ? Windows.Offer.Bytes : Vendor.DownloadBytes; } }
        public string Source { get { return Vendor != null ? Vendor.Brand + (Vendor.Direct ? "  ·  EXE" : "  ·  каталог") :
            Windows.Offer.Optional ? "Windows Update  ·  необязательный" : "Windows Update"; } }

        internal static string Hash(IEnumerable<string> fields)
        {
            using (var h = SHA256.Create())
            {
                string packed = String.Concat(fields.Select(s => (s ?? "").Length.ToString(CultureInfo.InvariantCulture) + ":" + s));
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(packed))).Replace("-","");
            }
        }

        static string CanonicalId(string value)
        {
            return (value ?? "").ToUpperInvariant();
        }

        static IEnumerable<string> IdSet(string[] values)
        {
            // Match Recovery.SameBinding's unordered, case-insensitive sets. Keep
            // missing arrays distinct from empty ones and frame both sets separately.
            if (values==null) { yield return "-1"; yield break; }
            var ids=values.Select(id=>id==null ? "" : "+"+CanonicalId(id))
                .Distinct(StringComparer.Ordinal).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            yield return ids.Length.ToString(CultureInfo.InvariantCulture);
            foreach (var id in ids) yield return id;
        }

        static IEnumerable<string> Snapshot(IEnumerable<Device> devices)
        {
            foreach (var d in devices.OrderBy(d=>d.Id,StringComparer.OrdinalIgnoreCase))
            {
                yield return CanonicalId(d.Id); yield return d.Inf; yield return d.Version; yield return d.Date;
                yield return d.ClassName; yield return d.Provider; yield return d.Manufacturer;
                yield return d.ErrorCode.ToString(CultureInfo.InvariantCulture);
                yield return d.Signed.HasValue ? d.Signed.Value.ToString() : "";
                yield return d.ActiveBinding.ToString();
                foreach (var id in IdSet(d.HardwareIds)) yield return id;
                foreach (var id in IdSet(d.CompatibleIds)) yield return id;
            }
        }

        // DriverVer uses four unsigned fields under 65535. A missing version can
        // appear as 0.0.0.0 and cannot establish a safe upgrade.
        internal static bool DriverVersion(string value,out Version version)
        {
            version=null;
            return value!=null && Regex.IsMatch(value,@"\A[0-9]{1,5}(?:\.[0-9]{1,5}){3}\z") &&
                Version.TryParse(value,out version) && version.Major<65535 && version.Minor<65535 &&
                version.Build<65535 && version.Revision<65535 &&
                (version.Major|version.Minor|version.Build|version.Revision)!=0;
        }

        public BatchEntry(Review match)
        {
            Windows=match; Title=match.Title; Devices=match.Devices;
            Summary=match.Target + "\n" + match.Summary;
            var offer=match.Offer;
            Block=match.Block;
            if (Available && (offer.Id==Guid.Empty || offer.Revision<=0))
                Block="Нет корректного идентификатора обновления Windows.";
            if (Available && (match.CompatibleOnly || Devices.Count==0))
                Block="Для массовой установки требуется точный ИД оборудования.";
            if (Available && (Devices.Any(d=>String.IsNullOrWhiteSpace(d.Id)) ||
                Devices.Select(d=>d.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Devices.Count))
                Block="Не удалось однозначно определить экземпляры устройств.";
            if (Available && SetupClasses.Contains(offer.ClassName) && Devices.Any(d=>SetupClasses.Contains(d.ClassName) &&
                !String.Equals(offer.ClassName,d.ClassName,StringComparison.OrdinalIgnoreCase)))
                Block="Класс пакета не совпадает с классом устройства. Проверьте драйвер отдельно.";
            if (Available && Devices.Any(d=>d.ErrorCode != 0 && d.ErrorCode != 28))
                Block="Сначала проверьте состояние устройства.";
            if (Available && Devices.Any(d=>!String.IsNullOrWhiteSpace(d.Version) && String.IsNullOrWhiteSpace(d.Inf)))
                Block="Недоступна резервная копия.";
            if (Available && !String.IsNullOrEmpty(match.Warning)) Block="Нужна индивидуальная проверка. " + match.Warning;
            Version parsed;
            if (Available && (!DriverVersion(offer.Version,out parsed) || Devices.Any(d=>!DriverVersion(d.Version,out parsed))))
                Block="Для массовой установки нужны полные версии драйвера и пакета.";
            Id="W"+Hash(new[]{offer.Id.ToString("D"),offer.Revision.ToString(CultureInfo.InvariantCulture),
                CanonicalId(offer.HardwareId),offer.ClassName,offer.Manufacturer,offer.Model,offer.Version,offer.Date,
                offer.Title,offer.Optional.ToString(),offer.Eula,offer.Deployment.ToString(CultureInfo.InvariantCulture),
                offer.BrowseOnly.ToString(),match.CompatibleOnly.ToString()}.Concat(Snapshot(Devices)));
        }

        public BatchEntry(ComputerSnapshot pc, VendorResult item)
        {
            Vendor=item; Title=item.Title;
            Devices=pc.Devices.Where(d=>!String.IsNullOrEmpty(item.DeviceId) &&
                String.Equals(d.Id,item.DeviceId,StringComparison.OrdinalIgnoreCase)).ToList();
            Block=CheckVendor(item,Devices.Count==1 ? Devices[0] : null);
            if (Available && item.Kind=="amd-exe" &&
                !item.DownloadUrl.Contains("-win10-win11-") &&
                !(pc.OS.Contains("Windows 11") && item.DownloadUrl.Contains("-win11-")) &&
                !(pc.OS.Contains("Windows 10") && item.DownloadUrl.Contains("-win10-")))
                Block="Пакет предназначен для другой версии Windows.";
            if (Available && pc.Devices.Count(d => String.Equals(d.ClassName,"Display",StringComparison.OrdinalIgnoreCase) &&
                (IsBrand(d,item.Brand) || MatchesGpu(d,item.Brand)))>1)
                Block="Обнаружено несколько видеоадаптеров этой марки. Сверьте комплект вручную.";
            Summary=item.Numbers;
            if (Available && !String.IsNullOrEmpty(item.NativeFloor))
                Summary+="\nВерсии драйвера в пакете — " + (!String.IsNullOrEmpty(item.NativeChoices) ? item.NativeChoices.Replace("|"," или ") : item.NativeFloor);
            else if (Available && !String.IsNullOrEmpty(item.NativeVersion)) Summary+="\nДрайвер в пакете " + item.NativeVersion;
            Id="V"+Hash(new[]{item.Brand,item.Kind,item.Title,item.Version,item.Date,item.DownloadUrl,item.SHA256,
                item.NativeVersion,item.NativeFloor,item.NativeChoices,CanonicalId(item.DeviceId)}.Concat(Snapshot(Devices)));
        }

        public static bool IsBrand(Device d,string expected)
        {
            string brand;
            Support.ForDevice(d.Provider,d.Manufacturer,out brand);
            return brand==expected;
        }

        // A provider or display name alone cannot identify a graphics adapter.
        // Check the PCI vendor and device pair in both the instance and hardware IDs.
        internal static bool MatchesGpu(Device d,string brand)
        {
            string vendor = brand=="AMD" ? "1002" : brand=="NVIDIA" ? "10DE" : null;
            if (vendor==null || d.HardwareIds==null || !String.Equals(d.ClassName,"Display",StringComparison.OrdinalIgnoreCase))
                return false;
            var pair = Regex.Match(d.Id ?? "",@"\APCI\\VEN_" + vendor + @"&DEV_[0-9A-F]{4}(?=&|\\)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return pair.Success && d.HardwareIds.Any(id => !String.IsNullOrEmpty(id) &&
                (String.Equals(id,pair.Value,StringComparison.OrdinalIgnoreCase) ||
                 id.StartsWith(pair.Value+"&",StringComparison.OrdinalIgnoreCase)));
        }

        static bool AmdVersions(VendorResult item,Version minimum)
        {
            if (!String.IsNullOrEmpty(item.NativeVersion)) return true;
            if (String.IsNullOrEmpty(item.NativeChoices)) return false;
            bool found=false;
            foreach (var value in item.NativeChoices.Split('|'))
            {
                Version option;
                if (!DriverVersion(value,out option) || option<minimum) return false;
                if (option==minimum) found=true;
            }
            return found;
        }

        public static string CheckVendor(VendorResult item,Device d)
        {
            if (item.Kind=="oem-pack") return "Комплект для развёртывания. Доступно скачивание без запуска.";
            if (!item.Package || !item.Direct || !item.HasLink)
                return "Требуется ручная проверка на сайте производителя.";
            if (d==null || d.ErrorCode!=0 || d.Version!=item.Current || String.IsNullOrWhiteSpace(d.Inf) || Recovery.Firmware(d))
                return "Нет точного совпадения с работающим устройством.";
            string url = item.DownloadUrl;
            bool display = String.Equals(d.ClassName,"Display",StringComparison.OrdinalIgnoreCase);
            Version current, next;
            if (!DriverVersion(d.Version,out current)) return "Неизвестна установленная версия.";
            string expected = !String.IsNullOrEmpty(item.NativeVersion) ? item.NativeVersion : item.NativeFloor;
            string brand;
            Support.ForDevice(d.Provider,d.Manufacturer,out brand);
            if (brand != item.Brand) return "Не совпадает производитель устройства.";
            if ((brand=="AMD" || brand=="NVIDIA") && !MatchesGpu(d,brand))
                return "PCI-идентификатор видеокарты не подтверждает совместимость с пакетом " + brand + ".";
            if (item.Kind=="nvidia-exe" && item.Brand=="NVIDIA" && display &&
                Regex.IsMatch(item.Version ?? "",@"\A[0-9]{3}\.[0-9]{2}\z") &&
                Regex.IsMatch(url,@"\Ahttps://(?:us|international)\.download\.nvidia\.com/Windows/(\d{3}\.\d{2})/\1-(?:(?:notebook|desktop)-)?win10-win11-64bit-international-dch-whql\.exe\z",RegexOptions.IgnoreCase) &&
                url.Contains("/"+item.Version+"/") && current.Major >= 20 && current.Build >= 10 && current.Build < 20 &&
                current.Revision >= 0 && current.Revision < 10000)
            {
                int installed = (current.Build%10)*10000 + current.Revision;
                int offered = Int32.Parse(item.Version.Replace(".",""),CultureInfo.InvariantCulture);
                return offered>installed ? "" : "Пакет не новее установленного драйвера NVIDIA.";
            }
            if (item.Kind=="amd-exe" && item.Brand=="AMD" && display &&
                Regex.IsMatch(url,@"\Ahttps://drivers\.amd\.com/drivers/whql-amd-software-adrenalin-edition-\d{1,3}\.\d{1,3}\.\d{1,3}-win(?:11|10|10-win11)-[a-z]\.exe\z",RegexOptions.IgnoreCase) &&
                url.Contains("-"+item.Version+"-") && DriverVersion(expected,out next) &&
                AmdVersions(item,next))
                return next>current ? "" : "Не подтверждено повышение версии драйвера AMD.";
            string prefix = display ? "gfx_win" : String.Equals(d.ClassName,"Net",StringComparison.OrdinalIgnoreCase) ? "WiFi" :
                String.Equals(d.ClassName,"Bluetooth",StringComparison.OrdinalIgnoreCase) ? "BT" : "";
            if (item.Kind=="intel-exe" && item.Brand=="Intel" && item.NativeVersion!="" && prefix!="" &&
                DriverVersion(item.NativeVersion,out next) &&
                Regex.IsMatch(url,@"\Ahttps://downloadmirror\.intel\.com/\d+/"+prefix+@"-?[A-Za-z0-9._-]+\.exe\z",RegexOptions.IgnoreCase))
                return next>current ? "" : "Версия уже установлена или выше предложенной.";
            return "Для этого пакета нет подтверждённой версии или способа автоматической установки.";
        }

        public bool Conflict(BatchEntry other)
        {
            return (Windows!=null && other.Windows!=null && Windows.Offer.Id==other.Windows.Offer.Id) ||
                Devices.Any(d=>other.Devices.Any(x=>String.Equals(x.Id,d.Id,StringComparison.OrdinalIgnoreCase))) ||
                (Vendor!=null && other.Vendor!=null && Vendor.DownloadUrl==other.Vendor.DownloadUrl);
        }

        public static List<BatchEntry> Plan(ComputerSnapshot pc, IEnumerable<Review> updates, IEnumerable<VendorResult> vendors)
        {
            // Revisions are comparable only within one Windows update identity.
            // Keep the source order for unrelated updates and the existing safety/optional priorities.
            var ordered=updates.GroupBy(u=>u.Offer.Id).SelectMany(group=>group.OrderByDescending(u=>u.Offer.Revision));
            var list=ordered.Select(u=>new BatchEntry(u)).Concat(vendors.Where(v=>v.Package).Select(v=>new BatchEntry(pc,v)))
                .GroupBy(e=>e.Id).Select(g=>g.First()).OrderByDescending(e=>e.Available)
                .ThenBy(e=>e.Windows!=null && e.Windows.Offer.Optional ? 2 : e.Vendor!=null ? 1 : 0).ToList();
            var picked=new List<BatchEntry>();
            foreach (var item in list)
            {
                if (picked.Count>=Limit) break;
                if (!item.Available || (item.Windows!=null && item.Windows.Offer.Optional)) continue;
                if (!picked.Any(item.Conflict)) {item.Selected=true; picked.Add(item);}
            }
            return list;
        }

        public static bool Consistent(IList<BatchEntry> entries)
        {
            return entries!=null && entries.Count>0 && entries.Count<=Limit && entries.All(e=>e!=null && e.Available) &&
                entries.Select((e,i)=>entries.Skip(i+1).All(f=>e.Id!=f.Id && !e.Conflict(f))).All(ok=>ok);
        }
    }
}
