using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DriverScope
{
    internal sealed class Details
    {
        readonly Window window;
        readonly StackPanel body = new StackPanel();
        readonly StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        readonly Button cancel;
        static Brush BrushFor(string key) { return (Brush)Application.Current.FindResource(key); }

        Details(Window owner, string title, string name, string caption)
        {
            window = new Window {
                Title = title + "   ·   driv", Width = 624, Height = Math.Min(650, SystemParameters.WorkArea.Height - 24),
                MinWidth = 490, MinHeight = 380, Owner = owner, ShowInTaskbar = false, Icon = Program.Icon,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var layout = new DockPanel();
            window.Content = layout;
            var footer = new Border { Background=BrushFor("Surface"), Child = buttons, Padding = new Thickness(18,14,22,14), BorderBrush = BrushFor("Line"), BorderThickness = new Thickness(0,1,0,0) };
            DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
            body.Margin = new Thickness(26,22,26,20);
            layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Para(name, 23, "Ink", true);
            Para(caption, 13, "Sub", false);
            cancel = Command("Закрыть", false);
            cancel.IsCancel = true;
        }

        TextBlock Para(string value, double size = 14, string color = "Ink", bool bold = false)
        {
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = BrushFor(color),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0,0,0,9) };
            body.Children.Add(text);
            return text;
        }

        void Section(string title)
        {
            var text = Para(title, 15, "Ink", true);
            text.Margin = new Thickness(0,12,0,8);
        }

        void Field(string name, string value)
        {
            var row = new Grid { Margin = new Thickness(0,4,0,4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock {Text = name, FontSize = 13, Foreground = BrushFor("Sub"), TextWrapping = TextWrapping.Wrap});
            var field = new TextBox { Text = Review.Show(value), FontSize = 13, Foreground = BrushFor("Ink"), Background = Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Padding = new Thickness(0), IsReadOnly = true, IsReadOnlyCaretVisible = true };
            Grid.SetColumn(field, 1); row.Children.Add(field); body.Children.Add(row);
        }

        void Note(string message)
        {
            if (String.IsNullOrWhiteSpace(message)) return;
            body.Children.Add(new Border { Background = BrushFor("Warning"), Padding = new Thickness(13,10,13,10),
                CornerRadius = new CornerRadius(2), Margin = new Thickness(0,8,0,10), Child = new TextBlock { Text = message, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = BrushFor("WarningText") } });
        }

        void Link(string title, string url)
        {
            if (String.IsNullOrEmpty(url)) return;
            var btn = new Button { Content = title + "  ↗", HorizontalAlignment = HorizontalAlignment.Left, ToolTip = url,
                Padding = new Thickness(0), Style = (Style)window.FindResource("Link") };
            btn.Click += (s,e) => Program.Open(window, url);
            body.Children.Add(btn);
        }

        Button Command(string title, bool primary)
        {
            var btn = new Button { Content = title, Margin = new Thickness(10,0,0,0), MinWidth = 96, Height = 38 };
            if (primary)
            {
                btn.Style = (Style)window.FindResource("Primary");
                btn.Click += (s,e) => window.DialogResult = true;
            }
            buttons.Children.Add(btn);
            return btn;
        }

        public static Review DeviceInfo(Window owner, DeviceRow row, ComputerSnapshot pc, Action<string> request = null)
        {
            var d = row.Item;
            var view = new Details(owner, "Сведения об устройстве", d.Name, d.Category + "    ·    " + (row.Offline ? "Не подключено" : row.Label));
            if (row.Offline) view.Note("Показаны последние сведения, сохранённые в Windows. Для проверки подключите устройство и повторите поиск.");
            else if (row.Problem) view.Note("Windows сообщает о проблеме с устройством. Код " + d.ErrorCode + ". Проверьте его свойства в диспетчере устройств.");
            else if (!d.HasDriver) view.Para("Для этого устройства нет сведений о пакете драйвера. Windows не сообщает об ошибке.");
            view.Field("Производитель", d.Manufacturer);
            view.Field("Поставщик драйвера", d.Provider);
            view.Field("Версия", d.Version);
            view.Field("Дата драйвера", d.Date);
            view.Field("Файл INF", d.Inf);
            view.Field("Цифровая подпись", d.Signed == null ? "Нет данных" : d.Signed.Value ? "Есть" : "Нет");
            string action = null;
            if (!row.Offline && request != null)
            {
                var toolbar = new WrapPanel {Margin = new Thickness(0,10,0,2)};
                Action<string,string> add = (title, command) =>
                {
                    var button = new Button { Content = title, Margin = new Thickness(0,0,7,6), Padding = new Thickness(10,0,10,0) };
                    button.Click += (s,e) => { action = command; view.window.Close(); };
                    toolbar.Children.Add(button);
                };
                if (d.Inf.Length > 0) add("Создать копию","backup");
                if (!Recovery.Firmware(d))
                {
                    add("Установить из INF","--inf");
                    if (d.HasDriver) add("Откат Windows","--rollback");
                }
                add("Мои копии","history");
                view.body.Children.Add(toolbar);
            }
            Review selected = null;
            if (row.Packages.Count > 0)
            {
                view.Section("Windows Update");
                foreach (var item in row.Packages)
                {
                    var btn = new Button { Content = new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap },
                        Height = Double.NaN, Padding = new Thickness(11), Foreground = BrushFor("Blue"), Margin = new Thickness(0,0,0,6) };
                    btn.Click += (s,e) => { selected = item; view.window.Close(); };
                    view.body.Children.Add(btn);
                }
            }
            view.Section("Официальные страницы");
            string brand;
            var url = Support.ForComputer(pc.Model, out brand);
            view.Link("Драйверы компьютера " + brand, url);
            url = Support.ForDevice(d.Provider, d.Manufacturer, out brand);
            view.Link("Каталог " + brand, url);
            view.Link("Дополнительные обновления Windows", "ms-settings:windowsupdate-optionalupdates");
            view.Section("Идентификаторы Windows");
            view.Field("Экземпляр", d.Id);
            view.Field("Оборудование", String.Join("\r\n", d.HardwareIds));
            if (d.CompatibleIds.Length > 0) view.Field("Совместимые ИД", String.Join("\r\n", d.CompatibleIds));
            view.window.ShowDialog();
            if (action != null) request(action);
            return selected;
        }

        public static void Help(Window owner, ComputerSnapshot pc)
        {
            var view = new Details(owner, "Справка", "driv", "Версия " + typeof(Program).Assembly.GetName().Version.ToString(3) + "    ·    Windows 10 и 11");
            if (pc != null)
            {
                view.Field("Компьютер", pc.Model);
                view.Field("Система", pc.OS);
                view.Field("Процессор", pc.Cpu);
                if (pc.RamGB > 0) view.Field("Оперативная память", pc.RamGB.ToString("0.#") + " ГБ");
            }
            view.Section("Как проверить драйверы");
            view.Para("Нажмите «Найти обновления» или F5. Приложение проверит Windows Update и доступные каталоги производителей. Вкладка «Производители» показывает результаты отдельно. Версии программных комплектов и драйверов Windows могут различаться.");
            view.Para("Статус «Работает» означает отсутствие ошибок устройства в Windows. Проверка новых версий выполняется отдельно.");
            view.Section("Автопоиск");
            view.Para("Выберите интервал на боковой панели. После подтверждения driv будет запускаться при входе в Windows и работать в области уведомлений даже после закрытия окна. Выключить проверку можно в меню «Автопоиск». Для полного закрытия выберите «Выход» в меню значка driv.");
            view.Para("Автопоиск проверяет доступные источники по расписанию и сообщает о новых пакетах. Изменение каталога ещё не означает, что драйвер совместим. Установку нужно подтвердить отдельно.");
            view.Section("Обновить всё");
            view.Para("Проверьте список, отметьте нужные пакеты и нажмите «Продолжить». Выбирайте один вариант на устройство. После подтверждения driv скачивает драйверы и устанавливает их по очереди. При ошибке или необходимости перезагрузки очередь останавливается.");
            view.Para("При автоматической установке EXE программа проверяет источник и подпись издателя. Некоторые установщики открывают собственное окно или добавляют приложения производителя. «Скачать EXE» сохраняет файл без запуска.");
            view.Para("Щёлкните строку, чтобы увидеть версию, дату, подпись и идентификаторы. Ctrl+F открывает поиск. Отключённые устройства доступны через фильтр.");
            view.Section("Выбор пакета");
            view.Para("Каталог Windows может содержать не все версии от производителя. Некоторые необязательные пакеты меняют поставщика или используют другую нумерацию. Сначала проверьте страницу поддержки вашего компьютера.");
            if (pc != null)
            {
                string brand;
                string url = Support.ForComputer(pc.Model, out brand);
                view.Link("Загрузки " + brand, url);
            }
            view.Link("Параметры Windows Update", "ms-settings:windowsupdate");
            view.Section("Копии и восстановление");
            view.Para("При замене через driv текущий пакет копируется и проверяется до установки. Если пакет сохранить не удастся, замена остановится. При первой установке на устройство без драйвера сохранять нечего.");
            view.Para("В окне «Резервные копии» можно сохранить все пакеты или вернуть конкретный драйвер. В карточке устройства есть отдельный откат средствами Windows. Сохранение INF не создаёт копию прошивки.");
            view.Para("Для драйвера с сайта распакуйте официальный пакет и выберите «Установить из INF» в карточке устройства. Перед самостоятельным запуском внешнего установщика сделайте копии вручную.");
            view.Section("Перед установкой");
            view.Para("Сохраните работу и подключите питание. Для установки одного пакета потребуется подтверждение. Если после обновления возникнет проблема, откройте свойства устройства в диспетчере устройств и нажмите «Откатить» на вкладке «Драйвер», если эта функция доступна.");
            view.Section("Данные");
            view.Para("Оборудование определяется локально. При поиске Windows обращается к службе обновлений, а driv запрашивает официальные каталоги и страницы моделей. В CSV входят также отключённые устройства и их аппаратные идентификаторы.");
            view.window.ShowDialog();
        }

        public static bool Package(Window owner, Review match, bool final)
        {
            var offer = match.Offer;
            var view = new Details(owner, final ? "Подтверждение установки" : "Сведения о пакете", match.Title, match.Source + "    ·    Центр обновления Windows");
            view.Note(match.Note);
            view.Field("Версия пакета", offer.Version);
            view.Field("Дата пакета", offer.Date);
            view.Field("Производитель", offer.Manufacturer);
            view.Field("Класс", offer.ClassName);
            if (offer.Bytes > 0) view.Field("Размер загрузки", "до " + Review.Size(offer.Bytes));
            view.Field("ИД оборудования", offer.HardwareId);
            foreach (var item in match.Devices)
            {
                view.Section(item.Name);
                view.Field(match.Offline ? "Сохранённая версия" : "Текущая версия", item.Version);
                view.Field("Дата драйвера", item.Date);
                view.Field("Поставщик", item.Provider);
            }
            if (offer.Description != "")
            {
                view.Section("Описание Windows Update");
                view.Para(offer.Description, 13, "Sub");
            }
            if (match.Allowed)
            {
                view.cancel.Content = "Отмена";
                view.Section(final ? "Загрузка и установка" : "Повторная проверка");
                view.Para(final ? "Сохраните работу и подключите питание. Перед заменой driv сохранит и проверит установленный пакет, если он есть. Затем Windows загрузит выбранный драйвер. Может потребоваться перезагрузка."
                    : "driv запросит права администратора, повторно проверит пакет и попросит подтвердить установку в отдельном окне.");
                if (offer.Optional) view.Note("Необязательный пакет. Устанавливайте его, только если он решает проблему с устройством.");
                var accept = view.Command(final ? "Скачать и установить" : "Продолжить", true);
                if (final)
                {
                    if (offer.Eula.Length != 0)
                    {
                        view.Section("Лицензионное соглашение");
                        view.body.Children.Add(new TextBox { Text = offer.Eula, Height = 160, TextWrapping = TextWrapping.Wrap, IsReadOnly = true,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13, Padding = new Thickness(7) });
                    }
                    var check = new CheckBox { Content = offer.Eula.Length == 0 ? "Подтверждаю установку этого пакета" : "Принимаю условия соглашения и подтверждаю установку",
                        Margin = new Thickness(0,14,0,5), FontWeight = FontWeights.SemiBold };
                    accept.IsEnabled = false;
                    check.Checked += (s,e) => accept.IsEnabled = true;
                    check.Unchecked += (s,e) => accept.IsEnabled = false;
                    view.body.Children.Add(check);
                }
            }
            return view.window.ShowDialog() == true && match.Allowed;
        }
    }

    internal static class Installer
    {
        public static int Run(Application app, Guid id, int revision, string[] recovery = null)
        {
            var label = new TextBlock { Text = "Проверяем права…", FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,18) };
            var panel = new StackPanel { Margin = new Thickness(24) };
            panel.Children.Add(label);
            panel.Children.Add(new ProgressBar { Height = 4, IsIndeterminate = true });
            var window = new Window { Title = "Установка драйвера   ·   driv", Icon = Program.Icon, Content = panel, SizeToContent = SizeToContent.Height,
                Width = 500, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            bool working = true;
            int code = 2;
            window.Closing += (s,e) => e.Cancel = working;
            window.Loaded += async (s,e) =>
            {
                InstallationLock gate = null;
                try
                {
                    gate = new InstallationLock();
                    BatchEntry chosen = null;
                    Action<string> progress = status => window.Dispatcher.Invoke(() => { label.Text = status; });
                    bool reboot = await Task.Run(() => recovery != null ? Recovery.Run(recovery, window, progress) :
                        WindowsUpdates.Install(id, revision, progress,
                        offer =>
                        {
                            var match = new Review(Inventory.Read(), offer);
                            if (!match.Allowed) throw new InvalidOperationException(match.Block);
                            if (!window.Dispatcher.Invoke(() => Details.Package(window, match, true))) return false;
                            var current = new Review(Inventory.Read(),offer);
                            if (!current.Allowed || new BatchEntry(match).Id != new BatchEntry(current).Id)
                                throw new InvalidOperationException("Состав устройств или драйвер изменился. Повторите поиск.");
                            Recovery.Protect(current.Devices,progress);
                            chosen = new BatchEntry(current);
                            return true;
                        }, () =>
                        {
                            var latest=new Review(Inventory.Read(),chosen.Windows.Offer);
                            if (!latest.Allowed || chosen.Id!=new BatchEntry(latest).Id)
                                throw new InvalidOperationException("Состав устройств или драйвер изменился во время загрузки. Установка остановлена.");
                        }));
                    code = reboot ? 3010 : 0;
                    MessageBox.Show(window, reboot ? "Для завершения операции перезагрузите компьютер." :
                        "Windows подтвердила выполнение операции. Список драйверов будет обновлён.", "driv", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (OperationCanceledException) { code = 1; }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, "Не удалось установить пакет", MessageBoxButton.OK, MessageBoxImage.Warning); }
                finally { if(gate!=null)gate.Dispose(); working = false; window.Close(); }
            };
            app.Run(window);
            return code;
        }
    }
}
