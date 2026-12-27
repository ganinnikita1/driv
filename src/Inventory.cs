using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DriverScope
{
    internal sealed class ComputerSnapshot
    {
        public string Model { get; set; }
        public string OS { get; set; }
        public string Cpu { get; set; }
        public double RamGB { get; set; }
        public List<Device> Devices { get; set; }
        public List<Device> Disconnected { get; set; }
    }

    internal sealed class Device
    {
        public string Name { get; set; }
        public string ClassName { get; set; }
        public string Category { get; set; }
        public string Manufacturer { get; set; }
        public string Provider { get; set; }
        public string Version { get; set; }
        public string Date { get; set; }
        public string Inf { get; set; }
        public string Id { get; set; }
        public string[] HardwareIds { get; set; }
        public string[] CompatibleIds { get; set; }
        public bool? Signed { get; set; }
        // WMI can retain the previous package. Set only after reading an active INF and version.
        internal bool ActiveBinding { get; set; }
        public int ErrorCode { get; set; }
        // Some healthy PnP nodes have no driver package. Check ErrorCode for problems.
        public bool HasDriver { get { return Version.Length > 0 || Inf.Length > 0; } }
    }

    internal static class Inventory
    {
        public static ComputerSnapshot Read()
        {
            var result = ReadPresent();
            ReadComputer(result);
            ReadDisconnected(result);
            return result;
        }

        // Recovery rechecks the live binding several times. The model, RAM,
        // operating system and historical device list cannot validate a binding.
        internal static ComputerSnapshot ReadPresent()
        {
            var result = new ComputerSnapshot {
                Model = "Этот компьютер", OS = "Windows", Cpu = "",
                Devices = new List<Device>(), Disconnected = new List<Device>()
            };
            var drivers = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            ReadRows("SELECT DeviceID, DriverProviderName, DriverVersion, DriverDate, InfName, IsSigned " +
                     "FROM Win32_PnPSignedDriver", row =>
            {
                var id = Field(row, "DeviceID");
                if (id.Length == 0) return;
                var driver = new Device {
                    Id = id, Provider = Field(row, "DriverProviderName"), Version = Field(row, "DriverVersion"),
                    Inf = Field(row, "InfName"), Date = DriverDate(Field(row, "DriverDate")),
                    Signed = row["IsSigned"] as bool?
                };
                if (!driver.HasDriver) driver.Signed = null;
                if (driver.HasDriver || !drivers.ContainsKey(id)) drivers[id] = driver;
            });

            // Enumerate the live device tree independently. Driver records can outlive
            // disconnected devices, and newly attached devices may have no records.
            ReadRows("SELECT DeviceID, Name, Description, PNPClass, Manufacturer, HardwareID, CompatibleID, " +
                     "ConfigManagerErrorCode, Present FROM Win32_PnPEntity", row =>
            {
                int code = Convert.ToInt32(row["ConfigManagerErrorCode"]);
                if (row["Present"] as bool? == false || code == 45) return;
                string id = Field(row, "DeviceID");
                Device d;
                if (!drivers.TryGetValue(id, out d))
                    d = new Device { Id = id, Provider = "", Version = "", Date = "", Inf = "" };
                d.Name = Field(row, "Name");
                if (d.Name == "") d.Name = Field(row, "Description");
                if (d.Name == "") d.Name = id == @"HTREE\ROOT\0" ? "Корень дерева устройств" : "Неизвестное устройство";
                d.ClassName = Field(row, "PNPClass");
                d.Category = Category(d.ClassName);
                d.Manufacturer = Field(row, "Manufacturer");
                d.HardwareIds = row["HardwareID"] as string[] ?? new string[0];
                d.CompatibleIds = row["CompatibleID"] as string[] ?? new string[0];
                d.ErrorCode = code;
                ReadActiveBinding(d);
                result.Devices.Add(d);
            });
            if (result.Devices.Count == 0)
                throw new InvalidOperationException("Windows не вернула список устройств.");
            result.Devices.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
            return result;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_SizeW(out int length, IntPtr filter, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_ListW(IntPtr filter, [Out] char[] buffer, int length, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);

        private static void ReadDisconnected(ComputerSnapshot result)
        {
            // CM returns a MULTI_SZ including past devices. Check each extra ID against
            // the live configuration before using its last known registry metadata.
            int length;
            if (CM_Get_Device_ID_List_SizeW(out length, IntPtr.Zero, 0) != 0 || length < 1) return;
            var ids = new char[length];
            if (CM_Get_Device_ID_ListW(IntPtr.Zero, ids, length, 0) != 0) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Device d in result.Devices) seen.Add(d.Id);
            foreach (string id in new string(ids).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint node;
                const int NoSuchDevNode = 0x0D;
                if (!seen.Add(id) || CM_Locate_DevNodeW(out node, id, 0) != NoSuchDevNode) continue;
                try
                {
                    Device device = PreviousDevice(id);
                    if (device != null) result.Disconnected.Add(device);
                }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
                catch (System.IO.IOException) { } // Device removal during enumeration.
            }
        }

        private static Device PreviousDevice(string id)
        {
            const string classes = @"SYSTEM\CurrentControlSet\Control\Class\";
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id))
            {
                if (key == null) return null;
                string name = Value(key, "FriendlyName");
                if (name == "") name = Value(key, "DeviceDesc");
                string className;
                using (var type = Registry.LocalMachine.OpenSubKey(classes + Value(key, "ClassGUID")))
                    className = Value(type, "Class");
                using (var driver = Registry.LocalMachine.OpenSubKey(classes + Value(key, "Driver")))
                {
                    DateTime date;
                    bool hasDate = DateTime.TryParseExact(Value(driver, "DriverDate"), "M-d-yyyy",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
                    return new Device {
                        Id = id, Name = name == "" ? "Неизвестное устройство" : name,
                        ClassName = className, Category = Category(className), ErrorCode = 45,
                        Manufacturer = Value(key, "Mfg"), Provider = Value(driver, "ProviderName"),
                        Version = Value(driver, "DriverVersion"), Inf = Value(driver, "InfPath"),
                        Date = hasDate ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "",
                        HardwareIds = key.GetValue("HardwareID") as string[] ?? new string[0],
                        CompatibleIds = key.GetValue("CompatibleIDs") as string[] ?? new string[0]
                    };
                }
            }
        }

        private static string Value(RegistryKey key, string property)
        {
            string value = key == null ? "" : key.GetValue(property) as string ?? "";
            // Indirect registry resources end with a plain-text fallback after ';'.
            return value.StartsWith("@", StringComparison.Ordinal) ? value.Substring(value.IndexOf(';') + 1) : value;
        }

        private static void ReadComputer(ComputerSnapshot result)
        {
            ReadRows("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem", row =>
            {
                string maker = Field(row, "Manufacturer"), model = Field(row, "Model");
                if (maker != "" && !model.StartsWith(maker, StringComparison.OrdinalIgnoreCase))
                    model = (maker + " " + model).Trim();
                if (model != "") result.Model = model;
                result.RamGB = Convert.ToDouble(row["TotalPhysicalMemory"]) / 1073741824d;
            }, true);
            double installed = 0;
            ReadRows("SELECT Capacity FROM Win32_PhysicalMemory", row =>
                installed += Convert.ToDouble(row["Capacity"]), true);
            if (installed > 0) result.RamGB = installed / 1073741824d;
            ReadRows("SELECT Name FROM Win32_Processor", row => result.Cpu = Field(row, "Name"), true);
            ReadRows("SELECT Caption FROM Win32_OperatingSystem", row =>
            {
                string os = Field(row, "Caption");
                if (os.Contains("Windows 11")) os = "Windows 11";
                else if (os.Contains("Windows 10")) os = "Windows 10";
                if (os.Length != 0) result.OS = os;
            }, true);
            try
            {
                var release = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                                                "DisplayVersion", null) as string;
                if (!String.IsNullOrWhiteSpace(release)) result.OS += " • " + release;
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        private static void ReadRows(string query, Action<ManagementObject> visit, bool optional = false)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(query))
                using (var rows = searcher.Get())
                    foreach (ManagementObject row in rows)
                        using (row) visit(row);
            }
            catch (ManagementException) { if (!optional) throw; }
            catch (COMException) { if (!optional) throw; }
            catch (UnauthorizedAccessException) { if (!optional) throw; }
        }

        private static string Field(ManagementObject row, string name)
        {
            return Convert.ToString(row[name], CultureInfo.InvariantCulture).Trim();
        }

        // Win32_PnPSignedDriver can keep an earlier snapshot after an installation
        // or rollback. Don't associate the old package's signature with a new one.
        internal static void ApplyBinding(Device d, string inf, string version, string date, string provider,
            Func<string,bool?> verify)
        {
            d.ActiveBinding = false;
            if (String.IsNullOrWhiteSpace(version) || DeviceDriver.SystemInf(inf) == null) return;
            bool changed = !String.Equals(d.Inf,inf,StringComparison.OrdinalIgnoreCase) || d.Version != version;
            if (changed || (!String.IsNullOrWhiteSpace(date) && date!=d.Date)) d.Signed = verify(inf);
            d.ActiveBinding = true;
            d.Version = version;
            d.Inf = inf;
            if (changed || !String.IsNullOrWhiteSpace(date)) d.Date = date ?? "";
            if (changed || !String.IsNullOrWhiteSpace(provider)) d.Provider = provider ?? "";
        }

        internal static bool? VerifyBinding(string inf)
        {
            string path = DeviceDriver.SystemInf(inf);
            if (path == null || !System.IO.File.Exists(path)) return null;
            try { DeviceDriver.VerifySignature(path); return true; }
            catch (InvalidOperationException) { return null; }
        }

        private static void ReadActiveBinding(Device d)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + d.Id))
                {
                    string driver = Value(key,"Driver");
                    if (driver.Length == 0)
                    {
                        if (key != null && d.ErrorCode == 28)
                        {
                            d.Inf = d.Version = d.Date = d.Provider = "";
                            d.Signed = null;
                        }
                        return;
                    }
                    using (var entry = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver))
                    {
                        if (entry == null) return;
                        // FILETIME keeps the calendar date stable on localized systems.
                        string date = "";
                        byte[] raw = entry.GetValue("DriverDateData") as byte[];
                        if (raw != null && raw.Length == 8 && BitConverter.ToInt64(raw,0) > 0)
                            date = DateTime.FromFileTimeUtc(BitConverter.ToInt64(raw,0)).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                        ApplyBinding(d,Value(entry,"InfPath"),Value(entry,"DriverVersion"),date,Value(entry,"ProviderName"),VerifyBinding);
                    }
                }
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (ArgumentOutOfRangeException) { }
        }

        private static string DriverDate(string value)
        {
            // The INF date is a calendar date. Local time conversion can move it by a day.
            DateTime date;
            return value.Length >= 8 && DateTime.TryParseExact(value.Substring(0, 8), "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "";
        }

        private static string Category(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "DISPLAY": return "Видеоадаптеры";
                case "MONITOR": return "Мониторы";
                case "NET": case "MODEM": case "NETCLIENT": case "NETSERVICE": return "Сеть";
                case "BLUETOOTH": return "Bluetooth";
                case "MEDIA": case "AUDIOENDPOINT": case "AUDIOPROCESSINGOBJECT": return "Мультимедиа";
                case "CAMERA": case "IMAGE": return "Камеры и сканеры";
                case "PROCESSOR": return "Процессоры";
                case "SYSTEM": case "COMPUTER": case "VOLUMECLASS": return "Системные устройства";
                case "USB": case "USBDEVICE": case "USB4": return "USB";
                case "KEYBOARD": case "MOUSE": case "HIDCLASS": case "VIRTUAL HID": return "Устройства ввода";
                case "DISKDRIVE": case "CDROM": case "VOLUME": case "VOLUMESNAPSHOT": return "Накопители";
                case "SCSIADAPTER": case "HDC": case "SDHOST": return "Контроллеры дисков";
                case "PRINTER": case "PRINTQUEUE": case "PNPPRINTERS": return "Принтеры";
                case "FIRMWARE": return "Встроенное ПО";
                case "SOFTWARECOMPONENT": case "SOFTWAREDEVICE": case "EXTENSION": return "Компоненты ПО";
                case "BIOMETRIC": case "SECURITYDEVICES": case "SMARTCARDREADER": return "Безопасность";
                case "PORTS": return "Порты";
                case "BATTERY": return "Батареи";
                case "SENSOR": return "Датчики";
                case "WPD": return "Переносные устройства";
                default: return "Другие устройства";
            }
        }
    }
}
