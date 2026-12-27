#if !DRIVERSCOPE_EXE_LAB
#error Use the separate lab build only.
#endif
using System;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Reflection;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using Microsoft.Win32;

namespace DriverScope
{
    // Disposable QEMU machine only. No command line input, no arbitrary packages.
    // The host checks both signed installers via the release's PackageDownload.Verify.
    internal static class ExeLab
    {
        const string Lab=@"C:\DSLab\";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static SerialPort port;
        static void Log(string message)
        {
            string line=DateTime.UtcNow.ToString("o")+" "+message.Replace("\r","").Replace("\n"," | ")+"\r\n";
            File.AppendAllText(Lab+"exe.log",line,Utf8);
            Console.Write(line);
            if(port!=null) port.Write(line);
        }
        static void Check(bool success,string error)
        {
            if(!success)throw new InvalidOperationException(error);
        }
        static string Hash(string file) { return BitConverter.ToString(DeviceDriver.Hash(file)).Replace("-",""); }
        static string GpuDescription(Device d)
        {
            return d.Id+" "+d.Name+" INF="+d.Inf+" driver="+d.Version+" signed="+d.Signed+" PnP="+d.ErrorCode;
        }
        static Device Gpu(ComputerSnapshot pc)
        {
            var displays=pc.Devices.Where(d=>String.Equals(d.ClassName,"Display",StringComparison.OrdinalIgnoreCase)).ToArray();
            Check(displays.Length==1 && displays[0].Id.StartsWith(@"PCI\VEN_1234&DEV_1111",StringComparison.OrdinalIgnoreCase)
                 && !pc.Devices.Any(d=>d.Id.StartsWith(@"PCI\VEN_10DE&",StringComparison.OrdinalIgnoreCase) ||
                                      d.Id.StartsWith(@"PCI\VEN_1002&",StringComparison.OrdinalIgnoreCase)),
                 "Expected only the QEMU VGA controller and no graphics passthrough.");
            return displays[0];
        }
        static void Diagnostics(string brand)
        {
            var files = new List<string>();
            foreach(string parent in new[]{@"C:\Program Files\AMD\CIM\Log",@"C:\Program Files\AMD\CIM\Reports",
                @"C:\Program Files\NVIDIA Corporation\Installer2", @"C:\AMD", @"C:\NVIDIA", @"C:\ProgramData\NVIDIA Corporation"})
            {
                if(!Directory.Exists(parent)) continue;
                try { files.AddRange(Directory.GetFiles(parent,"*.log",SearchOption.AllDirectories)); }
                catch (Exception e){ Log("log access "+e.Message); }
            }
            foreach(string path in files.Distinct().OrderByDescending(File.GetLastWriteTimeUtc).Take(4))
            {
                Log(brand+" log "+path);
                try
                {
                    if(new FileInfo(path).Length>10*1024*1024)continue;
                    foreach(string line in File.ReadLines(path).Where(s=>s.Length>0 && s.Length<500 &&
                       new[]{"error","failed","hardware","incompatible","exit code","result"}.Any(k=>s.IndexOf(k,StringComparison.OrdinalIgnoreCase)>=0))
                        .Reverse().Take(8).Reverse())Log("vendor "+line);
                }
                catch (IOException) { Log("vendor log busy"); }
            }
        }
        static void Run()
        {
            var before=Inventory.Read();
            var gpu=Gpu(before);
            Log("BEFORE "+before.OS+" "+GpuDescription(gpu));
            var cd=DriveInfo.GetDrives().Single(d=>d.DriveType==DriveType.CDRom && d.IsReady &&
                    File.Exists(Path.Combine(d.Name,"DSLab11.txt")));
            string brand=cd.VolumeLabel=="DSAMD" ? "AMD":cd.VolumeLabel=="DSNVIDIA" ? "NVIDIA":"";
            Check(brand!="","Not a vendor test disc.");
            var serializer=new JavaScriptSerializer();
            Dictionary<string,object> meta;
            using(var sr=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(brand+".json")))
                meta=serializer.Deserialize<Dictionary<string,object>>(sr.ReadToEnd());
            string productVersion=(string)meta["version"], sha=(string)meta["sha256"];
            string kind=brand=="AMD" ? "amd-exe":"nvidia-exe";
            Check((string)meta["vendor"]==brand && (string)meta["driverScopeResult"]=="PASS" &&
                (string)meta["signatureStatus"]=="Valid" && PackageDownload.Allowed(brand,(string)meta["url"]) &&
                 Hash(Lab+"driv.exe")== (string)meta["driverScopeSha256"],"The host release or approval does not match.");
            var offer=new VendorResult{ Brand=brand,Kind=kind,Package=true,DeviceId=gpu.Id,Current=gpu.Version,
                Version=productVersion,Title=(string)meta["product"],SHA256=sha,DownloadUrl=(string)meta["url"],
                Url=(string)meta["source"]};
            Check(offer.HasLink && offer.Direct,"Official link missing.");
            var item=BatchEntry.Plan(before,new Review[0],new[]{offer}).Single();
            Check(!item.Available && !item.Selected && !BatchEntry.MatchesGpu(gpu,brand),"Incompatible item enabled.");
            Log("PASS QUEUE "+brand+" available="+item.Available+" selected="+item.Selected+" block="+item.Block);
            string src=Path.Combine(cd.Name,brand+".exe");
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"DSLab-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"DriverPackage.exe");
            Log("COPY "+brand+" "+productVersion+" host Authenticode=Valid driv.Verify=PASS signer="+meta["driverScopePublisher"]);
            File.Copy(src,path,false);
            var arguments=QueueEngine.Switches(kind);
            int code;
            using(var guard=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Check(Hash(path)==sha && guard.Length==Convert.ToInt64(meta["bytes"]) &&
                  X509Certificate.CreateFromSignedFile(path).GetCertHashString()==(string)meta["certificateThumbprint"],
                  "Guest copy differs from the verified host package.");
                Log("PASS media sha256="+sha+" bytes="+guard.Length+" certificate="+meta["certificateThumbprint"]);
                // This probe is an independent hardware rejection test. The normal
                // application never starts a package rejected by the selection gate.
                try { Log("guest driv.Verify=PASS "+PackageDownload.Verify(brand,path,sha)); }
                catch(InvalidDataException ex)
                {
                    // A clean offline VM may have no root update or revocation access.
                    // A different or corrupt binary always stops before this point.
                    if(!new[]{"0x800B0109","0x800B010A","0x80092013","0x800B010E","0x80092012"}.Any(k=>ex.Message.Contains(k)))throw;
                    Log("guest driv.Verify=BLOCK "+ex.Message+" Normal queue remains blocked. Standalone lab uses host-verified SHA256.");
                }
                Check(Gpu(Inventory.Read()).Id==gpu.Id,"Display changed.");
                var start=new ProcessStartInfo(path,arguments){UseShellExecute=false,WorkingDirectory=folder};
                using(var p=Process.Start(start))
                {
                    Log("STANDALONE "+brand+" DriverPackage.exe "+arguments+" pid="+p.Id);
                    var timer=Stopwatch.StartNew();
                    while(!p.WaitForExit(20000))
                    {
                        p.Refresh();
                        Log("WAIT "+brand+" seconds="+timer.Elapsed.TotalSeconds.ToString("F0",CultureInfo.InvariantCulture)+" title="+p.MainWindowTitle);
                        Check(timer.Elapsed<TimeSpan.FromMinutes(8),"No exit within eight minutes.");
                    }
                    code=p.ExitCode;
                }
            }
            Log("PROCESS EXIT "+brand+" code="+code+" hex=0x"+code.ToString("X8"));
            try{bool reboot=QueueEngine.ExitStatus(kind,code);Log("EXIT STATUS requiresReboot="+reboot+" verification still needed");}
            catch(Exception ex){Log("EXIT STATUS "+ex.GetType().Name+" "+ex.Message);}
            Thread.Sleep(5000);
            Diagnostics(brand);
            var now=Gpu(Inventory.Read());
            bool confirmed=QueueEngine.Confirmed(item,now);
            Log("AFTER "+GpuDescription(now)+" confirmed="+confirmed);
            Check(!confirmed && now.Id==gpu.Id && now.Version==gpu.Version && now.Inf==gpu.Inf && now.ErrorCode==gpu.ErrorCode,
                 "Unexpected change of active VGA driver.");
            Log("RESULT PASS incompatible-device test only "+brand+" driverInstalled=false");
        }
        static int Main(string[] args)
        {
            const string bios=@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
            if(args.Length!=0 || !Environment.Is64BitProcess || Environment.OSVersion.Version.Build<22000 ||
               !String.Equals(AppDomain.CurrentDomain.BaseDirectory,Lab,StringComparison.OrdinalIgnoreCase) ||
               (string)Registry.GetValue(bios,"SystemManufacturer","")!="QEMU" ||
               (string)Registry.GetValue(bios,"SystemProductName","")!="DriverScopeLab" ||
               !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 2;
            try
            {
                Console.OutputEncoding=Utf8;
                port=new SerialPort("COM1",115200){WriteTimeout=8000,Encoding=Utf8};port.Open();
                using (ReleasePin.Open(Lab+"driv.exe",Log)) Run();
                return 0;
            }
            catch(Exception e){Log("RESULT FAIL "+e);return 1;}
            finally{ if(port!=null)port.Dispose(); }
        }
    }
}
