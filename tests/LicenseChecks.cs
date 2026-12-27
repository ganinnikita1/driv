using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace DriverScope
{
    // Synthetic WMI rows and file presence only. No shell, WMI or registry access.
    internal static class LicenseChecks
    {
        const string SystemDir=@"C:\Windows\System32";
        const string Host=SystemDir+@"\cscript.exe";
        const string Slmgr=SystemDir+@"\slmgr.vbs";
        static int passed;

        static void Check(bool state, string test)
        {
            if (!state) throw new Exception("License check failed: "+test);
            ++passed;
        }

        static bool RefusesShell(bool elevated, Func<string,bool> exists)
        {
            try { LicenseTools.PowerShellStart(elevated,exists); }
            catch (InvalidOperationException) { return true; }
            return false;
        }

        public static int Run()
        {
            passed=0;
            string expected=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
            var shell=LicenseTools.PowerShellStart(false,path=>path==expected);
            Check(shell.FileName==expected && shell.WorkingDirectory==Environment.SystemDirectory,"system PowerShell only");
            Check(shell.Arguments=="-NoLogo -NoProfile","no automatic commands or profiles");
            Check(!shell.UseShellExecute && String.IsNullOrEmpty(shell.Verb),"no elevation or shell resolution");
            Check(!shell.CreateNoWindow && shell.WindowStyle==ProcessWindowStyle.Normal,"visible terminal");
            Check(!shell.RedirectStandardInput && !shell.RedirectStandardOutput && !shell.RedirectStandardError,
                "no application-controlled input or output");
            Check(RefusesShell(true,path=>true),"refuse elevated parent");
            Check(RefusesShell(false,path=>false),"no fallback when system PowerShell is unavailable");

            Func<string,FileAttributes> attrs=path=>path==Slmgr ? FileAttributes.Normal : FileAttributes.Directory;
            Check(LicenseTools.SafePath(Slmgr,attrs),"local regular file");
            Check(!LicenseTools.SafePath(Slmgr,path=>path==Slmgr ? FileAttributes.ReparsePoint : attrs(path)),"script symlink");
            int calls=0;
            Check(!LicenseTools.SafePath(Slmgr,path=> {
                ++calls;
                return calls==2 ? FileAttributes.Directory|FileAttributes.ReparsePoint : attrs(path);
            }) && calls==2,"stop before traversing a junction");
            foreach (var invalid in new[]{@"\\share\slmgr.vbs",@"C:\Windows\..\slmgr.vbs",@"C:\Windows\slmgr.vbs:stream",
                @"Windows\slmgr.vbs",@"C:\Win’dows\slmgr.vbs","C:\\Win\ndows\\slmgr.vbs","C:\\Win\"dows\\slmgr.vbs"})
                Check(!LicenseTools.SafePath(invalid,path=>path==invalid ? FileAttributes.Normal : FileAttributes.Directory),
                    "invalid script path");

            var files=new HashSet<string>{ Host, Slmgr };
            Func<LicenseTools.Product[], LicenseInfo> read=rows=>LicenseTools.Assess(rows,SystemDir,files.Contains);
            var other=new LicenseTools.Product {Id=Guid.NewGuid(),Application="other",Status=0};
            foreach (var rows in new LicenseTools.Product[][] {null,new LicenseTools.Product[0],new[]{other}})
            {
                var unknown=read(rows);
                Check(!unknown.CanActivateWindows && unknown.WindowsCommand=="","no installed Windows license");
            }
            var windows=new LicenseTools.Product {Id=Guid.NewGuid(),Application=LicenseTools.WindowsId,Status=0};
            var pending=new[]{windows,other};
            var ready=read(pending);
            Check(ready.CanActivateWindows,"installed, pending activation");
            Check(ready.WindowsCommand=="& '"+Host+"' //nologo //B '"+Slmgr+"' /ato","fixed Windows command");
            Check(ready.Windows.Host==Host && ready.Windows.Arguments=="//nologo //B \""+Slmgr+"\" /ato","direct Windows host");
            var quoted=LicenseTools.Assess(pending,@"C:\Win'dows\System32",path=>true);
            Check(quoted.WindowsCommand.StartsWith(@"& 'C:\Win''dows\System32\cscript.exe' ",StringComparison.Ordinal),
                "escaped PowerShell single quotes");
            Check(LicenseTools.Result(ready.Windows,null,0).Contains("не подтверждена"),"zero exit alone is insufficient");
            Check(LicenseTools.Result(ready.Windows,Guid.NewGuid(),0).Contains("не подтверждена"),"different activation ID");
            windows.Status=1;
            var active=read(pending);
            Check(!active.CanActivateWindows && active.WindowsCommand=="","no redundant activation");
            Check(LicenseTools.Result(ready.Windows,active.WindowsLicensed,0)==active.WindowsStatus,"verified Windows");
            Check(LicenseTools.Result(ready.Windows,active.WindowsLicensed,1).Contains("не подтверждена"),"tool error");
            windows.Status=0;
            Check(!read(new[]{windows,windows}).CanActivateWindows,"ambiguous Windows edition");
            windows.AddOn=true;
            Check(!read(pending).CanActivateWindows,"Windows add-on");
            windows.AddOn=false;
            windows.Status=7;
            Check(!read(pending).CanActivateWindows,"unknown Windows status");
            windows.Status=0;
            files.Remove(Slmgr);
            Check(!read(pending).CanActivateWindows,"no Microsoft script");
            files.Add(Slmgr);
            files.Remove(Host);
            Check(!read(pending).CanActivateWindows,"no cscript host");
            return passed;
        }
    }
}
