using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DriverScope
{
    internal sealed class AppPackage
    {
        public string Id { get; private set; }
        public string Name { get; private set; }
        public string PackageId { get; private set; }
        public string Source { get; private set; }
        public string Site { get; private set; }
        public string TermsUrl { get; private set; }
        public bool CanInstall { get { return !WebOnly && !String.IsNullOrEmpty(PackageId); } }
        public bool WebOnly { get { return Source=="web"; } }

        internal AppPackage(string id,string name,string packageId,string source,string site,string terms)
        {
            Id=id; Name=name; PackageId=packageId; Source=source; Site=site; TermsUrl=terms;
        }
    }

    internal sealed class AppInstallResult
    {
        public bool Success { get; private set; }
        public bool AlreadyInstalled { get; private set; }
        public bool NeedsRestart { get; private set; }
        public string Message { get; private set; }
        public bool TimedOut { get; private set; }

        internal static AppInstallResult Timeout()
        {
            return new AppInstallResult("WinGet не завершился за 20 минут. Установка может продолжаться в фоне.") {TimedOut=true};
        }

        internal AppInstallResult(string message,bool success=false,bool already=false,bool restart=false)
        {
            Message=message; Success=success; AlreadyInstalled=already; NeedsRestart=restart;
        }
    }

    internal static class AppPackages
    {
        public const string StoreTermsUrl="https://aka.ms/microsoft-store-terms-of-transaction";
        const string DesktopInstaller="Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
        // 9NT1R1C2HH7J and OpenAI.ChatGPT-Desktop are ChatGPT Classic, not the current app.
        const string ChatGptFamily="OpenAI.Codex_2p2nqsd0c76g0";
        const string TelegramFamily="TelegramMessengerLLP.TelegramDesktop_t4vj0pshhgkwm";
        static readonly AppPackage[] Items={
            new AppPackage("chrome","Google Chrome","Google.Chrome","winget",
                "https://www.google.com/chrome/","https://www.google.com/chrome/terms/"),
            new AppPackage("chatgpt","ChatGPT","9PLM9XGG6VKS","msstore",
                "https://apps.microsoft.com/detail/9plm9xgg6vks","https://openai.com/policies/terms-of-use/"),
            new AppPackage("happ","Happ","Happ.Happ","winget",
                "https://happ.info/en/","https://happ.info/main/terms-of-services"),
            new AppPackage("deepseek","DeepSeek Harness","DeepSeek.DeepSeekHarness","winget",
                "https://www.deepseek.com/en/download/","https://www.deepseek.com/harness/terms-of-use/"),
            new AppPackage("telegram","Telegram Desktop","Telegram.TelegramDesktop","winget",
                "https://desktop.telegram.org/","https://telegram.org/tos")
        };

        public static AppPackage[] Catalog() { return (AppPackage[])Items.Clone(); }

        static AppPackage Known(AppPackage app)
        {
            if (!Items.Contains(app)) throw new ArgumentException("Программа отсутствует в каталоге driv.");
            return app;
        }

        // Only this code constructs WinGet arguments. The wizard obtains explicit agreement
        // to the selected apps' and sources' terms before calling InstallAsync.
        internal static string InstallArguments(AppPackage app)
        {
            if (!Known(app).CanInstall) throw new InvalidOperationException("Используйте сайт разработчика.");
            return "install --id "+app.PackageId+" --exact --source "+app.Source+
                " --no-upgrade --silent --disable-interactivity --accept-package-agreements --accept-source-agreements";
        }

        public static void OpenSite(AppPackage app) { Open(Known(app).Site); }
        public static void OpenTerms(AppPackage app) { Open(Known(app).TermsUrl); }
        public static void OpenStoreTerms() { Open(StoreTermsUrl); }
        static void Open(string url)
        {
            using (Process.Start(new ProcessStartInfo(url) { UseShellExecute=true })) { }
        }

        // AppModel only enumerates packages registered for the current Windows user.
        // Never resolve winget.exe via PATH, a working directory or a user-controlled alias.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagesByPackageFamily(string family,ref uint count,[Out] IntPtr[] names,
            ref uint characters,IntPtr buffer);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagePathByFullName(string name,ref uint characters,[Out] StringBuilder path);

        internal delegate int FamilyQuery(string family,ref uint count,IntPtr[] names,ref uint characters,IntPtr buffer);

        static string[] Registered(string family)
        {
            return ReadFamily(family,GetPackagesByPackageFamily);
        }

        internal static string[] ReadFamily(string family,FamilyQuery query)
        {
            const int InsufficientBuffer=122;
            // A Store update can change the required space between sizing and reading.
            for (int attempt=0;attempt<3;attempt++)
            {
                uint count=0,chars=0;
                if (query(family,ref count,null,ref chars,IntPtr.Zero)!=InsufficientBuffer ||
                    count==0 || count>1024 || chars==0 || chars>1048576) break;
                var names=new IntPtr[count];
                var buffer=Marshal.AllocHGlobal(checked((int)chars*2));
                try
                {
                    int error=query(family,ref count,names,ref chars,buffer);
                    if (error==InsufficientBuffer) continue;
                    if (error!=0) break;
                    return names.Take((int)count).Select(n=>Marshal.PtrToStringUni(n)).ToArray();
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return new string[0];
        }

        static string WingetPath()
        {
            foreach (string package in Registered(DesktopInstaller))
            {
                uint size=32768;
                var path=new StringBuilder((int)size);
                if (GetPackagePathByFullName(package,ref size,path)!=0 || !Path.IsPathRooted(path.ToString())) continue;
                string file=Path.Combine(path.ToString(),"winget.exe");
                if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint)==0) return file;
            }
            return null;
        }

        public static bool WingetAvailable
        {
            get
            {
                try { return WingetPath()!=null; }
                catch (EntryPointNotFoundException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                catch (SecurityException) { return false; }
                catch (IOException) { return false; }
            }
        }

        static bool Equal(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        // An auxiliary tool can share a publisher and start with the product's name.
        // Accept a complete version with optional release channel and architecture only.
        const string Architecture=@"(?:x86|x64|arm64|32-bit|64-bit)";
        static readonly Regex VersionSuffix=new Regex(
            @"\A[0-9]+(?:\.[0-9]+)*(?:-(?:alpha|beta|rc)(?:[.-]?[0-9]+)?)?" +
            @"(?: (?:"+Architecture+@"|\("+Architecture+@"\)))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static bool NameMatches(string name,string title)
        {
            if (Equal(name,title)) return true;
            int start=title.Length+1;
            return name.Length>start && name.Length-start<=64 &&
                name.StartsWith(title+" ",StringComparison.OrdinalIgnoreCase) &&
                VersionSuffix.IsMatch(name.Substring(start));
        }

        internal static bool Matches(AppPackage app,string key,string title,string publisher)
        {
            title=(title??"").Trim();
            publisher=(publisher??"").Trim();
            switch (Known(app).Id)
            {
                case "chrome": return Equal(title,"Google Chrome") &&
                    (Equal(publisher,"Google LLC") || Equal(publisher,"Google Inc."));
                case "telegram": return NameMatches(title,"Telegram Desktop") &&
                    (Equal(publisher,"Telegram FZ-LLC") || Equal(publisher,"Telegram Messenger LLP") ||
                     Equal(publisher,"Telegram FZ LLC"));
                case "happ": return Equal(key,"{3e689cea-b2c3-401f-b42e-0fb22a105679}_is1") ||
                    (NameMatches(title,"Happ - Proxy Utility") && Equal(publisher,"Happ"));
                case "deepseek": return Equal(key,"1bf39983-50d0-5fe0-9ef4-cece76f67c5e") ||
                    (NameMatches(title,"DeepSeek Harness") && Equal(publisher,"DeepSeek"));
                default: return false;
            }
        }

        internal static bool AnyEntry(IEnumerable<string> keys,Func<string,bool> match)
        {
            // A single inaccessible or concurrently removed key must not hide later entries.
            foreach (string key in keys)
            {
                try { if (match(key)) return true; }
                catch (SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            return false;
        }

        static bool Installed(AppPackage app)
        {
            try
            {
                if (app.Id=="chatgpt") return Registered(ChatGptFamily).Length>0;
                if (app.Id=="telegram" && Registered(TelegramFamily).Length>0) return true;
            }
            catch (EntryPointNotFoundException) { }
            var views=Environment.Is64BitOperatingSystem
                ? new[]{RegistryView.Registry64,RegistryView.Registry32} : new[]{RegistryView.Registry32};
            foreach (var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
            foreach (var view in views)
            {
                try
                {
                    using (var root=RegistryKey.OpenBaseKey(hive,view))
                    using (var entries=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (entries==null) continue;
                        if (AnyEntry(entries.GetSubKeyNames(),key=>{
                            using (var entry=entries.OpenSubKey(key))
                                return entry!=null && Matches(app,key,entry.GetValue("DisplayName") as string,
                                    entry.GetValue("Publisher") as string);
                        })) return true;
                    }
                }
                catch (SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            return false;
        }

        public static Task<bool> IsInstalledAsync(AppPackage app)
        {
            Known(app);
            return Task.Run(()=>Installed(app));
        }

        static AppInstallResult Already()
        {
            return new AppInstallResult("Уже установлено.",true,true);
        }

        internal static AppInstallResult Interpret(int code,bool registered)
        {
            string reason;
            switch (unchecked((uint)code))
            {
                case 0:
                    return registered ? new AppInstallResult("Установлено.",true)
                        : new AppInstallResult("WinGet завершился без ошибки. Windows пока не подтвердила установку.");
                case 0x8A150061: case 0x8A15010D: return Already();
                case 0x8A15002B:
                    if (registered) return Already();
                    reason="Подходящий пакет не найден."; break;
                case 3010: case 0x8A150109: case 0x8A15010B:
                    return new AppInstallResult("Для завершения установки перезагрузите компьютер.",true,false,true);
                case 0x8A15010A:
                    return new AppInstallResult("Перезагрузите компьютер и повторите установку.",false,false,true);
                case 1223: case 0x800704C7: case 0x8A15010C: case 0x8A150005:
                    return new AppInstallResult("Установка отменена.");
                case 0x8A150011: case 0x8A15002D:
                    reason="Пакет не прошёл проверку безопасности. Установка остановлена."; break;
                case 0x8A150002:
                    reason="Обновите «Установщик приложений» в Microsoft Store."; break;
                case 0x8A150008:
                    reason="Ошибка загрузки. Проверьте соединение и доступность источника."; break;
                case 0x8A150010: case 0x8A150014: case 0x8A150080: case 0x8A150082:
                    reason="Нет доступного пакета для этой версии Windows, региона или архитектуры."; break;
                case 0x8A15001B: case 0x8A15001E:
                    reason="Microsoft Store не смог установить приложение. Проверьте доступ и политики Windows."; break;
                case 0x8A150041: case 0x8A150046:
                    reason="WinGet не получил согласие на условия приложения или источника."; break;
                default: reason="Установка не подтверждена."; break;
            }
            return new AppInstallResult(reason+" Код WinGet 0x"+unchecked((uint)code).ToString("X8",CultureInfo.InvariantCulture)+".");
        }

        public static Task<AppInstallResult> InstallAsync(AppPackage app)
        {
            Known(app);
            return Task.Run(()=>Install(app));
        }

        internal static AppInstallResult Finish(Func<int,bool> wait,Func<int> exitCode,Func<bool> installed,Action<int> delay)
        {
            if (!wait(20*60*1000)) return AppInstallResult.Timeout();
            int code=exitCode();
            if (code!=0 && unchecked((uint)code)!=0x8A15002B) return Interpret(code,false);
            for (int attempt=0;attempt<4;attempt++)
            {
                if (attempt>0) delay(500);
                if (installed()) return Interpret(code,true);
            }
            return Interpret(code,false);
        }

        static AppInstallResult Install(AppPackage app)
        {
            try
            {
                using (var user=WindowsIdentity.GetCurrent())
                    if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                        return new AppInstallResult("Запустите driv без повышения прав. Установщик сам запросит разрешение при необходимости.");
                if (Installed(app)) return Already();
                string path=WingetPath();
                if (path==null) return new AppInstallResult("WinGet не найден. Откройте официальный сайт программы.");
                var start=new ProcessStartInfo(path,InstallArguments(app)) {
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
                };
                using (var process=Process.Start(start))
                {
                    if (process==null) return new AppInstallResult("Не удалось запустить WinGet.");
                    return Finish(process.WaitForExit,()=>process.ExitCode,()=>Installed(app),Thread.Sleep);
                }
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode==1223) return Interpret(1223,false);
                return new AppInstallResult("Не удалось запустить WinGet. Код Windows "+error.NativeErrorCode+".");
            }
            catch (EntryPointNotFoundException) { return new AppInstallResult("WinGet недоступен. Откройте официальный сайт программы."); }
            catch (UnauthorizedAccessException) { return new AppInstallResult("Windows не разрешила запустить WinGet."); }
            catch (SecurityException) { return new AppInstallResult("Установка ограничена настройками Windows."); }
            catch (IOException) { return new AppInstallResult("WinGet недоступен. Проверьте «Установщик приложений» в Microsoft Store."); }
        }
    }
}
