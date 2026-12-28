using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("driv")]
[assembly: AssemblyProduct("driv")]
[assembly: AssemblyDescription("Проверка драйверов устройств Windows")]
[assembly: AssemblyVersion("4.3.0.0")]
[assembly: AssemblyFileVersion("4.3.0.0")]
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace DriverScope
{
    internal static class Program
    {
        public static BitmapFrame Icon;

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                var app = Setup();
                if (args.Length == 0 || (args.Length==1 && args[0]=="--watch"))
                    return WatchSession.Run(app,args.Length==1);
                Guid id;
                int revision;
                if (args[0] == "--batch")
                    return QueueView.Valid(args) ? QueueView.Start(app,args.Skip(1).ToArray()) : 2;
                if (Recovery.ValidCommand(args)) return Installer.Run(app, Guid.Empty, 0, args);
                if (args.Length != 3 || args[0] != "--install" || !Guid.TryParseExact(args[1], "D", out id) ||
                    id == Guid.Empty || !Int32.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out revision) || revision <= 0)
                    return 2;
                return Installer.Run(app, id, revision);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.GetBaseException().Message, "driv", MessageBoxButton.OK, MessageBoxImage.Error);
                return 2;
            }
        }

        public static Application Setup()
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources = (ResourceDictionary)Load("Theme.xaml");
            Appearance.Initialize();
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("driv.ico"))
            {
                var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Icon = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
                Icon.Freeze();
            }
            return app;
        }

        public static object Load(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return XamlReader.Load(stream);
        }

        public static void Open(Window owner, string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show(owner, e.Message, "Не удалось открыть страницу"); }
        }
    }

    internal sealed partial class Dashboard
    {
        public Window Window { get; private set; }
        ComputerSnapshot pc;
        List<DeviceRow> rows = new List<DeviceRow>();
        List<Review> offers = new List<Review>();
        bool online, busy, installing, searchFailed;
        string searchMessage = "Запустите поиск, чтобы проверить драйверы через Центр обновления Windows.";
        string category, supportUrl;
        int filter;
        DateTime scanned;
        DeviceRow pressed;

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }
        Button Btn(string name) { return Get<Button>(name); }
        TextBlock Text(string name) { return Get<TextBlock>(name); }
        ListBox Rows { get { return Get<ListBox>("Rows"); } }
        TextBox Query { get { return Get<TextBox>("SearchBox"); } }
        bool UpdatesOpen { get { return Get<RadioButton>("UpdatesTab").IsChecked == true; } }

        public Dashboard()
        {
            Window = (Window)Program.Load("Main.xaml");
            Window.Icon = Program.Icon;
            Window.MinWidth = Math.Min(Window.MinWidth, SystemParameters.WorkArea.Width - 16);
            Window.MinHeight = Math.Min(Window.MinHeight, SystemParameters.WorkArea.Height - 16);
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width - 16);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height - 16);
            Window.SizeChanged += (s,e) => SizeDashboard(e.NewSize.Width, e.NewSize.Height);
            SizeDashboard(Window.Width,Window.Height);
            Get<Image>("Brand").Source = Program.Icon;
            Appearance.Attach(Window,Btn("ThemePicker"));
            Btn("SetupButton").Click+=(s,e)=>ShowSetup(false);
            Btn("DiskButton").Click+=(s,e)=>ShowSetup(false,true);
            Btn("MemoryButton").Click+=(s,e)=>ShowSetup(false,memory:true);
            Btn("WatchPicker").Click += (s,e) => ScheduleMenu();
            Btn("Scan").Click += (s,e) => Scan(true);
            Btn("UpdateAll").Click += (s,e) => { if (!online) ScanCore(true,true); else PlanUpdates(null); };
            Btn("Refresh").Click += (s,e) => Scan(false);
            Btn("Save").Click += (s,e) => Save();
            Btn("History").Click += (s,e) => History(null);
            PrepareCatalogs(false);
            Btn("Help").Click += (s,e) => Details.Help(Window, pc);
            Btn("WinSettings").Click += (s,e) => Program.Open(Window, "ms-settings:windowsupdate-optionalupdates");
            Btn("Oem").Click += (s,e) => { if (supportUrl!=null) Program.Open(Window, supportUrl); };
            Btn("Clear").Click += (s,e) => { Query.Clear(); Query.Focus(); };
            Btn("Choose").Click += (s,e) => Menu();
            Query.TextChanged += (s,e) => Filter();
            Get<RadioButton>("DevicesTab").Checked += (s,e) => ShowTab();
            Get<RadioButton>("UpdatesTab").Checked += (s,e) => ShowTab();
            Get<RadioButton>("VendorsTab").Checked += (s,e) => ShowTab();
            Get<ItemsControl>("VendorCards").AddHandler(Button.ClickEvent, new RoutedEventHandler(VendorClick));
            Rows.PreviewMouseLeftButtonDown += (s,e) => pressed = RowAt(e);
            Rows.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((s,e) =>
            {
                var row = RowAt(e);
                if (row != null && pressed == row)
                {
                    pressed = null;
                    e.Handled = true;
                    ShowDevice(row);
                }
            }), true);
            Rows.PreviewKeyDown += (s,e) =>
            {
                if (e.Key == Key.Enter && Rows.SelectedItem != null)
                {
                    e.Handled = true;
                    ShowDevice((DeviceRow)Rows.SelectedItem);
                }
            };
            Get<ItemsControl>("Cards").AddHandler(Button.ClickEvent, new RoutedEventHandler((s,e) =>
            {
                var button = e.OriginalSource as Button;
                if (button != null && button.IsEnabled && button.IsVisible && button.Tag is Review)
                    ShowOffer((Review)button.Tag);
            }));
            Window.PreviewKeyDown += (s,e) =>
            {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    Get<RadioButton>("DevicesTab").IsChecked = true;
                    Query.Focus(); Query.SelectAll(); e.Handled = true;
                }
                if (e.Key == Key.F5 && !busy) { Scan(true); e.Handled = true; }
            };
            ShowTab();
        }

        void SizeDashboard(double width, double height)
        {
            bool compact = width < 1040;
            Window.Tag = compact ? "compact" : "regular";
            Get<Grid>("Shell").ColumnDefinitions[0].Width = new GridLength(compact ? 82 : 228);
            double content = width - (compact ? 82 : 228);
            var desk = Get<Grid>("Desk");
            desk.Margin = new Thickness(content < 830 ? 17 : 29,0,content < 830 ? 17 : 29,0);
            desk.RowDefinitions[0].Height = new GridLength(height < 640 ? 64 : 84);
            Get<Border>("SearchFrame").Width = content < 790 ? 163 : 222;
            Get<Viewbox>("ComputerArt").Width = content < 780 ? 122 : content < 890 ? 148 : 178;
            Text("Headline").FontSize = content < 890 ? 20 : 23;
            Text("TitleText").FontSize = content < 790 ? 24 : 28;
            Get<Border>("Machine").Visibility = height < 615 ? Visibility.Collapsed : Visibility.Visible;
            Get<StackPanel>("MachineLabels").Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }

        DeviceRow RowAt(MouseButtonEventArgs e)
        {
            var obj = e.OriginalSource as DependencyObject;
            var item = obj == null ? null : ItemsControl.ContainerFromElement(Rows, obj) as ListBoxItem;
            return item == null ? null : item.Content as DeviceRow;
        }

        void ShowDevice(DeviceRow row)
        {
            Review selected = Details.DeviceInfo(Window, row, pc, busy ? null : new Action<string>(action => DeviceAction(row.Item,action)));
            if (selected != null && !busy && offers.Contains(selected)) ShowOffer(selected);
        }

        void ShowTab()
        {
            Text("TitleText").Text = UpdatesOpen ? "Обновления" : VendorsOpen ? "Производители" : "Устройства";
            Get<Grid>("AllDevices").Visibility = Get<StackPanel>("Filters").Visibility = UpdatesOpen || VendorsOpen ? Visibility.Collapsed : Visibility.Visible;
            Get<ScrollViewer>("Vendors").Visibility = VendorsOpen ? Visibility.Visible : Visibility.Collapsed;
            Get<ScrollViewer>("Updates").Visibility = UpdatesOpen ? Visibility.Visible : Visibility.Collapsed;
            Text("UpdateInfo").Text = searchMessage;
            Filter();
        }

        void SetBusy(bool active, string title, string hint)
        {
            busy = active;
            Btn("Scan").IsEnabled = Btn("Refresh").IsEnabled = !active;
            Btn("SetupButton").IsEnabled = Btn("DiskButton").IsEnabled = Btn("MemoryButton").IsEnabled = !active;
            Btn("UpdateAll").IsEnabled = pc!=null && !active;
            int count = !active && pc!=null ? BatchEntry.Plan(pc,offers,vendors).Count(e=>e.Selected) : 0;
            Text("AllLabel").Text = count==0 ? "Обновить всё" : "Обновить всё  ·  "+count;
            Btn("Choose").IsEnabled = Btn("Save").IsEnabled = Btn("History").IsEnabled = pc != null && !active;
            Get<ItemsControl>("Cards").IsEnabled = !active;
            Get<ItemsControl>("VendorCards").IsEnabled = !active;
            Get<ProgressBar>("Busy").Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            Text("Headline").Text = title;
            Text("Hint").Text = hint;
            Text("Hint").ToolTip = hint;
            Text("ScanLabel").Text = active ? (installing ? "Выполняется…" : "Проверка…") : online ? "Проверить ещё раз" : "Найти обновления";
        }

        public void Scan(bool network) { ScanCore(network,false); }

        async void ScanCore(bool network,bool openPlan,bool automatic=false)
        {
            if (busy || choosingUpdates || setupOpen) return;
            if (watch!=null && network) UpdateWatchText("Проверка…");
            SetBusy(true, network ? "Ищем обновления…" : "Определяем устройства…",
                network ? "Проверяем Windows Update и официальные каталоги производителей." : "Читаем сведения о драйверах на этом компьютере.");
            PrepareCatalogs(network);
            searchMessage = network ? "Выполняется поиск в Центре обновления Windows…" : "Читаем список устройств…";
            Text("UpdateInfo").Text = searchMessage;
            Get<ItemsControl>("Cards").ItemsSource = null;
            Get<RadioButton>("UpdatesTab").Tag = "…";
            online = false;
            ComputerSnapshot current = null;
            try
            {
                current = await localQuery.Run(Inventory.Read,TimeSpan.FromMinutes(10),"Опрос устройств");
                if (network)
                {
                    Display(current, null);
                    var catalogs = SearchCatalogs(current);
                    var windows = updateQuery.Run(() => WindowsUpdates.Search(null),TimeSpan.FromMinutes(20),"Поиск Windows Update");
                    await Task.WhenAll(catalogs, windows);
                    Display(current, windows.Result);
                    if (!automatic) Get<RadioButton>(PackageCount > 0 && !offers.Any(p=>p.Allowed) ? "VendorsTab" : "UpdatesTab").IsChecked = true;
                    if (!automatic) Get<ScrollViewer>("Updates").ScrollToHome();
                }
                else Display(current, null);
            }
            catch (Exception ex)
            {
                if (current != null) Display(current, null);
                else
                {
                    pc = null; rows.Clear(); offers.Clear(); Filter();
                    Text("Pc").Text = "Этот компьютер";
                    Text("Specs").Text = "";
                    Text("Specs").ToolTip = Get<Border>("Machine").ToolTip = null;
                    supportUrl = null;
                    Btn("Oem").Visibility = Visibility.Collapsed;
                    Btn("Oem").Content = null;
                    Get<RadioButton>("UpdatesTab").Tag = "–";
                    Get<RadioButton>("DevicesTab").Tag = "–";
                }
                searchFailed = true;
                searchMessage = ex.Message;
                bool partial = current != null && HasInstallableVendors();
                if (current == null) PrepareCatalogs(false);
                else if (!automatic) Get<RadioButton>(partial ? "VendorsTab" : "UpdatesTab").IsChecked = true;
                UpdateStatus();
                if (network) WatchCompleted(false,automatic);
                if (openPlan && partial && Window.IsVisible) PlanUpdates(null);
                return;
            }
            UpdateStatus();
            if (network) WatchCompleted(true,automatic);
            if (openPlan && Window.IsVisible) PlanUpdates(null);
        }

        public void Display(ComputerSnapshot snapshot, List<DriverOffer> found)
        {
            pc = snapshot;
            searchFailed = false;
            online = found != null;
            if (online) scanned = DateTime.Now;
            offers = (found ?? new List<DriverOffer>()).Select(o => new Review(pc, o))
                .OrderByDescending(p => p.Allowed).ThenBy(p => p.Offer.Optional).ThenBy(p => p.Title).ToList();
            rows = pc.Devices.Select(d => new DeviceRow(d, false, offers))
                .Concat(pc.Disconnected.Select(d => new DeviceRow(d, true, offers)))
                .OrderByDescending(r => r.Problem).ThenByDescending(r => r.Packages.Any(p => p.Allowed))
                .ThenBy(r => r.Priority).ThenBy(r => r.Item.Provider == "Microsoft").ThenBy(r => r.Item.Name).ToList();
            Text("Pc").Text = pc.Model;
            string specs = String.Join("    ·    ", new[] {pc.OS, pc.Cpu, pc.RamGB > 0 ? pc.RamGB.ToString("0.#") + " ГБ ОЗУ" : ""}.Where(x => x != ""));
            Text("Specs").Text = pc.OS;
            Text("Specs").ToolTip = specs;
            Get<Border>("Machine").ToolTip = pc.Model + Environment.NewLine + specs;
            string brand;
            supportUrl = Support.ForComputer(pc.Model, out brand);
            Btn("Oem").Visibility = supportUrl == null ? Visibility.Collapsed : Visibility.Visible;
            Btn("Oem").Content = "Драйверы " + brand + "  ↗";
            Get<RadioButton>("DevicesTab").Tag = pc.Devices.Count.ToString();
            Get<RadioButton>("UpdatesTab").Tag = online ? offers.Count.ToString() : busy ? "…" : "–";
            Get<ItemsControl>("Cards").ItemsSource = offers;
            if (!online && !busy) searchMessage = "Запустите поиск, чтобы проверить драйверы через Центр обновления Windows.";
            if (online) searchMessage = offers.Count == 0 ? "Windows Update не предложил пакетов драйверов. Другие версии могут быть доступны у производителя."
                : "Пакеты из Windows Update. Необязательные драйверы стоит устанавливать только для решения конкретной проблемы.";
            ShowTab();
            if (!busy) UpdateStatus();
        }

        void UpdateStatus()
        {
            // Returning from a canceled operation does not turn a failed search into a fresh dashboard.
            if (searchFailed)
            {
                Text("UpdateInfo").Text = searchMessage;
                Get<RadioButton>("UpdatesTab").Tag = "!";
                SetBusy(false, pc == null ? "Не удалось прочитать список устройств" : "Windows Update не завершил поиск",
                    searchMessage.Length < 145 ? searchMessage : "Подробности на вкладке «Обновления».");
            }
            else if (!online)
            {
                searchMessage = "Запустите поиск, чтобы проверить драйверы через Центр обновления Windows.";
                Text("UpdateInfo").Text = searchMessage;
                Get<RadioButton>("UpdatesTab").Tag = "–";
                SetBusy(false, "Проверка драйверов", "Найдите обновления в Windows Update и на официальных сайтах производителей.");
            }
            else
            {
                int count = offers.Count(p => p.Allowed);
                string title = count == 0 ? "Проверка завершена" : "Доступно через Windows Update  ·  " + count;
                if (CatalogUnavailable) title = "Проверка завершена частично";
                string detail = offers.Count == 0 ? "Windows Update не предложил обновлений."
                    : offers.All(p => p.Offline) ? "Найдены пакеты только для отключённых устройств."
                    : "Найдено пакетов в Windows Update — " + offers.Count + ".";
                if (vendors.Count > 0) detail = "К установке из Windows Update — " + count + "    ·    " +
                    (CatalogUnavailable ? "Не все каталоги доступны" : "В каталогах — " + PackageCount);
                SetBusy(false, title, scanned.ToString("HH:mm") + "    ·    " + detail);
            }
        }

        void SetFilter(int index, string selected)
        {
            category = selected; filter = index;
            Text("FilterName").Text = category ?? (filter == 1 ? "С ошибками" : filter == 2 ? "Отключённые" : "Подключённые");
            Filter();
        }

        void Menu()
        {
            var menu = new ContextMenu { PlacementTarget = Btn("Choose"), Placement = PlacementMode.Bottom, MinWidth = 216, FontSize = 14 };
            Action<string,int,string> add = (name, index, group) =>
            {
                var item = new MenuItem { Header = name, IsChecked = index == filter && group == category, Padding = new Thickness(8,5,12,5) };
                item.Click += (s,e) => SetFilter(index, group);
                menu.Items.Add(item);
            };
            add("Подключённые   " + pc.Devices.Count, 0, null);
            add("С ошибками   " + rows.Count(r => r.Problem), 1, null);
            add("Отключённые   " + pc.Disconnected.Count, 2, null);
            menu.Items.Add(new Separator());
            foreach (var group in pc.Devices.GroupBy(d => d.Category).OrderBy(g => g.Key))
                add(group.Key + "   " + group.Count(), 0, group.Key);
            menu.IsOpen = true;
        }

        void Filter()
        {
            string q = Query.Text.Trim();
            Text("Placeholder").Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Btn("Clear").Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var chosen = rows.Where(r => (filter == 2 ? r.Offline : filter == 1 ? r.Problem : !r.Offline)
                && (category == null || r.Item.Category == category)
                && (q == "" || r.Index.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            Rows.ItemsSource = chosen;
            if (chosen.Count > 0) Rows.ScrollIntoView(chosen[0]);
            Text("NoRows").Text = filter == 1 && q == "" ? "Windows не сообщает об ошибках устройств." : "Нет устройств по этому запросу";
            Text("NoRows").Visibility = pc != null && chosen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Text("Footer").Text = pc == null ? "" : VendorsOpen ? "На сайтах могут публиковаться комплекты драйверов с собственной нумерацией версий." : UpdatesOpen
                ? "Источник — Центр обновления Windows    ·    Установка только с подтверждением"
                : "В списке " + chosen.Count + "    ·    Сведения о драйвере есть у " + chosen.Count(r => r.Item.HasDriver)
                  + (filter == 2 ? "    ·    Сохранённые в Windows устройства" : "    ·    С ошибками " + chosen.Count(r => r.Problem));
        }

        void Save()
        {
            var picker = new SaveFileDialog { FileName = "driv-" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") + ".csv",
                Title = "Сохранить отчёт обо всех устройствах", Filter = "Таблица CSV (*.csv)|*.csv", DefaultExt = ".csv" };
            if (picker.ShowDialog(Window) != true) return;
            try { Report.Write(picker.FileName, rows.OrderBy(r => r.Offline), offers, online); Text("Footer").Text = "Отчёт сохранён   ·   " + picker.FileName; }
            catch (Exception ex) { MessageBox.Show(Window, ex.Message, "Не удалось сохранить отчёт", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        void ShowOffer(Review selected)
        {
            if (busy || !offers.Contains(selected) || !Details.Package(Window, selected, false) || !selected.Allowed) return;
            RunElevated("--install " + selected.Offer.Id.ToString("D") + " " + selected.Offer.Revision.ToString(CultureInfo.InvariantCulture));
        }

        async void RunElevated(string args)
        {
            if (busy) return;
            installing = true;
            SetBusy(true, "Управление драйвером", "Подтвердите действие в отдельном окне driv.");
            int code = 1;
            try
            {
                var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args)
                    { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory };
                using (var child = Process.Start(info))
                {
                    await Task.Run(() => child.WaitForExit());
                    code = child.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) MessageBox.Show(Window, ex.Message, "Не удалось начать установку");
            }
            catch (Exception ex) { MessageBox.Show(Window, ex.Message, "Не удалось начать установку"); }
            finally { installing = false; UpdateStatus(); }
            if (code == 0 || code == 3010 || code == 2) Scan(code == 0 && online);
        }
    }
}
