using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DriverScope
{
    // One schedule per user and executable. No paths or driver data are accepted from the wake-up signal.
    internal static class WatchSession
    {
        internal static int Run(Application app, bool startup)
        {
            if (startup && !WatchSettings.LaunchAllowed) return 0;
            string sid;
            bool elevated;
            using (var user=WindowsIdentity.GetCurrent())
            {
                sid=user.User.Value;
                elevated=new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
            }
            if (startup && elevated) return 0;
            string key=@"Local\driv.window."+sid+"."+BatchEntry.Hash(new[]{
                Assembly.GetExecutingAssembly().Location.ToUpperInvariant(),elevated.ToString()});
            bool first;
            using (var wake=new EventWaitHandle(false,EventResetMode.AutoReset,key,out first))
            {
                if (!first)
                {
                    if (!startup) wake.Set();
                    return 0;
                }
                var main=new Dashboard();
                main.OfferSetup();
                app.MainWindow=main.Window;
                var reg=ThreadPool.RegisterWaitForSingleObject(wake,(s,timedOut) => {
                    if (!app.Dispatcher.HasShutdownStarted)
                        app.Dispatcher.BeginInvoke(new Action(main.Reveal));
                },null,Timeout.Infinite,false);
                try
                {
                    bool hidden=main.StartWatching(app,startup,elevated);
                    if (startup && !hidden) return 0;
                    return hidden ? app.Run() : app.Run(main.Window);
                }
                finally { reg.Unregister(null); main.StopWatching(); }
            }
        }
    }

    // A COM query may finish after the UI timeout. Do not apply a late result
    // or start another native operation until the previous call has returned.
    internal sealed class ScanQuery<T>
    {
        readonly object gate=new object();
        Task<T> running;
        internal async Task<T> Run(Func<T> query, TimeSpan timeout, string name,
            CancellationToken cancel=default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            Task<T> work;
            lock (gate)
            {
                if (running!=null && !running.IsCompleted)
                    throw new InvalidOperationException(name+" ещё не завершён. Повторите проверку позже.");
                work=running=Task.Run(query,cancel);
            }
            ObserveCompletion(work);
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                var delay=Task.Delay(timeout,limit.Token);
                var finished=await Task.WhenAny(work,delay).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (finished!=work)
                    throw new TimeoutException(name+" не завершён за отведённое время. Повторите проверку позже.");
                limit.Cancel();
                return await work;
            }
        }

        void ObserveCompletion(Task<T> work)
        {
            // Hold the gate through a timeout, but release a discarded result as soon
            // as its worker finishes. A newer query may already have taken its place.
            work.ContinueWith(t=>{
                if (t.IsFaulted) { var ignored=t.Exception; }
                lock (gate) if (running==t) running=null;
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }

    internal sealed class WatchPlan
    {
        const int Capacity=512;
        readonly List<string> known;
        DateTime lastObservedUtc;
        internal DateTime DueUtc { get; private set; }
        internal int Hours { get; private set; }
        internal WatchPlan(int hours, DateTime now, IEnumerable<string> history)
        {
            known=history.Where(s=>s!=null && s.Length==64 && s.All(Uri.IsHexDigit)).Select(s=>s.ToUpperInvariant())
                .Distinct().Take(Capacity).ToList();
            Hours=hours;
            lastObservedUtc=DueUtc=now;
        }
        internal bool Due(DateTime now, bool busy)
        {
            // Preserve the remaining interval when the system clock is corrected
            // backwards. Forward jumps still trigger a single catch-up after sleep.
            if (now<lastObservedUtc)
                DueUtc=now+(DueUtc>lastObservedUtc ? DueUtc-lastObservedUtc : TimeSpan.Zero);
            lastObservedUtc=now;
            return Hours>0 && !busy && now>=DueUtc;
        }
        internal void Complete(DateTime now, bool success)
        {
            lastObservedUtc=now;
            DueUtc=success ? now.AddHours(Hours) : now.AddMinutes(30);
        }
        internal string[] History { get { return known.ToArray(); } }
        internal int CatalogChanges { get; private set; }
        internal bool HasWindows { get; private set; }

        static bool IsOffer(BatchEntry e)
        {
            if (e.Windows==null) return e.Available;
            return e.Windows.Allowed && !e.Windows.CompatibleOnly &&
                e.Windows.Offer.Id!=Guid.Empty && e.Windows.Offer.Revision>0;
        }

        static string ReleaseId(BatchEntry e)
        {
            return e.Windows!=null
                ? BatchEntry.Hash(new[]{"W",e.Windows.Offer.Id.ToString("D"),e.Windows.Offer.Revision.ToString(),e.Windows.Offer.Version})
                : BatchEntry.Hash(new[]{"V",e.Vendor.Brand,e.Vendor.Kind,e.Vendor.Title,e.Vendor.Version,
                    e.Vendor.NativeVersion,e.Vendor.NativeChoices,e.Vendor.SHA256});
        }

        internal int Record(IEnumerable<BatchEntry> entries)
        {
            // The Windows GUID/revision or the vendor package version identifies a release.
            // Neither an expiring URL nor an incidental change of local inventory is a new release.
            var list=entries.ToList();
            // The release set is unordered. At capacity, changing the order of identical
            // responses must not displace identifiers and cause duplicate notifications.
            var offers=list.Where(IsOffer).Select(e=>new { Id=ReleaseId(e), Windows=e.Windows!=null })
                .GroupBy(e=>e.Id).Select(g=>g.First()).OrderBy(e=>e.Id,StringComparer.Ordinal).Take(Capacity).ToArray();
            var ids=offers.Select(o=>o.Id).ToList();
            var previous=new HashSet<string>(known,StringComparer.Ordinal);
            var freshOffers=offers.Where(o=>!previous.Contains(o.Id)).ToArray();
            int fresh=freshOffers.Length;
            bool newWindows=freshOffers.Any(o=>o.Windows);
            CatalogChanges=0;
            // Learn a baseline for catalog-only packages. Never store or announce a
            // group without its corresponding revision, even in the final slot.
            var groups=list.Where(e=>e.Vendor!=null && !e.Available)
                .Select(e=>e.Vendor).Where(v=>v.Package && v.HasLink && !String.IsNullOrWhiteSpace(v.Version))
                .GroupBy(v=>BatchEntry.Hash(new[]{"catalog",v.Brand,v.Category,v.DeviceId,v.Kind}))
                .OrderBy(g=>g.Key,StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (ids.Count+2>Capacity) break;
                ids.Add(group.Key);
                var revisions=group.Select(v=>BatchEntry.Hash(new[]{group.Key,v.Version,v.Date})).Distinct()
                    .OrderBy(id=>id,StringComparer.Ordinal).Take(Capacity-ids.Count).ToArray();
                if (previous.Contains(group.Key)) CatalogChanges+=revisions.Count(id=>!previous.Contains(id));
                ids.AddRange(revisions);
            }
            // Keep unavailable sources oldest first. Evict from the front so a catalog
            // marker (also in older saved histories) never outlives its following revisions.
            if (fresh>0 || CatalogChanges>0) HasWindows=newWindows;
            var current=new HashSet<string>(ids,StringComparer.Ordinal);
            known.RemoveAll(current.Contains);
            int overflow=known.Count+ids.Count-Capacity;
            if (overflow>0) known.RemoveRange(0,overflow);
            known.AddRange(ids);
            return fresh;
        }
    }

    internal sealed partial class Dashboard
    {
        readonly ScanQuery<ComputerSnapshot> localQuery=new ScanQuery<ComputerSnapshot>();
        readonly ScanQuery<List<DriverOffer>> updateQuery=new ScanQuery<List<DriverOffer>>();
        const string SeenKey=@"Software\driv";
        WatchPlan watch;
        DispatcherTimer clock;
        Forms.NotifyIcon tray;
        System.Drawing.Icon trayIcon;
        bool quitting;
        string lastCheck;
        internal void Reveal()
        {
            if (quitting) return;
            if (setupOpen && Window.OwnedWindows.Count>0) { Window.OwnedWindows[0].Activate(); return; }
            if (!Window.IsVisible) Window.Show();
            if (Window.WindowState==WindowState.Minimized) Window.WindowState=WindowState.Normal;
            Window.Activate();
        }

        internal bool StartWatching(Application app, bool startup, bool elevated)
        {
            var button=Btn("WatchPicker");
            button.IsEnabled=!elevated;
            if (elevated) button.ToolTip="Автопоиск доступен при обычном запуске без повышения прав.";
            app.SessionEnding += (s,e) => quitting=true;
            Window.Closing += (s,e) => {
                if (!quitting && setupOpen) { e.Cancel=true; return; }
                if (quitting || watch==null) return;
                e.Cancel=true;
                Window.Hide();
            };
            int hours=elevated ? 0 : WatchSettings.Hours;
            if (hours>0)
            {
                try { EnableWatch(hours); }
                catch (Exception ex) { StopWatching(); button.ToolTip="Автопоиск недоступен. " + ex.Message; }
            }
            if (watch!=null)
            {
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Tick));
                return startup;
            }
            Window.Loaded += InitialInventory;
            return false;
        }

        void InitialInventory(object sender, RoutedEventArgs args)
        {
            Window.Loaded-=InitialInventory;
            Scan(false);
        }

        void ScheduleMenu()
        {
            var button=Btn("WatchPicker");
            var menu=new ContextMenu {PlacementTarget=button, Placement=PlacementMode.Bottom, MinWidth=225};
            if (watch!=null && !String.IsNullOrEmpty(lastCheck))
                menu.Items.Add(new MenuItem {Header=lastCheck,IsEnabled=false});
            foreach (int hours in new[]{0,1,6,12,24})
            {
                var item=new MenuItem {Header=ScheduleLabel(hours), IsChecked=hours==(watch==null ? 0 : watch.Hours)};
                int choice=hours;
                item.Click += delegate { SetWatch(choice); };
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }

        internal static string ScheduleLabel(int hours)
        {
            return hours==0 ? "Выключен" : hours==1 ? "Каждый час" :
                hours==24 ? "Раз в сутки" : "Каждые "+hours+" часов";
        }

        void SetWatch(int hours)
        {
            try
            {
                if (hours==0)
                {
                    WatchSettings.SetHours(0);
                    StopWatching();
                    return;
                }
                if (watch==null && MessageBox.Show(Window,
                    "driv будет запускаться при входе в Windows и работать в области уведомлений после закрытия окна.\n\n"+
                    "Проверка начнётся сразу и будет повторяться по расписанию. Программа обращается к Windows Update и каталогам производителей. "+
                    "Драйверы не скачиваются и не устанавливаются автоматически.\n\nВключить автопоиск?",
                    "Автопоиск · driv",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                if (watch==null) EnableWatch(hours);
                WatchSettings.SetHours(hours);
                if (watch.Hours!=hours) EnableWatch(hours);
                Tick();
            }
            catch (Exception ex)
            {
                if (watch==null || WatchSettings.Hours==0) StopWatching();
                MessageBox.Show(Window,ex.Message,"Не удалось изменить автопоиск");
            }
        }

        static string[] LoadHistory()
        {
            try
            {
                using (var key=Registry.CurrentUser.OpenSubKey(SeenKey))
                    if (key!=null) return key.GetValue("NotifiedDrivers") as string[] ?? new string[0];
            }
            catch (System.IO.IOException) {}
            catch (System.Security.SecurityException) {}
            catch (UnauthorizedAccessException) {}
            return new string[0];
        }

        void EnableWatch(int hours)
        {
            if (tray==null)
            {
                using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("driv.ico"))
                    trayIcon=new System.Drawing.Icon(stream,32,32);
                var menu=new Forms.ContextMenu();
                menu.MenuItems.Add("Открыть driv",(s,e)=>Reveal());
                menu.MenuItems.Add("Найти обновления",(s,e)=>{ Reveal(); if (Window.OwnedWindows.Count==0) Scan(true); });
                menu.MenuItems.Add("Выключить автопоиск",(s,e)=>{ Reveal(); SetWatch(0); });
                menu.MenuItems.Add("-");
                menu.MenuItems.Add("Выход",(s,e)=>{
                    if (installing || choosingUpdates || Window.OwnedWindows.Count>0) { Reveal(); return; }
                    quitting=true;
                    Application.Current.Shutdown();
                });
                tray=new Forms.NotifyIcon { Icon=trayIcon, Text="driv · Автопоиск", ContextMenu=menu };
                tray.DoubleClick+=(s,e)=>Reveal();
                tray.BalloonTipClicked+=(s,e)=>{
                    Reveal();
                    if (!busy && !choosingUpdates && watch!=null)
                        Get<RadioButton>(watch.HasWindows ? "UpdatesTab" : "VendorsTab").IsChecked=true;
                };
                tray.Visible=true;
                clock=new DispatcherTimer {Interval=TimeSpan.FromSeconds(30)};
                clock.Tick+=(s,e)=>Tick();
                clock.Start();
            }
            watch=new WatchPlan(hours,DateTime.UtcNow,LoadHistory());
            Btn("WatchPicker").Tag=hours+" ч";
            UpdateWatchText("Ожидание проверки");
        }

        void UpdateWatchText(string status)
        {
            lastCheck=status;
            try { tray.Text="driv · "+status; }
            catch (System.ComponentModel.Win32Exception) { /* The system tray may be restarting. */ }
            Btn("WatchPicker").ToolTip=ScheduleLabel(watch.Hours)+" · "+status;
        }

        internal void StopWatching()
        {
            watch=null;
            if (clock!=null) {clock.Stop(); clock=null;}
            if (tray!=null)
            {
                tray.Visible=false;
                if (tray.ContextMenu!=null) tray.ContextMenu.Dispose();
                tray.Dispose();
                tray=null;
            }
            if (trayIcon!=null) { trayIcon.Dispose(); trayIcon=null; }
            Btn("WatchPicker").Tag="Выкл.";
            Btn("WatchPicker").ToolTip="Периодически искать драйверы и сообщать о новых пакетах";
        }

        void Tick()
        {
            if (watch==null || !watch.Due(DateTime.UtcNow,busy || installing || choosingUpdates ||
                quitting || Window.OwnedWindows.Count>0)) return;
            int configured=WatchSettings.Hours;
            if (configured==0)
            {
                StopWatching();
                if (!Window.IsVisible) Application.Current.Shutdown();
                return;
            }
            if (configured!=watch.Hours) EnableWatch(configured);
            ScanCore(true,false,true);
        }

        void WatchCompleted(bool success, bool automatic)
        {
            if (watch==null || quitting) return;
            watch.Complete(DateTime.UtcNow,success);
            string result=!success ? "Повтор через 30 минут" : CatalogUnavailable ? "Проверено частично" : "Проверено";
            UpdateWatchText(DateTime.Now.ToString("HH:mm")+" · "+result);
            if (pc==null) return;
            var results=BatchEntry.Plan(pc,offers,vendors);
            int fresh=watch.Record(results);
            if ((fresh>0 || watch.CatalogChanges>0) && (automatic || !Window.IsVisible))
            {
                string notice=(fresh>0 ? "Новых предложений — "+fresh+". " : "")+
                    (watch.CatalogChanges>0 ? "Изменений в каталогах — "+watch.CatalogChanges+". " : "");
                try
                {
                    tray.ShowBalloonTip(10000,"driv · Обновления драйверов",
                        notice+"Откройте driv, чтобы проверить пакеты.",Forms.ToolTipIcon.Info);
                }
                catch (System.ComponentModel.Win32Exception) { UpdateWatchText("Откройте окно для проверки пакетов"); }
            }
            try
            {
                using (var key=Registry.CurrentUser.OpenSubKey(SeenKey,true))
                    if (key!=null) key.SetValue("NotifiedDrivers",watch.History,RegistryValueKind.MultiString);
            }
            catch (System.IO.IOException) {}
            catch (System.Security.SecurityException) {}
            catch (UnauthorizedAccessException) {}
        }
    }
}
