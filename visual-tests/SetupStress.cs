using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DriverScope
{
    // Every service is replaced before the window is created. Delayed responses are
    // completed explicitly on the STA so failures and cancellation are repeatable.
    internal static class SetupStress
    {
        static int checks, windows;
        static void Check(bool ok,string message)
        {
            if(!ok) throw new Exception("Setup stress: "+message);
            ++checks;
        }
        static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
        }
        static void Click(Button button)
        {
            // Deliberately replay routed clicks even on blocked controls, as for queued input.
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static LicenseInfo License()
        {
            return new LicenseInfo {WindowsStatus="Test",Windows=new LicenseTools.Request {Host="stub",Script="stub"}};
        }
        static SetupServices Fake()
        {
            return new SetupServices {
                Elevated=()=>false,HasManager=()=>true,
                Installed=a=>Task.FromResult(false),
                Install=a=>Task.FromResult(new AppInstallResult("Test",true)),
                Scan=()=>Task.FromResult(DiskReview.Preview()),
                Licenses=()=>Task.FromResult(License()),Confirm=(owner,text)=>false,
                Windows=()=>Task.FromResult("Test"),Shell=()=>{}
            };
        }
        sealed class Dialog : IDisposable
        {
            internal readonly Window View;
            internal readonly CheckBox[] Choices;
            internal readonly CheckBox Terms;
            internal Dialog(Window owner,SetupServices fake,bool first=false)
            {
                View=new SetupCenter(owner,first,fake).View;
                View.WindowStartupLocation=WindowStartupLocation.Manual;
                View.ShowActivated=View.ShowInTaskbar=false;
                View.Left=View.Top=-16000;
                View.Show();
                View.UpdateLayout();
                ++windows;
                Terms=Get<CheckBox>("AcceptTerms");
                Choices=Get<StackPanel>("ProgramsList").Children.Cast<Border>()
                    .Select(row=>((DockPanel)row.Child).Children.OfType<CheckBox>().Single()).ToArray();
                Check(Choices.Length==5 && Choices.All(c=>c.IsChecked==false) && Terms.IsChecked==false,
                    "clean selection and consent on open");
                Check((string)Button("SetupClose").Content==(first?"Пропустить":"Закрыть"),"close caption");
            }
            internal T Get<T>(string id) where T:class { return (T)View.FindName(id); }
            internal Button Button(string id) { return Get<Button>(id); }
            internal void Press(string id) { Click(Button(id)); }
            internal void Page(string id) { Get<RadioButton>(id).IsChecked=true; }
            internal string Status { get {return Get<TextBlock>("SetupStatus").Text;} }
            internal Button Activation()
            {
                View.UpdateLayout();
                var card=(StackPanel)((Border)Get<StackPanel>("LicenseCards").Children[0]).Child;
                var button=card.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<Button>())
                    .Single(b=>AutomationProperties.GetAutomationId(b)=="ActivateWindows");
                Check(button.IsVisible && button.IsEnabled,"active card visible before click");
                return button;
            }
            public void Dispose()
            {
                if(View.IsVisible)View.Close();
                Check(!View.IsVisible,"window released");
            }
        }
        static void Selections(Window owner)
        {
            for(int flags=0;flags<4;++flags)
            for(int mask=0;mask<32;++mask)
            {
                bool elevated=(flags&1)!=0, manager=(flags&2)!=0;
                var f=Fake();
                int installed=mask, calls=0;
                var catalog=AppPackages.Catalog();
                f.Elevated=()=>elevated; f.HasManager=()=>manager;
                f.Installed=a=>Task.FromResult((installed&(1<<Array.IndexOf(catalog,a)))!=0);
                f.Install=a=>{++calls;return Task.FromResult(new AppInstallResult("Test",true));};
                using(var d=new Dialog(owner,f,(mask&1)==0))
                {
                    for(int i=0;i<5;++i)
                        Check(d.Choices[i].IsEnabled==(manager && !elevated && (mask&(1<<i))==0),"privilege/installed mask");
                    d.Press("ChooseAllApps");
                    Check(d.Choices.All(c=>c.IsChecked==c.IsEnabled),"select only eligible programs");
                    d.Press("InstallApps");
                    Check(calls==0 && !d.Button("InstallApps").IsEnabled,"blocked until consent");
                    if(d.Terms.IsEnabled)
                    {
                        d.Terms.IsChecked=true;
                        Check(d.Button("InstallApps").IsEnabled,"eligible after consent");
                        d.Page("DiskPage"); d.Page("ProgramsPage");
                        Check(!d.Button("InstallApps").IsEnabled && d.Terms.IsChecked==false,"consent across tabs");
                        d.Terms.IsChecked=true;
                        d.Press("ChooseAllApps");
                        Check(d.Terms.IsChecked==false && !d.Button("InstallApps").IsEnabled,"bulk deselection revokes consent");
                        // All nonempty subsets of the eligible programs for this installation mask.
                        int eligible=(~mask)&31;
                        for(int selected=eligible;selected!=0;selected=(selected-1)&eligible)
                        {
                            for(int i=0;i<5;++i)d.Choices[i].IsChecked=(selected&(1<<i))!=0;
                            Check(!d.Button("InstallApps").IsEnabled && d.Terms.IsChecked==false,"consent tied to exact subset");
                            bool store=Enumerable.Range(0,5).Any(i=>d.Choices[i].IsChecked==true && catalog[i].Source=="msstore");
                            Check((d.Get<TextBlock>("StoreNotice").Visibility==Visibility.Visible)==store,"store notice for subset");
                            d.Terms.IsChecked=true;
                            Check(d.Button("InstallApps").IsEnabled,"allow eligible subset");
                        }
                        Check(calls==0,"selection alone started an install");
                    }
                }
            }
        }
        static void Queue(Window owner)
        {
            // Exercise every possible position for a slow or failing package.
            foreach(string issue in new[]{"ok","already","error","throw","cancel","restart","timeout","stop","close"})
            for(int position=0;position<5;++position)
            {
                var pending=new TaskCompletionSource<AppInstallResult>();
                var calls=new List<string>();
                var f=Fake();
                f.Install=a=>{
                    calls.Add(a.Id);
                    return calls.Count==position+1?pending.Task:Task.FromResult(new AppInstallResult("OK",true));
                };
                using(var d=new Dialog(owner,f))
                {
                    d.Press("ChooseAllApps");
                    d.Terms.IsChecked=true;
                    d.Press("InstallApps");
                    for(int i=0;i<12;++i)d.Press("InstallApps");
                    Check(calls.Count==position+1 && d.Choices.All(c=>!c.IsEnabled),"single queue in flight");
                    Check(!d.Get<RadioButton>("DiskPage").IsEnabled && !d.Terms.IsEnabled,"freeze inputs during install");
                    if(issue=="stop" || issue=="close")
                    {
                        if(issue=="stop")d.Press("SetupClose");else d.View.Close();
                        Check(d.View.IsVisible && !d.Button("SetupClose").IsEnabled,"wait for active package");
                    }
                    if(issue=="cancel")pending.SetCanceled();
                    else if(issue=="throw")pending.SetException(new InvalidOperationException("test error"));
                    else if(issue=="timeout")pending.SetResult(AppInstallResult.Timeout());
                    else pending.SetResult(new AppInstallResult("test",issue!="error" && issue!="already",issue=="already",issue=="restart"));
                    Pump();
                    bool halt=issue=="stop" || issue=="close" || issue=="restart" || issue=="timeout";
                    Check(calls.SequenceEqual(AppPackages.Catalog().Take(halt?position+1:5).Select(a=>a.Id)),
                        "unexpected queue position "+issue+" "+position);
                    Check(d.Terms.IsChecked==false && !d.Button("InstallApps").IsEnabled && d.Button("SetupClose").IsEnabled,
                        "reset inputs after "+issue);
                    Check(d.Choices[position].IsEnabled==(issue=="error" || issue=="throw" || issue=="cancel"),
                        "retry selection "+issue);
                    if(issue=="timeout")
                    {
                        string warning=d.Status;
                        d.Page("DiskPage"); d.Page("ProgramsPage");
                        Check(!d.Terms.IsEnabled && d.Status==warning && warning.Contains("WinGet"),"timeout warning lost on return");
                    }
                }
            }
        }
        static void Overlap(Window owner)
        {
            for(int i=0;i<16;++i)
            {
                var f=Fake();
                var inventory=new TaskCompletionSource<bool>();
                var disk=new TaskCompletionSource<DiskCategory[]>();
                var license=new TaskCompletionSource<LicenseInfo>();
                int scans=0, reads=0;
                f.Installed=a=>a.Id=="happ"?inventory.Task:Task.FromResult(false);
                f.Scan=()=>{++scans;return disk.Task;};
                f.Licenses=()=>{++reads;return license.Task;};
                using(var d=new Dialog(owner,f))
                {
                    for(int j=0;j<20;++j)
                    {
                        d.Page("ActivationPage"); d.Press("CheckLicense");
                        d.Page("DiskPage"); d.Press("AnalyzeDisk");
                        d.Page("ProgramsPage");
                    }
                    Check(scans==1 && reads==1 && d.Choices.All(c=>!c.IsEnabled),"coalesce delayed work");
                    bool closed=(i&1)!=0;
                    if(closed)d.View.Close();
                    if((i&2)!=0)inventory.SetException(new UnauthorizedAccessException());
                    else inventory.SetResult(true);
                    Pump();
                    string status=d.Status;
                    if((i&4)!=0)license.SetCanceled();else license.SetResult(License());
                    if((i&8)!=0)disk.SetException(new InvalidOperationException());else disk.SetResult(DiskReview.Preview());
                    Pump();
                    Check(d.Status==status && d.View.IsVisible!=closed,"late results overwrote visible state");
                    if(!closed)
                    {
                        Check(d.Button("AnalyzeDisk").IsEnabled && d.Button("CheckLicense").IsEnabled,"retry after delayed work");
                        Check(d.Choices[2].IsEnabled==((i&2)!=0),"inventory result applied once");
                    }
                }
            }
        }
        static void Activation(Window owner)
        {
            var f=Fake();
            int calls=0, prompts=0;
            var pending=new TaskCompletionSource<string>();
            f.Windows=()=>{++calls;return pending.Task;};
            using(var d=new Dialog(owner,f))
            {
                d.Page("ActivationPage");
                var activate=d.Activation();
                f.Confirm=(w,text)=>{
                    if(++prompts==1)
                    {
                        owner.Dispatcher.BeginInvoke(new Action(()=>Click(activate)));
                        Pump();
                    }
                    return true;
                };
                Click(activate);
                for(int i=0;i<16;++i)Click(activate);
                d.View.Close();
                bool retained=d.View.IsVisible && !d.Button("SetupClose").IsEnabled;
                pending.SetException(new InvalidOperationException("test error"));
                Pump();
                Check(calls==1 && prompts==1,"reentrant confirmation: prompts="+prompts+", calls="+calls);
                Check(retained && d.Button("SetupClose").IsEnabled && d.Status.Contains("test error"),"recovery after failure");
            }
        }
        static void Shell(Window owner)
        {
            var f=Fake();
            int calls=0;
            f.Elevated=()=>true;
            f.Shell=()=>{++calls;};
            using(var d=new Dialog(owner,f))
            {
                d.Page("ActivationPage");
                d.Press("OpenShell");
                Check(!d.Button("OpenShell").IsEnabled && calls==0,"shell offered to elevated process");
            }
        }
        static void ShellFailure(Window owner)
        {
            var f=Fake();
            var pending=new TaskCompletionSource<LicenseInfo>();
            f.Licenses=()=>pending.Task;
            f.Shell=()=>{throw new UnauthorizedAccessException("test shell error");};
            using(var d=new Dialog(owner,f))
            {
                d.Page("ActivationPage");
                d.Press("OpenShell");
                Check(d.Status=="test shell error","missing shell error");
                pending.SetResult(License());
                Pump();
                Check(d.Status=="test shell error","late license check hid shell failure");
            }
        }
        static void StaleCard(Window owner)
        {
            var f=Fake();
            int calls=0,prompts=0,reads=0;
            f.Confirm=(w,text)=>{++prompts;return true;};
            f.Windows=()=>{++calls;return Task.FromResult("done");};
            f.Licenses=()=>Task.FromResult(++reads==1?License():new LicenseInfo {WindowsStatus="done"});
            using(var d=new Dialog(owner,f))
            {
                d.Page("ActivationPage");
                var button=d.Activation();
                Click(button);
                Pump();
                Check(!button.IsVisible && calls==1,"obsolete card removed on refresh");
                Click(button);
                Check(calls==1 && prompts==1,"stale button repeated confirmed action");
            }
        }
        static void IdentityFailure(Window owner)
        {
            foreach(var error in new Exception[] {new System.Security.SecurityException(),new UnauthorizedAccessException(),
                new System.ComponentModel.Win32Exception(5)})
            {
                var f=Fake();
                f.Elevated=()=>{throw error;};
                Exception failure=null;
                DispatcherUnhandledExceptionEventHandler capture=(sender,e)=>{
                    if(e.Exception==error){failure=e.Exception;e.Handled=true;}
                };
                owner.Dispatcher.UnhandledException+=capture;
                try
                {
                    using(var d=new Dialog(owner,f))
                    {
                        Pump();
                        Check(failure==null,"unhandled exception when identity check denied");
                        Check(!d.Button("InstallApps").IsEnabled && !d.Button("OpenShell").IsEnabled &&
                            d.Choices.All(c=>!c.IsEnabled),"sensitive actions blocked without identity");
                        Check(d.Get<FrameworkElement>("NoManager").IsVisible && d.Button("SetupClose").IsEnabled,
                            "show failure without trapping the user");
                    }
                }
                finally {owner.Dispatcher.UnhandledException-=capture;}
            }
        }
        public static int Run(Window owner)
        {
            checks=windows=0;
            var errors=new List<string>();
            int initial=owner.OwnedWindows.Count;
            foreach(Action<Window> group in new Action<Window>[] {Selections,Queue,Overlap,Activation,Shell,
                ShellFailure,StaleCard,IdentityFailure})
            {
                try {group(owner);}
                catch(Exception ex) {errors.Add(group.Method.Name+" "+ex);}
                Pump();
            }
            if(errors.Count!=0) throw new Exception(String.Join(Environment.NewLine,errors));
            Check(owner.OwnedWindows.Count==initial,"orphaned dialogs");
            Console.WriteLine("Setup stress passed: {0} dialogs, {1} checks.",windows,checks);
            return checks;
        }
    }
}
