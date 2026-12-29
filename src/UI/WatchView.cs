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
