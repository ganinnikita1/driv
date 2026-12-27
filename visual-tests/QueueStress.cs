using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DriverScope
{
    // Called only by the generated test copies of Program.cs and Vendors.cs.
    internal static class QueueFixtures
    {
        internal static ComputerSnapshot Snapshot;
        internal static List<DriverOffer> Offers;
        internal static VendorResult Vendor;
        internal static bool FailInventory, FailWindows;
        internal static int Reads, Searches;
        internal static int Links, Packages, Components;
        internal static bool FailCatalog;
        internal static VendorResult ComputerPackage;
        internal static TimeSpan CatalogLimit=TimeSpan.FromSeconds(6),UpdateLimit=TimeSpan.FromSeconds(6);
        internal static readonly ManualResetEventSlim UpdateEntered=new ManualResetEventSlim();
        internal static readonly ManualResetEventSlim UpdateReleased=new ManualResetEventSlim(true);
        internal static readonly ManualResetEventSlim UpdateReturned=new ManualResetEventSlim();
        internal static readonly ManualResetEventSlim Entered=new ManualResetEventSlim();
        internal static readonly ManualResetEventSlim Released=new ManualResetEventSlim(true);
        internal static readonly ManualResetEventSlim Returned=new ManualResetEventSlim();
        internal static readonly ManualResetEventSlim Ready=new ManualResetEventSlim(true);
        internal static void Link(string url) { ++Links; }
        internal static bool Details(Review selected) { ++Packages;return false; }
        internal static ComputerSnapshot Inventory()
        {
            Interlocked.Increment(ref Reads);
            if(!Ready.Wait(4000))throw new TimeoutException("Test gate");
            if(FailInventory)throw new InvalidOperationException("Synthetic inventory failure");
            return Snapshot;
        }
        internal static List<DriverOffer> Windows()
        {
            Interlocked.Increment(ref Searches);
            var offers=Offers;
            UpdateEntered.Set();
            try
            {
                if(!UpdateReleased.Wait(8000))throw new TimeoutException("Test update gate");
                if(FailWindows)throw new InvalidOperationException("Synthetic update failure");
                return offers;
            }
            finally {UpdateReturned.Set();}
        }
        internal static List<VendorResult> Catalog(ComputerSnapshot snapshot,bool component)
        {
            var item=component?Vendor:ComputerPackage;
            if(component)
            {
                Interlocked.Increment(ref Components);
                Entered.Set();
                try
                {
                    if(!Released.Wait(8000))throw new TimeoutException("Test catalog gate");
                    if(FailCatalog)throw new InvalidOperationException("Synthetic catalog failure");
                }
                finally {Returned.Set();}
            }
            return item==null ? new List<VendorResult>() : new List<VendorResult>{item};
        }
    }

    internal sealed partial class Dashboard
    {
        internal string PreviewSupportUrl { get {return supportUrl;} }
        internal void PreviewAutomatic() {ScanCore(true,false,true);}
        internal void PreviewCanceledOperation()
        {
            // Same state transitions as returning from a denied elevation. No child is created.
            SetBusy(true,"Test","Test");
            UpdateStatus();
        }
    }

    internal static partial class QueueInterfaceChecks
    {
        static int assertions, previews;
        static readonly List<WeakReference> boards=new List<WeakReference>(), dialogs=new List<WeakReference>();
        static readonly Stopwatch elapsed=Stopwatch.StartNew();
        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr hProcess,uint flags);
        static void Guard(object unused)
        {
            using(var p=Process.GetCurrentProcess())
                if(elapsed.Elapsed.TotalSeconds>165 || p.PrivateMemorySize64>512L*1024*1024 ||
                    p.HandleCount>2200 || GetGuiResources(p.Handle,0)>1400 || GetGuiResources(p.Handle,1)>1400)
                {
                    Console.Error.WriteLine("Queue test stopped at its time or resource limit.");
                    Environment.Exit(4);
                }
        }
        static void Expect(bool ok,string message)
        {
            if(!ok)throw new Exception("Queue stress: "+message);
            ++assertions;
        }
        static void Idle()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
        }
        static ComputerSnapshot Machine(params Device[] devices)
        {
            return new ComputerSnapshot { Model="Test computer", OS="Windows 11", Cpu="Demo", RamGB=8,
                Devices=devices.ToList(),Disconnected=new List<Device>() };
        }
        static void Inspect(Action<QueueTestWindow,FrameworkElement> probe)
        {
            Expect(QueueTestWindow.Inspect==null,"missing previous preview");
            QueueTestWindow.Inspect=(w,root)=>{
                ++previews;
                dialogs.Add(new WeakReference(w));
                probe(w,root);
            };
        }
        static void PumpScan(Window window)
        {
            var clock=Stopwatch.StartNew();
            var refresh=(Button)window.FindName("Refresh");
            while(!refresh.IsEnabled && clock.ElapsedMilliseconds<6000) {Idle();Thread.Sleep(2);}
            Idle();
            Expect(refresh.IsEnabled && ((Button)window.FindName("Scan")).IsEnabled,"search left locked");
            Expect(QueueTestWindow.Inspect==null,"search did not display the expected preview");
        }
        static void Fire(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        static void Recovery(Dashboard board,ComputerSnapshot pc,List<DriverOffer> offers)
        {
            var window=board.Window;
            var all=(Button)window.FindName("UpdateAll");
            var refresh=(Button)window.FindName("Refresh");
            var cards=(ItemsControl)window.FindName("Cards");
            var vendors=(ItemsControl)window.FindName("VendorCards");
            var machine=(Border)window.FindName("Machine");
            var model=(TextBlock)window.FindName("Pc");
            var specs=(TextBlock)window.FindName("Specs");
            var oem=(Button)window.FindName("Oem");
            var prior=Machine(pc.Devices.ToArray());
            prior.Model="Dell Sample";
            prior.OS="Windows 10";
            prior.Cpu="Prior CPU";
            pc.Model="Lenovo Sample";
            QueueFixtures.Snapshot=pc;
            QueueFixtures.Offers=offers;
            QueueFixtures.Vendor=null;
            QueueFixtures.FailInventory=true;
            board.Display(prior,null);
            Idle();
            string brand;
            Expect(oem.Visibility==Visibility.Visible && board.PreviewSupportUrl==Support.ForComputer(prior.Model,out brand) &&
                ((string)oem.Content).Contains("Dell") && (string)model.ToolTip==prior.Model &&
                ((string)machine.ToolTip).Contains(prior.Model) && ((string)specs.ToolTip).Contains(prior.Cpu),"seed previous inventory");
            int scans=QueueFixtures.Reads, searches=QueueFixtures.Searches;
            QueueFixtures.Ready.Reset();
            try
            {
                Click(all);
                Expect(!refresh.IsEnabled && !all.IsEnabled,"busy controls");
                for(int i=0;i<20;i++)Fire(all);
            }
            finally {QueueFixtures.Ready.Set();}
            PumpScan(window);
            Expect(!all.IsEnabled && cards.Items.Count==0 && vendors.Items.Count==0,"inventory failure retained packages");
            Expect(model.Text=="Этот компьютер" && (string)model.ToolTip==model.Text && specs.Text=="" &&
                specs.ToolTip==null && machine.ToolTip==null,"stale model or tooltip after inventory failure");
            Expect(oem.Visibility==Visibility.Collapsed && oem.Content==null && board.PreviewSupportUrl==null,
                "stale OEM action after inventory failure");
            Expect(QueueFixtures.Reads==scans+1 && QueueFixtures.Searches==searches,"duplicate scan or lookup on failure");
            QueueFixtures.FailInventory=false;
            QueueFixtures.Snapshot=Machine();
            Click(refresh);
            PumpScan(window);
            Expect(all.IsEnabled && ((ListBox)window.FindName("Rows")).Items.Count==0,"empty inventory recovery");
            Expect(oem.Visibility==Visibility.Collapsed && board.PreviewSupportUrl==null,"unknown OEM after recovery");
            QueueFixtures.Snapshot=pc;
            QueueFixtures.FailWindows=true;
            Click(all);
            PumpScan(window);
            Expect(all.IsEnabled && cards.Items.Count==0 && ((TextBlock)window.FindName("UpdateInfo")).Text.Contains("Synthetic"),
                "failed search did not preserve the error");
            Expect(model.Text==pc.Model && (string)model.ToolTip==pc.Model && specs.Text==pc.OS &&
                ((string)specs.ToolTip).Contains(pc.Cpu) && ((string)machine.ToolTip).Contains(pc.Model),
                "local model and tooltips not restored after Windows Update failure");
            Expect(oem.Visibility==Visibility.Visible && ((string)oem.Content).Contains("Lenovo") &&
                board.PreviewSupportUrl==Support.ForComputer(pc.Model,out brand),"restored wrong OEM action");
            var a=pc.Devices[0];
            QueueFixtures.Vendor=new VendorResult{ Brand="Intel",Package=true,Kind="intel-exe",Current=a.Version,
                DeviceId=a.Id,Title="Intel sample",NativeVersion="3.1.0.3",Url="https://www.intel.com/",
                DownloadUrl="https://downloadmirror.intel.com/999999/WiFi-Sample.exe"};
            Inspect((w,root)=>{
                Expect(Text(root,"Показаны только предложения производителей.") &&
                    Controls<CheckBox>(root).Count()==1,"partial search warning and vendor offer");
                Click(Button(root,"Отмена"));
            });
            Click(all);
            PumpScan(window);
            Expect(all.IsEnabled && cards.Items.Count==0 && vendors.Items.Count==1,"partial results");
            string error=((TextBlock)window.FindName("UpdateInfo")).Text;
            board.PreviewCanceledOperation();
            bool keptError=((TextBlock)window.FindName("UpdateInfo")).Text==error &&
                (string)((RadioButton)window.FindName("UpdatesTab")).Tag=="!";
            QueueFixtures.FailWindows=false;
            QueueFixtures.Vendor=null;
            Inspect((w,root)=>{
                Expect(!Text(root,"Показаны только предложения производителей.") &&
                    Controls<CheckBox>(root).Count()==3,"partial packages replaced");
                Click(Button(root,"Отмена"));
            });
            Click(all);
            PumpScan(window);
            Expect(cards.Items.Count==offers.Count && vendors.Items.Count==0 && all.IsEnabled,"full recovery");
            Expect(QueueFixtures.Reads==scans+5 && QueueFixtures.Searches==searches+3,"exact service counts");
            if(boards.Count<=2)CatalogFlow(board,pc,offers,keptError);
            else Expect(keptError,"partial failure lost after canceled operation");
        }
        static void CatalogFlow(Dashboard board,ComputerSnapshot pc,List<DriverOffer> offers,bool keptError)
        {
            var window=board.Window;
            var scan=(Button)window.FindName("Scan");
            var refresh=(Button)window.FindName("Refresh");
            var cards=(ItemsControl)window.FindName("Cards");
            var vendors=(ItemsControl)window.FindName("VendorCards");
            var tab=(RadioButton)window.FindName("VendorsTab");
            var updates=(RadioButton)window.FindName("UpdatesTab");
            var headline=(TextBlock)window.FindName("Headline");
            var issues=new List<string>();
            Action<bool,string> check=(ok,message)=>{++assertions;if(!ok)issues.Add(message);};
            check(keptError,"lost Windows error after canceled operation");
            var d=pc.Devices[0];
            var active=new VendorResult{ Brand="Intel",Package=true,Kind="intel-exe",Current=d.Version,DeviceId=d.Id,
                Title="Late offer",NativeVersion="3.1.0.3",Url="https://www.intel.com/",
                DownloadUrl="https://downloadmirror.intel.com/999999/WiFi-Sample.exe"};
            QueueFixtures.Vendor=active;
            Click(scan);PumpScan(window);
            updates.IsChecked=true;Idle();window.UpdateLayout();
            var package=Controls<Button>(cards).First(b=>b.Tag is Review);
            int visits=QueueFixtures.Packages;
            Fire(package);
            check(QueueFixtures.Packages==visits+1,"active Windows card blocked");
            tab.IsChecked=true;Idle();window.UpdateLayout();
            Fire(package);
            check(QueueFixtures.Packages==visits+1,"hidden Windows card opened");
            var link=Controls<Button>(vendors).Single(b=>b.Tag==active && b.CommandParameter==null);
            int links=QueueFixtures.Links;
            Fire(link);
            check(QueueFixtures.Links==links+1,"active vendor link blocked");
            updates.IsChecked=true;Idle();
            Fire(link);
            check(QueueFixtures.Links==links+1,"hidden vendor link opened");
            Click(refresh);PumpScan(window);
            tab.IsChecked=true;Idle();
            // Deliver an old card click to the same routed handler after a refresh.
            bool stale=false;
            QueueTestWindow.Inspect=(w,root)=>{stale=true;Click(Button(root,"Отмена"));};
            try
            {
                vendors.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,
                    new Button{Tag=active,CommandParameter="install"}));
            }
            finally {QueueTestWindow.Inspect=null;}
            check(!stale,"cleared vendor card opened preview");
            QueueFixtures.ComputerPackage=new VendorResult{Brand="Dell",Package=true,Title="OEM result",Version="1",
                Url="https://www.dell.com/",Kind="oem-pack"};
            QueueFixtures.FailCatalog=true;
            Click(scan);PumpScan(window);
            check(cards.Items.Count==offers.Count && vendors.Items.Contains(QueueFixtures.ComputerPackage) &&
                !((TextBlock)window.FindName("UpdateInfo")).Text.Contains("Synthetic"),"catalog failure lost other sources");
            check((string)tab.Tag=="!" && headline.Text.Contains("частич"),"missing partial status");
            var all=(Button)window.FindName("UpdateAll");
            Inspect((w,root)=>{
                check(Text(root,"Не все каталоги производителей доступны") && !Text(root,"Windows Update не завершил поиск")
                    && Controls<CheckBox>(root).Any(),"partial catalog warning with valid Windows offers");
                Click(Button(root,"Отмена"));
            });
            Click(all);
            QueueFixtures.FailCatalog=false;
            QueueFixtures.Vendor=new VendorResult{Brand="Intel",Status="Каталог недоступен",Title="Unavailable"};
            Click(scan);PumpScan(window);
            check((string)tab.Tag=="!" && headline.Text.Contains("частич"),"unavailable catalog reported complete");
            var computerPackage=QueueFixtures.ComputerPackage;
            QueueFixtures.ComputerPackage=null;
            QueueFixtures.Offers=new List<DriverOffer>();
            Click(scan);PumpScan(window);
            check(((TextBlock)window.FindName("Hint")).Text.Contains("Не все каталоги доступны") && (string)tab.Tag=="!",
                "unavailable catalog reported zero packages");
            Inspect((w,root)=>{
                check(Text(root,"Не все каталоги производителей доступны") && !Controls<CheckBox>(root).Any(),
                    "empty results hid partial catalog warning");
                Click(Button(root,"Закрыть"));
            });
            Click(all);
            QueueFixtures.ComputerPackage=computerPackage;
            QueueFixtures.Offers=offers;
            QueueFixtures.Vendor=active;
            QueueFixtures.Entered.Reset();QueueFixtures.Returned.Reset();QueueFixtures.Released.Reset();
            QueueFixtures.CatalogLimit=TimeSpan.FromMilliseconds(250);
            int queries=QueueFixtures.Components;
            bool bounded=false;
            try
            {
                Click(scan);
                var wait=Stopwatch.StartNew();
                while(!QueueFixtures.Entered.IsSet && wait.ElapsedMilliseconds<2000){Idle();Thread.Sleep(2);}
                check(QueueFixtures.Entered.IsSet,"catalog worker did not start");
                for(int i=0;i<20;i++){tab.IsChecked=true;updates.IsChecked=true;}
                while(!refresh.IsEnabled && wait.ElapsedMilliseconds<2000){Idle();Thread.Sleep(2);}
                bounded=refresh.IsEnabled;
                check(bounded,"hung catalog blocked dashboard");
                if(bounded)
                {
                    check(cards.Items.Count==offers.Count && vendors.Items.Contains(QueueFixtures.ComputerPackage) &&
                        !vendors.Items.Contains(active),"timeout lost current sources");
                    Click(scan);PumpScan(window);
                    check(QueueFixtures.Components==queries+1 && cards.Items.Count==offers.Count,
                        "overlapping catalog worker or lost Windows cards");
                    Click(refresh);PumpScan(window);
                }
            }
            finally {QueueFixtures.Released.Set();QueueFixtures.CatalogLimit=TimeSpan.FromSeconds(6);}
            if(!QueueFixtures.Returned.Wait(2000))throw new TimeoutException("Test catalog did not finish");
            PumpScan(window);
            if(bounded)check(cards.Items.Count==0 && vendors.Items.Count==0,"late catalog repopulated cleared dashboard");
            QueueFixtures.ComputerPackage=null;
            Click(scan);PumpScan(window);
            check(cards.Items.Count==offers.Count && vendors.Items.Contains(active) && (string)tab.Tag=="1" &&
                !headline.Text.Contains("частич"),"catalog unavailable after retry");
            var devices=(RadioButton)window.FindName("DevicesTab");
            QueueFixtures.UpdateEntered.Reset();QueueFixtures.UpdateReturned.Reset();QueueFixtures.UpdateReleased.Reset();
            QueueFixtures.UpdateLimit=TimeSpan.FromMilliseconds(250);
            int searches=QueueFixtures.Searches;
            try
            {
                board.PreviewAutomatic();
                var wait=Stopwatch.StartNew();
                while(!QueueFixtures.UpdateEntered.IsSet && wait.ElapsedMilliseconds<2000){Idle();Thread.Sleep(2);}
                check(QueueFixtures.UpdateEntered.IsSet,"Windows worker did not start");
                for(int i=0;i<20;i++){tab.IsChecked=true;updates.IsChecked=true;}
                devices.IsChecked=true;
                PumpScan(window);
                check(devices.IsChecked==true && (string)updates.Tag=="!" && cards.Items.Count==0 &&
                    vendors.Items.Contains(active),"automatic timeout changed tab or hid vendor result");
                board.PreviewAutomatic();PumpScan(window);
                check(QueueFixtures.Searches==searches+1 && vendors.Items.Contains(active),"duplicate Windows worker");
                Click(refresh);PumpScan(window);
            }
            finally {QueueFixtures.UpdateReleased.Set();QueueFixtures.UpdateLimit=TimeSpan.FromSeconds(6);}
            if(!QueueFixtures.UpdateReturned.Wait(2000))throw new TimeoutException("Test update did not finish");
            PumpScan(window);
            check(cards.Items.Count==0 && vendors.Items.Count==0,"late Windows result overwrote refresh");
            QueueFixtures.Vendor=null;
            board.PreviewAutomatic();PumpScan(window);
            check(devices.IsChecked==true && vendors.Items.Count==0 && cards.Items.Count==offers.Count &&
                (string)updates.Tag==offers.Count.ToString(),"automatic retry lost current results");
            if(issues.Count!=0)throw new Exception("Catalog flow: "+String.Join(", ",issues));
        }
        static void Reopen(Dashboard board,ComputerSnapshot pc,List<DriverOffer> offers)
        {
            var all=(Button)board.Window.FindName("UpdateAll");
            var label=(TextBlock)board.Window.FindName("AllLabel");
            var disconnected=Machine();
            disconnected.Disconnected.AddRange(pc.Devices);
            board.Display(disconnected,offers);
            Inspect((w,root)=>{
                Expect(!Controls<CheckBox>(root).Any() && Text(root,"Вне очереди"),"disconnected devices still selectable");
                Click(Button(root,"Закрыть"));
            });
            board.PreviewSample();
            board.Display(Machine(),new List<DriverOffer>());
            Inspect((w,root)=>{
                Expect(!Controls<CheckBox>(root).Any() && Text(root,"не предложили"),"stale cards after removal");
                Click(Button(root,"Закрыть"));
            });
            board.PreviewSample();
            board.Display(pc,offers);
            Expect(label.Text=="Обновить всё  ·  2","default count after replacement");
            for(int i=0;i<6;i++)
            {
                Inspect((w,root)=>{
                    var boxes=Controls<CheckBox>(root).ToDictionary(b=>AutomationProperties.GetName(b));
                    Expect(boxes[A].IsChecked==true && boxes[B].IsChecked==true && boxes[Alt].IsChecked==false,
                        "canceled choices leaked on reopen");
                    for(int j=0;j<20;j++)
                    {
                        bool useAlt=j%2==0;
                        Toggle(boxes[useAlt?Alt:A]);
                        Expect(boxes[A].IsChecked==!useAlt && boxes[B].IsChecked==true && boxes[Alt].IsChecked==useAlt,
                            "conflict after repeated toggling");
                    }
                    for(int j=0;j<5;j++)Fire(all);
                    Toggle(boxes[A]); Toggle(boxes[B]);
                    Expect(!Button(root,"Продолжить").IsEnabled && Text(root,"Выбрано — 0"),"empty selection enabled");
                    Click(Button(root,"Отмена"));
                });
                board.PreviewSample();
                Expect(QueueTestWindow.Inspect==null && all.IsEnabled && board.Window.OwnedWindows.Count==0,"orphan after preview");
            }
            // Cross the last UI boundary. In this build the process launch is replaced by a throw.
            Inspect((w,root)=>Click(Button(root,"Продолжить")));
            bool blocked=false;
            try {board.PreviewSample();}
            catch(InvalidOperationException e) {blocked=e.Message=="Elevation prohibited in the queue test.";}
            Expect(blocked && all.IsEnabled,"expected blocked elevation");
            Inspect((w,root)=>Click(Button(root,"Отмена")));
            board.PreviewSample();
            Expect(QueueTestWindow.Inspect==null && all.IsEnabled,"failed to reopen after rejected launch");
        }
        static void ConsentReplay()
        {
            var a=Adapter("WIFI",A,"Intel");
            var pc=Machine(a);
            var list=BatchEntry.Plan(pc,new[]{new Review(pc,Offer(a,A,"3.0.0.0"))},new VendorResult[0]);
            Inspect((w,root)=>{
                var consent=Controls<CheckBox>(root).Single();
                var install=Button(root,"Скачать и установить");
                for(int j=0;j<20;j++) {Toggle(consent);Expect(install.IsEnabled==(j%2==0),"consent state");}
                // Replay a previously queued click after revocation. No actual install is reachable.
                Fire(install);
                if(w.DialogResult==null)Click(Button(root,"Отмена"));
            });
            Expect(QueueView.Choose(null,list,true)==null,"revoked consent accepted a stale click");
            Inspect((w,root)=>{
                var consent=Controls<CheckBox>(root).Single();
                Expect(consent.IsChecked==false,"consent retained on reopen");
                Toggle(consent);
                Click(Button(root,"Скачать и установить"));
            });
            // Only inspect the returned selection. No queue engine is constructed.
            var selected=QueueView.Choose(null,list,true);
            Expect(selected!=null && selected.SequenceEqual(list),"explicit confirmation lost");
        }
        static void Resizing()
        {
            var a=Adapter("WIFI",A,"Intel");
            var pc=Machine(a);
            var list=BatchEntry.Plan(pc,new[]{new Review(pc,Offer(a,A,"3.0.0.0"))},new VendorResult[0]);
            for(int mode=0;mode<3;mode++)
            {
                Inspect((w,root)=>{
                    var body=((DockPanel)((Border)root).Child).Children.OfType<ScrollViewer>().Single();
                    var cancel=Button(root,"Отмена");
                    double smallest=Double.MaxValue;
                    foreach(double scale in new[]{1d,1.25,1.5,2d,1d})
                    {
                        VisualTreeHelper.SetRootDpi(root,new DpiScale(scale,scale));
                        foreach(int width in new[]{798,640,560,960})
                        {
                            var size=new Size(width-16,width==560?w.MinHeight-39:550);
                            root.Measure(size);
                            root.Arrange(new Rect(size));
                            root.UpdateLayout();
                            smallest=Math.Min(smallest,body.ViewportHeight);
                            var lower=cancel.TranslatePoint(new Point(cancel.ActualWidth,cancel.ActualHeight),root);
                            Expect(cancel.ActualHeight>=28 && lower.X<=size.Width+1 && lower.Y<=size.Height+1,"cancel clipped at DPI "+scale+" mode "+mode);
                        }
                    }
                    if(boards.Count==1)Console.WriteLine("Minimum scroll viewport, mode {0}: {1:F1} DIP",mode,smallest);
                    Expect(smallest>1,"hidden queue viewport mode "+mode+" height="+smallest);
                    Click(cancel);
                });
                Expect(QueueView.Choose(null,list,mode==1,mode==2)==null,"resize cancellation");
            }
        }
        static void AtLimit()
        {
            var devices=Enumerable.Range(0,BatchEntry.Limit+1)
                .Select(i=>Adapter("MOCK"+i,"Test network device "+i,"Intel")).ToArray();
            var pc=Machine(devices);
            var offers=devices.Select(d=>Offer(d,d.Name,"3.0.0.0")).ToList();
            offers[1].Bytes=0;
            offers.Add(Offer(devices[0],Alt,"4.0.0.0",true));
            var list=BatchEntry.Plan(pc,offers.Select(o=>new Review(pc,o)),new VendorResult[0]);
            Inspect((w,root)=>{
                var boxes=Controls<CheckBox>(root).ToDictionary(b=>AutomationProperties.GetName(b));
                var first=boxes[devices[0].Name];
                var extra=boxes[devices[BatchEntry.Limit].Name];
                var alt=boxes[Alt];
                Expect(boxes.Count==BatchEntry.Limit+2 && !extra.IsEnabled && alt.IsEnabled,"wrong choices at capacity");
                var size=new Size(w.MinWidth-16,w.MinHeight-39);
                VisualTreeHelper.SetRootDpi(root,new DpiScale(1.5,1.5));
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                var body=((DockPanel)((Border)root).Child).Children.OfType<ScrollViewer>().Single();
                Expect(body.ViewportHeight>0 && body.ScrollableHeight>0,"capacity notice hid results");
                Expect(Text(root,"Выбрано максимум пакетов") && Text(root,"неизвестный размер"),"capacity notice or size");
                extra.IsChecked=true;
                Expect(extra.IsChecked==false && !extra.IsEnabled,"stale selection exceeded capacity");
                Toggle(alt);
                Expect(first.IsChecked==false && alt.IsChecked==true && !extra.IsEnabled,"conflict replacement at capacity");
                Toggle(alt);
                Expect(extra.IsEnabled,"vacated slot unavailable");
                Toggle(extra);
                Expect(!first.IsEnabled && !alt.IsEnabled,"extra slot should be full again");
                Click(Button(root,"Продолжить"));
            });
            var result=QueueView.Choose(null,list,false);
            Expect(result!=null && result.Count==BatchEntry.Limit && BatchEntry.Consistent(result),
                "invalid selection returned from full queue");
        }
        static void Cycle(int index)
        {
            dark=index%2==0;
            Appearance.Apply(dark);
            var board=new Dashboard();
            var window=board.Window;
            boards.Add(new WeakReference(window));
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=window.Top=-16000;
            window.ShowActivated=window.ShowInTaskbar=false;
            try
            {
                window.Show();
                var a=Adapter("WIFI",A,"Intel");
                var b=Adapter("ETH",B,"Realtek");
                var pc=Machine(a,b);
                var offers=new List<DriverOffer>{Offer(a,A,"3.0.0.0"),Offer(b,B,"3.0.0.1"),Offer(a,Alt,"4.0.0.0",true),Offer(b,Old,"1.0.0.0")};
                board.Display(pc,offers);
                foreach(int width in new[]{1196,1040,1039,774,1280})
                {
                    window.Width=width;window.Height=width==774?509:710;
                    window.UpdateLayout();
                    var button=(Button)window.FindName("UpdateAll");
                    Expect(button.IsVisible && button.ActualHeight>=36 && button.ActualWidth>=100,"dashboard resize");
                }
                Recovery(board,pc,offers);
                Reopen(board,pc,offers);
            }
            finally {window.Close();}
        }
        static void Measure(Application app,int index)
        {
            for(int i=0;i<3;i++){Idle();GC.Collect();GC.WaitForPendingFinalizers();Thread.Sleep(45);}
            Idle();GC.Collect();
            using(var p=Process.GetCurrentProcess())
            {
                Console.WriteLine("Cycle {0}, elapsed {1:F1}s, app windows {2}, weak dashboard/preview {3}/{4}, heap {5:F2} MiB, private {6:F1} MiB, handles {7}, GDI {8}, USER {9}",
                    index,elapsed.Elapsed.TotalSeconds,app.Windows.Count,boards.Count(w=>w.IsAlive),dialogs.Count(w=>w.IsAlive),
                    GC.GetTotalMemory(false)/1048576d,p.PrivateMemorySize64/1048576d,p.HandleCount,
                    GetGuiResources(p.Handle,0),GetGuiResources(p.Handle,1));
            }
            Expect(app.Windows.Count==0,"orphaned windows after closed dashboard");
        }
        static void RunStress(Application app)
        {
            using(var guard=new Timer(Guard,null,500,500))
            {
                var previous=SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                try
                {
                    for(int i=1;i<=96;i++)
                    {
                        Cycle(i);
                        Resizing();
                        ConsentReplay();
                        if(i<=2)AtLimit();
                        if(i==2 || i%16==0)Measure(app,i);
                    }
                    Console.WriteLine("Passed {0} checks, {1} previews, {2} dashboards, {3} inventory and {4} Windows Update fakes.",
                        assertions,previews,boards.Count,QueueFixtures.Reads,QueueFixtures.Searches);
                }
                finally {SynchronizationContext.SetSynchronizationContext(previous);}
            }
        }
    }
}
