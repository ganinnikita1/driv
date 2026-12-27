using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DriverScope
{
    internal sealed partial class Dashboard
    {
        void DeviceAction(Device d,string command)
        {
            if (busy) return;
            if (command == "history" || command == "backup")
            {
                History(d,command == "backup");
                return;
            }
            if (command != "--inf" && command != "--rollback") return;
            string message = command == "--inf"
                ? "Распакуйте официальный пакет драйвера на локальный диск. После запроса прав администратора выберите INF-файл. Перед установкой вы увидите версию и подпись пакета."
                : "Windows попробует восстановить предыдущий драйвер. Для возврата к конкретной версии выберите «Мои копии» в карточке устройства.";
            if (MessageBox.Show(Window,d.Name + "\n\n" + message + "\n\nПродолжить?", "driv", MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                RunElevated(command + " " + Recovery.Token(d));
        }

        void History(Device device, bool save = false)
        {
            if (busy || pc == null) return;
            try
            {
                var history = new BackupView(Window,pc,device,save);
                var record = history.Open();
                if (record == null) return;
                var target = pc.Devices.Single(d => String.Equals(d.Id,record.DeviceId,StringComparison.OrdinalIgnoreCase));
                RunElevated("--restore " + Recovery.Token(target) + " " + record.Key);
            }
            catch (Exception ex) { MessageBox.Show(Window,ex.Message,"Резервные копии",MessageBoxButton.OK,MessageBoxImage.Warning); }
        }
    }

    internal sealed class BackupView
    {
        readonly Window window;
        readonly ComputerSnapshot pc;
        readonly ListBox list;
        readonly TextBox query;
        List<BackupRecord> records;
        Device scope;
        bool working;
        BackupRecord chosen, restoreTarget;
        Button Button(string name) { return (Button)window.FindName(name); }
        TextBlock Text(string name) { return (TextBlock)window.FindName(name); }
        BackupRecord Selected { get { return list.SelectedItem as BackupRecord; } }

        public BackupView(Window owner, ComputerSnapshot pc, Device scope, bool save)
        {
            window = (Window)Program.Load("Backups.xaml");
            window.Owner = owner; window.Icon = Program.Icon;
            window.Height = Math.Min(window.Height,SystemParameters.WorkArea.Height - 18);
            this.pc = pc;
            this.scope = scope;
            query = (TextBox)window.FindName("Query");
            list = (ListBox)window.FindName("Records");
            records = BackupStore.ReadAll();
            Text("Status").Text = "Перед заменой driv сохраняет пакет в вашем профиле Windows и проверяет его файлы. Одинаковые пакеты хранятся в одном экземпляре. Прошивка и настройки устройства в копию не входят.";
            list.SelectionChanged += (s,e) =>
            {
                Selection();
                // Automation can queue Invoke at input priority before a selection change.
                // Keep the intended row until earlier requests have been processed.
                var row = Selected;
                window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => restoreTarget = row));
            };
            query.TextChanged += (s,e) => Filter();
            Button("ShowAll").Click += (s,e) => { this.scope = null; query.Clear(); Filter(); };
            var restore = Button("Restore");
            restore.Click += (s,e) =>
            {
                if (working || !restore.IsEnabled || Selected == null || Selected != restoreTarget) return;
                chosen = Selected;
                window.Close();
            };
            window.Closed += (s,e) => restore.IsEnabled = false;
            Button("Verify").Click += (s,e) => Verify();
            Button("Folder").Click += (s,e) => Program.Open(window,BackupStore.Root);
            Button("SaveAll").Click += (s,e) =>
            {
                if (MessageBox.Show(window,"Сохранить пакеты всех подключённых устройств с доступным INF? Первое копирование может занять несколько минут и несколько гигабайт на диске.",
                    "Резервное копирование",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes) Save(null);
            };
            window.Closing += (s,e) => e.Cancel = working;
            if (save && scope != null) window.Loaded += (s,e) => Save(scope);
            Filter();
            SetWorking(false);
        }

        public BackupRecord Open() { window.ShowDialog(); return chosen; }

        void SetWorking(bool on)
        {
            working = on;
            ((ProgressBar)window.FindName("Progress")).Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            query.IsEnabled = list.IsEnabled = Button("ShowAll").IsEnabled = Button("SaveAll").IsEnabled = !on;
            Button("Folder").IsEnabled = !on && Directory.Exists(BackupStore.Root);
            Selection();
        }

        void Selection()
        {
            var r = Selected;
            var target = r == null ? null : pc.Devices.FirstOrDefault(d=>String.Equals(d.Id,r.DeviceId,StringComparison.OrdinalIgnoreCase));
            bool same = target != null && target.Version == r.Version && String.Equals(target.Inf,r.Inf,StringComparison.OrdinalIgnoreCase) && target.Date == r.Date;
            Button("Verify").IsEnabled = !working && r != null;
            Button("Restore").IsEnabled = !working && target != null && !Recovery.Firmware(target) && !same;
            Text("Choice").Text = r == null ? "Копий в списке — " + list.Items.Count :
                target == null ? "Подключите устройство и обновите список." : Recovery.Firmware(target) ? "Для прошивки нужны средства производителя." :
                same ? "Эта версия уже установлена." : "Сейчас установлено — " + Review.Show(target.Version);
        }

        void Filter()
        {
            var previous = Selected;
            string q = query.Text.Trim();
            Text("Prompt").Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            list.ItemsSource = records.Where(r => (scope == null || String.Equals(scope.Id,r.DeviceId,StringComparison.OrdinalIgnoreCase))
                && (q.Length == 0 || (r.Name + " " + r.Provider + " " + r.Version + " " + r.Inf).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
            Text("Empty").Text = list.Items.Count > 0 ? "" : q.Length > 0 ? "Совпадений нет." :
                scope != null ? "Копий для «" + scope.Name + "» пока нет. В карточке устройства нажмите «Создать копию»." :
                "Копий пока нет. Сохраните все пакеты или откройте нужное устройство и нажмите «Создать копию».";
            if (previous != null && list.Items.Contains(previous)) list.SelectedItem = previous;
            else if (list.Items.Count > 0) list.SelectedIndex = 0;
            Selection();
        }

        async void Verify()
        {
            var r = Selected;
            if (working || r == null) return;
            SetWorking(true);
            Text("Status").Text = "Проверяем файлы " + r.Name + "…";
            try
            {
                string check = await Task.Run(() =>
                {
                    string source = BackupStore.Verify(r);
                    var target = pc.Devices.FirstOrDefault(d=>String.Equals(d.Id,r.DeviceId,StringComparison.OrdinalIgnoreCase));
                    if (target == null) return "Файлы целы. Для проверки совместимости подключите устройство.";
                    string inf = DeviceDriver.Published(r.Inf,source) ?? source;
                    string signer = DeviceDriver.VerifySignature(inf);
                    using (var node = new DeviceDriver(target.Id))
                    {
                        node.Select(inf);
                        if (node.Version != r.Version || (node.Date != "" && r.Date != "" && node.Date != r.Date))
                            throw new InvalidDataException("Сведения в INF не совпали с описанием копии.");
                        return "Файлы целы. Windows подтвердила совместимость и подпись пакета " + node.Version + " (" + signer + ").";
                    }
                });
                Text("Status").Text = check;
            }
            catch (Exception ex) { Text("Status").Text = "Проверка не пройдена. " + ex.Message; }
            finally { SetWorking(false); }
        }

        async void Save(Device single)
        {
            if (working) return;
            SetWorking(true);
            Text("Status").Text = "Проверяем подключённые устройства…";
            try
            {
                var errors = new List<string>();
                int saved = await Task.Run(() =>
                {
                    var all = Inventory.Read().Devices.Where(d=>!String.IsNullOrEmpty(d.Inf) && (single == null || d.Id == single.Id)).ToList();
                    if (all.Count == 0) throw new InvalidOperationException("Устройство или его INF больше не доступны.");
                    int done=0;
                    foreach (var d in all)
                    {
                        ++done;
                        window.Dispatcher.Invoke(() => { Text("Status").Text = "Копируем и проверяем пакет " + done + " из " + all.Count + "    ·    " + d.Name; });
                        try { BackupStore.Save(d); }
                        catch (Exception ex) { errors.Add(d.Name + " — " + ex.Message); }
                    }
                    return done - errors.Count;
                });
                records = BackupStore.ReadAll();
                scope = single; query.Clear(); Filter();
                Text("Status").Text = errors.Count == 0 ? (single != null ? "Копия сохранена и проверена. " + single.Name :
                    "Для устройств сохранено и проверено копий — " + saved + ". Уже существующие пакеты использованы повторно.") :
                    "Сохранено — " + saved + ". Ошибок — " + errors.Count + ". " + errors[0];
            }
            catch (Exception ex) { Text("Status").Text = "Не удалось создать копию. " + ex.Message; }
            finally { SetWorking(false); }
        }
    }
}
