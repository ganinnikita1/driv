using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    internal sealed class LicenseInfo
    {
        public string WindowsStatus { get; internal set; }
        public bool CanActivateWindows { get { return Windows != null; } }
        public string WindowsCommand { get { return Windows == null ? "" : Windows.PowerShell; } }
        internal LicenseTools.Request Windows;
        internal Guid? WindowsLicensed;
    }

    internal static class LicenseTools
    {
        internal const string WindowsId = "55c92734-d682-4d71-983e-d6ec3f16059f";
        static int activating;

        internal sealed class Product
        {
            public string Application;
            public Guid Id;
            public int Status;
            public bool AddOn;
        }

        internal sealed class Request
        {
            internal string Host, Script;
            internal Guid ProductId;
            static string Literal(string value) { return "'" + value.Replace("'","''") + "'"; }
            internal string PowerShell
            {
                get { return "& " + Literal(Host) + " //nologo //B " + Literal(Script) + " /ato"; }
            }
            internal string Arguments
            {
                get { return "//nologo //B \"" + Script + "\" /ato"; }
            }
        }

        // Walk from the local volume down without following links or junctions.
        internal static bool SafePath(string path, Func<string,FileAttributes> attributes)
        {
            if (String.IsNullOrEmpty(path) || path.Length<4 || !Char.IsLetter(path[0]) ||
                path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0 || path.Contains("/")) return false;
            // PowerShell also recognizes typographic quotes as string delimiters.
            if (path.IndexOfAny(new[]{'"','\u2018','\u2019','\u201a','\u201b','\u201c','\u201d','\u201e','\u201f'})>=0 ||
                path.Any(Char.IsControl)) return false;
            string current=path.Substring(0,3);
            foreach (string part in path.Substring(3).Split('\\'))
            {
                if (part.Length==0 || part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal))
                    return false;
                current=Path.Combine(current,part);
                var flags=attributes(current);
                if ((flags & FileAttributes.ReparsePoint)!=0) return false;
                if (((flags & FileAttributes.Directory)!=0) == (current==path)) return false;
            }
            return current==path;
        }

        static bool RegularFile(string path)
        {
            try { return SafePath(path,File.GetAttributes); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static LicenseInfo Assess(Product[] products, string system, Func<string,bool> exists)
        {
            var result=new LicenseInfo {
                WindowsStatus="Статус не определён. Откройте параметры активации Windows."
            };
            if (products==null) return result;
            string host=Path.Combine(system,"cscript.exe");
            string windows=Path.Combine(system,"slmgr.vbs");
            var os=products.Where(p=>p.Application==WindowsId && !p.AddOn).ToArray();
            if (os.Length==1 && Valid(os[0]))
            {
                if (os[0].Status==1)
                {
                    result.WindowsLicensed=os[0].Id;
                    result.WindowsStatus="Windows активирована.";
                }
                else if (exists(host) && exists(windows))
                {
                    result.WindowsStatus="Активация Windows не подтверждена. Можно отправить запрос по установленному ключу.";
                    result.Windows=new Request {Host=host,Script=windows,ProductId=os[0].Id};
                }
                else result.WindowsStatus="Средство активации недоступно. Откройте параметры Windows.";
            }

            return result;
        }

        static bool Valid(Product row)
        {
            return row.Id!=Guid.Empty && row.Status>=0 && row.Status<=6;
        }

        static LicenseInfo Read()
        {
            try
            {
                var products=new List<Product>();
                // Filter for installed licenses in WMI. No key material is returned to the app.
                const string query="SELECT ID,ApplicationID,LicenseStatus,LicenseIsAddon "+
                    "FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL AND "+
                    "ApplicationID='"+WindowsId+"'";
                using (var search=new ManagementObjectSearcher(query))
                {
                    search.Options.Timeout=TimeSpan.FromSeconds(15);
                    using (var rows=search.Get())
                    foreach (ManagementObject row in rows)
                    using (row)
                    {
                        Guid id;
                        Guid.TryParse(row["ID"] as string,out id);
                        products.Add(new Product {
                            Id=id, Application=Convert.ToString(row["ApplicationID"]).ToLowerInvariant(),
                            Status=row["LicenseStatus"]==null ? -1 : Convert.ToInt32(row["LicenseStatus"]),
                            AddOn=Object.Equals(row["LicenseIsAddon"],true)
                        });
                    }
                }
                return Assess(products.ToArray(),Environment.SystemDirectory,RegularFile);
            }
            catch (Exception) { return Assess(null,Environment.SystemDirectory,RegularFile); }
        }

        public static async Task<LicenseInfo> ReadAsync()
        {
            var task=Task.Run((Func<LicenseInfo>)Read);
            if (await Task.WhenAny(task,Task.Delay(20000))!=task)
                return Assess(null,Environment.SystemDirectory,RegularFile);
            return await task;
        }

        public static async Task<string> ActivateWindowsAsync()
        {
            if (Interlocked.CompareExchange(ref activating,1,0)!=0) return "Запрос активации уже выполняется.";
            try
            {
                // Re-read the local configuration immediately before elevation.
                var before=await ReadAsync();
                Request action=before.Windows;
                if (action==null) return before.WindowsStatus;
                int? code=await Task.Run(()=>Execute(action));
                if (!code.HasValue) return "Ответ не получен за две минуты. Проверьте статус активации позже.";
                var after=await ReadAsync();
                return Result(action,after.WindowsLicensed,code.Value);
            }
            catch (Win32Exception ex)
            {
                return ex.NativeErrorCode==1223 ? "Запрос активации отменён." :
                    "Не удалось запустить средство активации. Код Windows "+ex.NativeErrorCode+".";
            }
            catch (Exception) { return "Запрос активации не завершён. Проверьте лицензию средствами Microsoft."; }
            finally { Interlocked.Exchange(ref activating,0); }
        }

        static bool Ready(Request action)
        {
            return RegularFile(action.Host) && RegularFile(action.Script);
        }

        static int? Execute(Request action)
        {
            if (!Ready(action)) throw new InvalidDataException();
            using (var host=File.OpenRead(action.Host))
            using (var script=File.OpenRead(action.Script))
            {
                if (!Ready(action)) throw new InvalidDataException();
                var start=new ProcessStartInfo(action.Host,action.Arguments) {
                    UseShellExecute=true, Verb="runas",
                    WindowStyle=ProcessWindowStyle.Hidden,
                    WorkingDirectory=Environment.SystemDirectory
                };
                using (var process=Process.Start(start))
                {
                    if (process==null || !process.WaitForExit(120000)) return null;
                    return process.ExitCode;
                }
            }
        }

        internal static string Result(Request request,Guid? licensed,int exit)
        {
            if (exit==0 && request.ProductId==licensed)
                return "Windows активирована.";
            return "Активация не подтверждена. "+(exit==0 ? "" : "Код завершения "+exit+". ")+
                "Откройте параметры активации Windows.";
        }

        public static void OpenWindows()
        {
            using (Process.Start(new ProcessStartInfo("ms-settings:activation") {UseShellExecute=true})) {}
        }

        internal static ProcessStartInfo PowerShellStart(bool elevated, Func<string,bool> exists)
        {
            if (elevated)
                throw new InvalidOperationException("Для открытия PowerShell запустите driv без прав администратора.");
            string system=Environment.SystemDirectory;
            string path=Path.Combine(system,@"WindowsPowerShell\v1.0\powershell.exe");
            if (!exists(path))
                throw new InvalidOperationException("Системный Windows PowerShell недоступен.");
            return new ProcessStartInfo(path,"-NoLogo -NoProfile") {
                UseShellExecute=false, CreateNoWindow=false, WindowStyle=ProcessWindowStyle.Normal,
                WorkingDirectory=system
            };
        }

        public static void OpenPowerShell()
        {
            using (var user=WindowsIdentity.GetCurrent())
            {
                bool elevated=new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
                var start=PowerShellStart(elevated,RegularFile);
                using (var shell=Process.Start(start))
                    if (shell==null) throw new InvalidOperationException("Не удалось открыть Windows PowerShell.");
            }
        }
    }
}
