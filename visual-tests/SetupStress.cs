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
                Scan=()=>Task.FromResult(MaintenanceSamples.Disk()),
                Clean=(temp,thumbs,shaders)=>Task.FromResult(new DiskCleanResult()),
                EmptyBin=()=>Task.FromResult("Test"),
                ConfirmMaintenance=(owner,text)=>false,
                Processes=()=>Task.FromResult(MaintenanceSamples.Memory()),
                Trim=p=>Task.FromResult(new ProcessOutcome {Message="Test"}),
                CloseProcess=p=>Task.FromResult(new ProcessOutcome {Message="Test"}),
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
            internal CheckBox Toggle(string id) { return MaintenanceSamples.Toggle(View,id); }
            internal ListBox Processes { get {return Get<ListBox>("ProcessList");} }
            internal void SelectProcess(int index) { Processes.SelectedIndex=index; Pump(); }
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
                    Check(!d.Get<RadioButton>("DiskPage").IsEnabled && !d.Get<RadioButton>("MemoryPage").IsEnabled &&
                        !d.Terms.IsEnabled,"freeze inputs during install");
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
        static void CleanSelections(Window owner)
        {
            for(int mask=0;mask<16;mask++)
            {
                var f=Fake();
                var calls=new List<string>();
                f.ConfirmMaintenance=(w,message)=>{calls.Add("ask");return true;};
                f.EmptyBin=()=>{calls.Add("bin");return Task.FromResult("Test");};
                f.Clean=(temp,thumbs,shaders)=>{
                    calls.Add(((temp?1:0)|(thumbs?2:0)|(shaders?4:0)).ToString());
                    return Task.FromResult(new DiskCleanResult {Count=3,Bytes=1024});
                };
                using(var d=new Dialog(owner,f))
                {
                    d.Press("CleanDisk");
                    d.Page("DiskPage");
                    int bit=1;
                    foreach(var name in new[]{"CleanTemp","CleanThumbs","CleanShaders","CleanBin"})
                    {
                        d.Toggle(name).IsChecked=(mask&bit)!=0;
                        bit*=2;
                    }
                    Check(calls.Count==0 && d.Button("CleanDisk").IsEnabled==(mask!=0),"clean selection "+mask);
                    d.Press("CleanDisk");
                    var expected=new List<string>();
                    if((mask&8)!=0)expected.AddRange(new[]{"ask","bin"});
                    if((mask&7)!=0)expected.Add((mask&7).ToString());
                    Check(calls.SequenceEqual(expected),"cleanup applied wrong categories for "+mask);
                    Check(d.Toggle("CleanBin").IsChecked==false,"recycle choice survived confirmation");
                }
            }
        }

        static void CleanupWork(Window owner)
        {
            foreach(var outcome in new[]{"ok","skip","error","cancel"})
            {
                var f=Fake();
                var pending=new TaskCompletionSource<DiskCleanResult>();
                int calls=0,scans=0,prompts=0,bins=0;
                f.Clean=(a,b,c)=>{++calls;return pending.Task;};
                f.EmptyBin=()=>{++bins;return Task.FromResult("Test");};
                f.Scan=()=>{++scans;return Task.FromResult(MaintenanceSamples.Disk());};
                using(var d=new Dialog(owner,f))
                {
                    d.Page("DiskPage");
                    d.Toggle("CleanBin").IsChecked=true;
                    f.ConfirmMaintenance=(w,text)=>{
                        if(++prompts==1){d.Press("CleanDisk");Pump();}
                        return true;
                    };
                    d.Press("CleanDisk");
                    for(int i=0;i<16;i++){d.Press("CleanDisk");d.Press("AnalyzeDisk");}
                    Check(calls==1 && bins==1 && scans==0 && prompts==1,"reentrant clean, scan or bin confirmation");
                    Check(!d.Button("CleanDisk").IsEnabled && !d.Get<RadioButton>("MemoryPage").IsEnabled &&
                        !d.Toggle("CleanTemp").IsEnabled,"freeze cleanup controls");
                    d.View.Close();
                    Check(d.View.IsVisible,"pending cleanup abandoned on close");
                    if(outcome=="error")pending.SetException(new UnauthorizedAccessException("Test failure"));
                    else if(outcome=="cancel")pending.SetCanceled();
                    else pending.SetResult(new DiskCleanResult{Count=8,Bytes=37*1024*1024,
                        Partial=outcome=="skip",Skipped=outcome=="skip"?2:0});
                    Pump();
                    string result=d.Get<TextBlock>("DiskResult").Text;
                    Check(d.Button("CleanDisk").IsEnabled && d.Button("SetupClose").IsEnabled &&
                        d.Button("AnalyzeDisk").IsEnabled && !String.IsNullOrWhiteSpace(result),"cleanup recovery "+outcome);
                    if(outcome=="skip")Check(result.Contains("37 МБ") && result.Contains("2"),"missing skipped files");
                    d.Page("ProgramsPage");
                    d.Press("CleanDisk");
                    Check(calls==1 && bins==1 && prompts==1,"hidden cleanup page executed");
                }
            }
        }

        static void MemoryWork(Window owner)
        {
            foreach(bool closing in new[]{false,true})
            foreach(string outcome in new[]{"ok","rejected","throw","cancel"})
            {
                var f=Fake();
                int reads=0,prompts=0;
                var calls=new List<int>();
                var work=new TaskCompletionSource<ProcessOutcome>();
                f.Processes=()=>{++reads;return Task.FromResult(MaintenanceSamples.Memory());};
                f.Trim=p=>{calls.Add(p.Pid);return work.Task;};
                f.CloseProcess=p=>{calls.Add(-p.Pid);return work.Task;};
                string action=closing?"CloseProcess":"TrimMemory";
                using(var d=new Dialog(owner,f))
                {
                    d.Page("MemoryPage");
                    d.SelectProcess(0);
                    f.ConfirmMaintenance=(w,message)=>{
                        if(++prompts==1){d.Press(action);Pump();}
                        return true;
                    };
                    d.Press(action);
                    for(int i=0;i<16;++i)
                    {
                        d.Press("RefreshMemory");d.Press("CloseProcess");d.Press("TrimMemory");
                    }
                    Check(reads==1 && prompts==(closing?1:0) && calls.SequenceEqual(new[]{closing?-9201:9201}),
                        "memory action reentered or used wrong process");
                    Check(!d.Processes.IsEnabled && !d.Get<RadioButton>("DiskPage").IsEnabled &&
                        !d.Button("RefreshMemory").IsEnabled,"process action did not freeze input");
                    d.View.Close();
                    Check(d.View.IsVisible,"pending action abandoned on close");
                    if(outcome=="throw")work.SetException(new InvalidOperationException("Test failure"));
                    else if(outcome=="cancel")work.SetCanceled();
                    else work.SetResult(new ProcessOutcome{Success=outcome=="ok",Message=outcome});
                    Pump();
                    var result=d.Get<TextBlock>("MemoryResult").Text;
                    Check(d.Button("SetupClose").IsEnabled && d.Button("RefreshMemory").IsEnabled &&
                        d.Processes.IsEnabled && !String.IsNullOrWhiteSpace(result),"process error recovery "+outcome);
                    if(outcome=="ok" || outcome=="rejected")
                        Check(reads==2 && result.Contains(outcome),"refresh lost outcome "+outcome);
                    d.Page("ProgramsPage");
                    d.Press("CloseProcess");d.Press("TrimMemory");
                    Check(calls.Count==1,"hidden process action ran");
                }
            }
        }

        static void LateProcesses(Window owner)
        {
            foreach(string mode in new[]{"error","cancel","close","switch","empty"})
            {
                var f=Fake();
                int reads=0,actions=0;
                var pending=new TaskCompletionSource<ProcessSnapshot>();
                f.Processes=()=>++reads==2?pending.Task:Task.FromResult(MaintenanceSamples.Memory());
                f.ConfirmMaintenance=(w,text)=>true;
                f.Trim=f.CloseProcess=p=>{++actions;return Task.FromResult(new ProcessOutcome());};
                using(var d=new Dialog(owner,f))
                {
                    d.Page("MemoryPage");
                    d.SelectProcess(0);
                    d.Press("RefreshMemory");
                    for(int i=0;i<12;i++)
                    {
                        d.Press("RefreshMemory");d.Press("TrimMemory");d.Press("CloseProcess");
                    }
                    Check(reads==2 && actions==0,"allowed process actions during refresh");
                    if(mode=="switch")d.Page("ProgramsPage");
                    if(mode=="close")d.View.Close();
                    string status=d.Status;
                    if(mode=="cancel")pending.SetCanceled();
                    else if(mode=="error")pending.SetException(new InvalidOperationException("Test failure"));
                    else if(mode=="empty")pending.SetResult(new ProcessSnapshot());
                    else pending.SetResult(MaintenanceSamples.Memory());
                    Pump();
                    if(mode=="close" || mode=="switch")
                        Check(status==d.Status && d.View.IsVisible==(mode=="switch"),"late process result replaced active page");
                    else
                    {
                        Check(d.Button("RefreshMemory").IsEnabled && !d.Button("CloseProcess").IsEnabled &&
                            !d.Button("TrimMemory").IsEnabled,"failed refresh kept stale process actions");
                        var empty=d.Get<TextBlock>("NoProcesses");
                        Check(d.Processes.Items.Count==0 && empty.Visibility==Visibility.Visible &&
                            !String.IsNullOrWhiteSpace(empty.Text) && !empty.Text.Contains("Загрузка"),
                            "stale loading indicator after "+mode);
                        d.Press("RefreshMemory");
                        Check(reads==3 && d.Processes.Items.Count==4,"memory refresh retry");
                    }
                }
            }
        }

        static void MemoryRows(Window owner)
        {
            var f=Fake();
            var sample=MaintenanceSamples.Memory();
            sample.Items.Reverse();
            sample.Items[0].Bytes=sample.Items[1].Bytes;
            sample.Partial=true;
            f.Processes=()=>Task.FromResult(sample);
            using(var d=new Dialog(owner,f))
            {
                d.Page("MemoryPage");
                Check(d.Processes.Items.Cast<ProcessEntry>().Select(p=>p.Pid).SequenceEqual(new[]{9201,9202,9203,9204}),
                    "memory sort and PID tie break");
                Check(d.Get<TextBlock>("MemoryInfo").Text.Contains("Неполные"),"silent partial process list");
                var filter=d.Get<TextBox>("ProcessFilter");
                var hung=d.Get<CheckBox>("OnlyHung");
                for(int i=0;i<32;++i)
                {
                    d.SelectProcess(0);
                    filter.Text=i%2==0?" 9202 ":"бРаУзЕр";
                    hung.IsChecked=true;
                    Check(d.Processes.Items.Count==1 && ((ProcessEntry)d.Processes.Items[0]).Pid==9202 &&
                        !d.Button("CloseProcess").IsEnabled && !d.Button("TrimMemory").IsEnabled,"filter kept old target");
                    filter.Clear();
                    hung.IsChecked=false;
                    Check(d.Processes.Items.Count==4 && d.Processes.SelectedItem==null,"filter reset changed selection");
                }
            }
        }

        static void MaintenanceGuards(Window owner)
        {
            foreach(bool elevated in new[]{true,false})
            {
                var f=Fake();
                f.Elevated=()=>{if(!elevated)throw new UnauthorizedAccessException();return true;};
                int actions=0;
                f.ConfirmMaintenance=(w,text)=>{++actions;return true;};
                f.Trim=f.CloseProcess=p=>{++actions;return Task.FromResult(new ProcessOutcome());};
                f.Clean=(a,b,c)=>{++actions;return Task.FromResult(new DiskCleanResult());};
                f.EmptyBin=()=>{++actions;return Task.FromResult("Test");};
                using(var d=new Dialog(owner,f))
                {
                    d.Page("DiskPage");
                    d.Press("CleanDisk");
                    Check(!d.Button("CleanDisk").IsEnabled && actions==0,"cleanup privilege gate");
                    d.Page("MemoryPage");
                    if(d.Processes.Items.Count>0)d.SelectProcess(0);
                    d.Press("TrimMemory");d.Press("CloseProcess");
                    Check(!d.Button("TrimMemory").IsEnabled && !d.Button("CloseProcess").IsEnabled &&
                        actions==0,"memory privilege gate");
                }
            }
        }

        static void StaleProcess(Window owner)
        {
            foreach(string action in new[]{"TrimMemory","CloseProcess"})
            {
                var f=Fake();
                int actions=0,prompts=0;
                f.ConfirmMaintenance=(w,text)=>{++prompts;return true;};
                f.Trim=f.CloseProcess=p=>{++actions;return Task.FromResult(new ProcessOutcome{Message="Test"});};
                using(var d=new Dialog(owner,f))
                {
                    d.Page("MemoryPage");
                    d.SelectProcess(0);
                    Check(d.Button(action).IsEnabled,"initial target "+action);
                    d.View.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>d.Press(action)));
                    d.Processes.SelectedIndex=1;
                    Pump();
                    Check(prompts==0 && actions==0,"queued action targeted a different process");
                    d.SelectProcess(3);
                    d.Press("CloseProcess");
                    Check(!d.Button("CloseProcess").IsEnabled && d.Button("TrimMemory").IsEnabled &&
                        actions==0 && prompts==0,"process without window cannot be closed");
                    d.SelectProcess(0);
                    f.ConfirmMaintenance=(w,text)=>{d.SelectProcess(1);return true;};
                    d.Press("CloseProcess");
                    Check(actions==0,"selection change during close confirmation");
                    d.View.Close();
                    d.Press(action);
                    Check(actions==0,"action after disposal");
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
            foreach(Action<Window> group in new Action<Window>[] {Selections,Queue,Overlap,CleanSelections,
                CleanupWork,MemoryWork,LateProcesses,MemoryRows,MaintenanceGuards,StaleProcess,Activation,Shell,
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
