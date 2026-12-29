using System;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;

namespace DriverScope
{
    // The test suite supplies in-memory implementations for these operations.
    internal sealed class SetupServices
    {
        internal Func<bool> HasManager=()=>AppPackages.WingetAvailable;
        internal Func<bool> Elevated=delegate {
            using (var user=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        };
        internal Func<AppPackage,Task<bool>> Installed=AppPackages.IsInstalledAsync;
        internal Func<AppPackage,Task<AppInstallResult>> Install=AppPackages.InstallAsync;
        internal Func<Task<LicenseInfo>> Licenses=LicenseTools.ReadAsync;
        internal Func<Task<string>> Windows=LicenseTools.ActivateWindowsAsync;
        internal Action Shell=LicenseTools.OpenPowerShell;
        internal Func<Task<DiskCategory[]>> Scan=()=>Task.Run(()=>DiskReview.Scan());
        internal Func<bool,bool,bool,Task<DiskCleanResult>> Clean=(temp,thumbs,shaders)=>Task.Run(()=>DiskCleanup.Run(temp,thumbs,shaders));
        internal Func<Task<string>> EmptyBin=()=>Task.Run(()=>DiskReview.EmptyBin());
        internal Func<Task<ProcessSnapshot>> Processes=()=>Task.Run(()=>ProcessReview.Scan());
        internal Func<ProcessEntry,Task<ProcessOutcome>> Trim=entry=>Task.Run(()=>ProcessReview.Trim(entry));
        internal Func<ProcessEntry,Task<ProcessOutcome>> CloseProcess=entry=>Task.Run(()=>ProcessReview.Close(entry));
        internal Func<Window,string,bool> ConfirmMaintenance=(owner,text)=>MessageBox.Show(owner,text,"Подтверждение · driv",
            MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        internal Func<Window,string,bool> Confirm=(owner,text)=>MessageBox.Show(owner,text,"Активация · driv",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
}
