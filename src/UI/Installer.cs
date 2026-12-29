using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DriverScope
{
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
