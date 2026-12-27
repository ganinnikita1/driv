using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DriverScope
{
    internal interface IDriverTarget : IDisposable
    {
        string Version { get; }
        string Provider { get; }
        string Description { get; }
        string Date { get; }
        void Select(string inf);
        bool Install(IntPtr parent);
        bool Rollback(IntPtr parent);
    }

    // One PnP instance per handle. Never uninstall a package shared by other devices.
    internal sealed class DeviceDriver : IDriverTarget
    {
        const int Compatible = 2, SingleInf = 0x10000;
        [StructLayout(LayoutKind.Sequential)]
        struct DeviceInfo
        {
            public int Size;
            public Guid Class;
            public uint Instance;
            public IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct InstallParams
        {
            public int Size, Flags, FlagsEx;
            public IntPtr Window, Callback, Context, Queue, ClassInstallReserved;
            public uint Reserved;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DriverPath;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DriverInfo
        {
            public int Size, Type;
            public IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Description;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Maker;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Provider;
            public uint DateLo, DateHi, VersionLo, VersionHi;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Signer
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Version;
            public uint Score;
        }

        [DllImport("setupapi.dll", SetLastError=true)] static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr cls, IntPtr parent);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfo(IntPtr set,string id,IntPtr parent,int flags,ref DeviceInfo dev);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiGetDeviceInstallParams(IntPtr set,ref DeviceInfo dev,ref InstallParams p);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiSetDeviceInstallParams(IntPtr set,ref DeviceInfo dev,ref InstallParams p);
        [DllImport("setupapi.dll", SetLastError=true)] static extern bool SetupDiBuildDriverInfoList(IntPtr set,ref DeviceInfo dev,int type);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiEnumDriverInfo(IntPtr set,ref DeviceInfo dev,int type,int index,ref DriverInfo info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDriverInfoList(IntPtr set,ref DeviceInfo dev,int type);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupVerifyInfFile(string inf,IntPtr platform,ref Signer signer);
        [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupCopyOEMInf(string inf, string media,int type,int flags,StringBuilder destination,int capacity,out int required,IntPtr part);
        [DllImport("newdev.dll", SetLastError=true)] static extern bool DiRollbackDriver(IntPtr set,ref DeviceInfo dev,IntPtr parent,uint flags,out bool reboot);
        [DllImport("newdev.dll", SetLastError=true)] static extern bool DiInstallDevice(IntPtr parent,IntPtr set,ref DeviceInfo dev,ref DriverInfo info,int flags,out bool reboot);

        IntPtr set;
        DeviceInfo device;
        DriverInfo driver;
        bool selected;
        public string Version { get; private set; }
        public string Provider { get { return driver.Provider; } }
        public string Description { get { return driver.Description; } }
        public string Date { get; private set; }

        static Exception Error(string message)
        {
            int code = Marshal.GetLastWin32Error();
            return new InvalidOperationException(message + " (0x" + code.ToString("X8") + "). " + new Win32Exception(code).Message);
        }

        internal static InvalidOperationException ChangeError(string message, int code)
        {
            // SetupAPI can return a generic failure after it has already copied files.
            // The underlying device timeout may only be visible in setupapi.dev.log.
            string detail = code == unchecked((int)0xCFFFFFFF) ? "Windows не сообщила точную причину." :
                code == 480 || code == 1460 ? "Истекло время ожидания ответа устройства." :
                new Win32Exception(code).Message;
            if (code == unchecked((int)0xCFFFFFFF) || code == 480 || code == 1460)
                detail += "\n\nЧасть файлов уже могла измениться. Сохраните работу, перезагрузите компьютер и проверьте версию и состояние устройства перед следующей попыткой." +
                    "\nЖурнал Windows — " + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF","setupapi.dev.log");
            var error = new InvalidOperationException(message + " (0x" + code.ToString("X8") + "). " + detail);
            error.Data["Win32Error"] = code;
            return error;
        }
        public DeviceDriver(string deviceId)
        {
            set = SetupDiCreateDeviceInfoList(IntPtr.Zero,IntPtr.Zero);
            if (set == new IntPtr(-1)) throw Error("Список устройств недоступен");
            device.Size = Marshal.SizeOf(typeof(DeviceInfo));
            if (!SetupDiOpenDeviceInfo(set,deviceId,IntPtr.Zero,0,ref device))
            {
                var error = Error("Устройство больше не доступно");
                Dispose();
                throw error;
            }
        }
        public void Select(string inf)
        {
            if (selected || inf.Length >= 260 || !File.Exists(inf) || !inf.EndsWith(".inf",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Для проверки нужен доступный INF-файл с путём короче 260 символов.");
            var p = new InstallParams { Size = Marshal.SizeOf(typeof(InstallParams)) };
            if (!SetupDiGetDeviceInstallParams(set,ref device,ref p)) throw Error("Не удалось получить параметры устройства");
            p.Flags |= SingleInf;
            p.DriverPath = inf;
            if (!SetupDiSetDeviceInstallParams(set,ref device,ref p) || !SetupDiBuildDriverInfoList(set,ref device,Compatible))
                throw Error("Не удалось проверить совместимость INF");
            driver = new DriverInfo {Size = Marshal.SizeOf(typeof(DriverInfo))};
            if (!SetupDiEnumDriverInfo(set,ref device,Compatible,0,ref driver))
                throw Error("В этом INF нет совместимого драйвера для выбранного устройства");
            selected = true;
            Version = String.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", driver.VersionHi >> 16,
                driver.VersionHi & 65535, driver.VersionLo >> 16, driver.VersionLo & 65535);
            long stamp = ((long)driver.DateHi << 32) | driver.DateLo;
            Date = stamp <= 0 ? "" : DateTime.FromFileTimeUtc(stamp).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        public static string VerifySignature(string path)
        {
            var signer = new Signer { Size = Marshal.SizeOf(typeof(Signer)) };
            if (!SetupVerifyInfFile(path,IntPtr.Zero,ref signer)) throw Error("Windows не подтвердила цифровую подпись пакета");
            return signer.Name;
        }
        internal static byte[] Hash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create()) return hash.ComputeHash(stream);
        }
        internal static string SystemInf(string inf)
        {
            if (String.IsNullOrEmpty(inf) || !Regex.IsMatch(inf,@"\A[\p{L}0-9._-]+\.inf\z", RegexOptions.IgnoreCase)) return null;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF",inf);
        }
        public static string Published(string inf, string source)
        {
            var target = SystemInf(inf);
            return target != null && File.Exists(target) && Hash(target).SequenceEqual(Hash(source)) ? target : null;
        }
        public static string Stage(string path)
        {
            VerifySignature(path);
            int required;
            var name = new StringBuilder(260);
            if (!SetupCopyOEMInf(path,null,1,0,name,name.Capacity,out required,IntPtr.Zero))
                throw Error("Windows не добавила пакет в хранилище драйверов");
            string verified = Published(Path.GetFileName(name.ToString()),path);
            if (verified == null) throw new InvalidOperationException("Содержимое INF в хранилище не совпало с выбранным файлом.");
            return verified;
        }
        public bool Install(IntPtr parent)
        {
            if (!selected) throw new InvalidOperationException("Драйвер не выбран.");
            bool reboot;
            if (!DiInstallDevice(parent,set,ref device,ref driver,0,out reboot))
                throw ChangeError("Windows не смогла установить выбранный драйвер",Marshal.GetLastWin32Error());
            return reboot;
        }
        public bool Rollback(IntPtr parent)
        {
            bool reboot;
#if DRIVERSCOPE_VM_TEST
            const uint flags = 1; // ROLLBACK_FLAG_NO_UI in the isolated guest test only.
#else
            const uint flags = 0;
#endif
            if (!DiRollbackDriver(set,ref device,parent,flags,out reboot))
                throw RollbackError(Marshal.GetLastWin32Error());
            return reboot;
        }
        internal static Exception RollbackError(int code)
        {
            if (code == 259)
            {
                var error = new InvalidOperationException("У Windows нет предыдущего драйвера. Выберите сохранённую версию в разделе «Резервные копии».");
                error.Data["Win32Error"] = code;
                return error;
            }
            if (code == 1223) return new OperationCanceledException();
            return ChangeError("Windows не выполнила откат",code);
        }
        public void Dispose()
        {
            if (set == IntPtr.Zero) return;
            if (selected) SetupDiDestroyDriverInfoList(set,ref device,Compatible);
            SetupDiDestroyDeviceInfoList(set); set = IntPtr.Zero;
        }
    }
}
