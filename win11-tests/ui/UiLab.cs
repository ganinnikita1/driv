using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DriverScope
{
    // Test assembly only. Read the dashboard state without replacing its event handlers.
    internal sealed partial class Dashboard
    {
        internal ComputerSnapshot LabSnapshot { get { return pc; } }
        internal bool LabIdle { get { return !busy && !installing; } }
        internal bool LabChoosing { get { return choosingUpdates; } }
        internal bool LabInstalling { get { return installing; } }
        internal bool LabHasResults { get { return online; } }
        internal List<VendorResult> LabCatalog { get { return vendors; } }
        internal void LabSearchState(bool searching)
        {
            SetBusy(searching, searching ? "Ищем обновления…" : "Windows Update не завершил поиск", "UiLab");
        }
    }

    internal static class UiLab
    {
        const string Lab = @"C:\DSLab\";
        const string A = "Тест A", B = "Тест Б", Optional = "Тест А (необязательный)", Old = "Тест устаревшей версии";
        const string Eula = "Локальный пример лицензионных условий UiLab.";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static Dashboard dashboard;
        static Button all;
        static int clicks, guardedClicks, opened, closed, peak, cancellations, blocked, toggles;
        static readonly int Self = Process.GetCurrentProcess().Id;
        static volatile string unexpected;
        static readonly Stopwatch actions = new Stopwatch();
        static readonly ConditionalWeakTable<Window, object> tracked = new ConditionalWeakTable<Window, object>();

        static ManagementEventWatcher WatchProcesses()
        {
            var watcher = new ManagementEventWatcher("SELECT * FROM Win32_ProcessStartTrace WHERE ParentProcessID=" +
                Self.ToString(CultureInfo.InvariantCulture) + " OR ProcessName='driv.exe' OR ProcessName='UiLab.exe' OR ProcessName='consent.exe'");
            watcher.EventArrived += (s,e) => unexpected = "Process start: " + e.NewEvent["ProcessName"] +
                " pid=" + e.NewEvent["ProcessID"] + " parent=" + e.NewEvent["ParentProcessID"];
            try
            {
                watcher.Start();
                Log("Win32_ProcessStartTrace armed after release exit");
                return watcher;
            }
            catch (Exception ex)
            {
                watcher.Dispose();
                Log("Process trace unavailable, using snapshots and installation state: " + ex.Message);
                return null;
            }
        }

        static void CheckIdle()
        {
            Require(!dashboard.LabChoosing && dashboard.LabIdle && all.IsEnabled &&
                dashboard.Window.OwnedWindows.Count == 0 && Application.Current.Windows.Count == 1 &&
                opened == closed, "Unexpected busy state or leaked dialog after cancellation.");
            foreach (string name in new[] { "UiLab", "driv", "consent" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) Require(p.Id == Self, "Unexpected " + name + " process pid=" + p.Id);
            Require(unexpected == null, unexpected);
        }

        static void TrackWindow(object source, RoutedEventArgs e)
        {
            var w = (Window)source;
            object seen;
            if (w == dashboard.Window || tracked.TryGetValue(w, out seen)) return;
            tracked.Add(w, new object());
            ++opened;
            peak = Math.Max(peak, opened - closed);
            w.Closed += (s, args) => ++closed;
        }

        static void Log(string text)
        {
            string line = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " UI " +
                text.Replace("\r", "").Replace("\n", " | ");
            File.AppendAllText(Lab + "ui.log", line + "\r\n", Utf8);
            Console.WriteLine(line);
        }

        static void Require(bool good, string description)
        {
            if (!good) throw new InvalidOperationException(description);
        }

        // A separate, unmodified release process. Close an optional first-run window before reading the dashboard.
        // UI Automation reads the real button after the ordinary local inventory scan.
        static void Release()
        {
            string path = Lab + "driv.exe";
            using (ReleasePin.Open(path, Log))
            using (var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Lab }))
            {
                try
                {
                    var timer = Stopwatch.StartNew();
                    while (!p.HasExited && timer.Elapsed < ReleasePin.Startup)
                    {
                        Thread.Sleep(350);
                        p.Refresh();
                        if (!FirstRun.Ready(p)) continue;
                        if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle != "driv") continue;
                        var root = AutomationElement.FromHandle(p.MainWindowHandle);
                        if (root == null) continue;
                        var button = root.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "UpdateAll"));
                        if (button == null || !button.Current.IsEnabled) continue;
                        Require(button.Current.ControlType == ControlType.Button &&
                            button.Current.ProcessId == p.Id, "Unexpected release button.");
                        Log("release pid=" + p.Id + " window=" + p.MainWindowTitle + " UpdateAll enabled after local scan");
                        break;
                    }
                    Require(!p.HasExited && timer.Elapsed < ReleasePin.Startup, "Release scan or UpdateAll discovery failed.");
                }
                finally
                {
                    if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                }
                Require(p.WaitForExit(30000) && p.ExitCode == 0, "Release did not close normally.");
                Log("PASS release driv.exe launch, scan, close, exit=0");
            }
        }

        static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) yield return (T)child;
                foreach (var nested in Children<T>(child)) yield return nested;
            }
        }

        static bool Text(Window w, string value)
        {
            return Children<TextBlock>(w).Any(t => t.Text.StartsWith(value, StringComparison.Ordinal));
        }

        static Button Find(Window w, string name)
        {
            var b = Children<Button>(w).SingleOrDefault(x => Object.Equals(x.Content, name));
            Require(b != null, "Missing button " + name);
            return b;
        }

        static async Task Wait(Func<bool> ready, string step, int seconds = 30)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                Require(timer.Elapsed.TotalSeconds < seconds, "Timeout at " + step);
                await Task.Delay(65);
            }
        }

        static void Click(Button b, bool isolatedPreview = false)
        {
            // The real dashboard path may only open a preview or cancel it.
            // Continue is permitted only on QueueView.Choose called directly by this harness.
            Require(b == all || b.IsCancel || (isolatedPreview && Object.Equals(b.Content, "Продолжить")),
                "Unexpected button command.");
            Require(b.IsVisible && b.IsEnabled && b.ActualWidth > 1 && b.ActualHeight > 1, "Button unavailable " + b.Name);
            var peer = new ButtonAutomationPeer(b);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }

        static async Task Toggle(CheckBox check)
        {
            bool? initial = check.IsChecked;
            check.BringIntoView();
            check.UpdateLayout();
            Require(check.IsEnabled && check.IsVisible, "Checkbox unavailable.");
            var peer = new CheckBoxAutomationPeer(check);
            ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
            await Wait(() => check.IsChecked != initial, "checkbox toggle");
            ++toggles;
        }

        static Window Child()
        {
            var owned = dashboard.Window.OwnedWindows.Cast<Window>().Where(w => w.IsVisible && w.IsLoaded).ToArray();
            Require(owned.Length <= 1 && peak <= 1, "Duplicate modal previews: visible=" + owned.Length + " peak=" + peak);
            return owned.SingleOrDefault();
        }

        static async Task<Window> Dialog()
        {
            await Wait(() => Child() != null, "modal preview");
            var w = Child();
            TrackWindow(w, null);
            w.UpdateLayout();
            Log("opened " + w.Title);
            return w;
        }

        static async Task<Window> Open(string expected)
        {
            dashboard.Window.UpdateLayout();
            string label = ((TextBlock)dashboard.Window.FindName("AllLabel")).Text;
            Require(label == expected && dashboard.LabHasResults && dashboard.LabIdle && Child() == null,
                "Unexpected dashboard state before click: " + label);
            Log("invoke UpdateAll «" + label + "»");
            Click(all);
            var dialog = await Dialog();
            Require(dialog.Title.StartsWith("Обновление драйверов"), "Unexpected modal " + dialog.Title);
            return dialog;
        }

        static async Task CancelPreview(Window w, string caption)
        {
            int before = clicks;
            var button = Find(w, caption);
            Require(button.IsCancel, "Expected cancellation button.");
            Click(button);
            await Wait(() => !w.IsVisible && clicks == before + 1, "cancel preview");
            await Dispatcher.Yield(DispatcherPriority.Background);
            Require(w.DialogResult != true && Child() == null, "Unexpected operation after cancelling.");
            CheckIdle();
            ++cancellations;
            Log("PASS cancel «" + caption + "» idle=true");
        }

        static void ExpectDisabled()
        {
            Require(!all.IsEnabled, "UpdateAll should be disabled.");
            var peer = new ButtonAutomationPeer(all);
            try { ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke(); }
            catch (ElementNotEnabledException) { ++blocked; return; }
            throw new InvalidOperationException("Disabled UpdateAll accepted UI Automation.");
        }

        static async Task Stress()
        {
            int before = opened;
            for (int i = 0; i < 3; ++i)
            {
                var w = await Open("Обновить всё  ·  2");
                var boxes = Children<CheckBox>(w).ToDictionary(x => AutomationProperties.GetName(x));
                var next = Find(w, "Продолжить");
                for (int cycle = 0; cycle < 2; ++cycle)
                {
                    Require(boxes[A].IsChecked == true && boxes[B].IsChecked == true &&
                        boxes[Optional].IsChecked == false && Text(w, "Выбрано — 2") && next.IsEnabled,
                        "Selection leaked between cycles.");
                    await Toggle(boxes[B]);
                    await Toggle(boxes[A]);
                    Require(!next.IsEnabled && Text(w, "Выбрано — 0"), "Empty selection allowed Continue.");
                    await Toggle(boxes[A]);
                    Require(next.IsEnabled && Text(w, "Выбрано — 1"), "Single selection did not restore Continue.");
                    await Toggle(boxes[B]);
                }
                await Toggle(boxes[Optional]);
                Require(boxes[A].IsChecked == false, "Conflicting selection survived.");
                await CancelPreview(w, "Отмена");
            }
            Require(opened == before + 3 && peak == 1, "Unexpected preview count after reopen stress.");
            Log("PASS reopen=3 selection cycles=6, max simultaneous previews=1, zero leaked windows");

            before = opened;
            int prior = clicks, guarded = guardedClicks;
            var snapshot = dashboard.LabSnapshot;
            // Both Invoke calls queue on the same STA before its next input dispatch.
            Click(all);
            Click(all);
            var preview = await Dialog();
            await Dispatcher.Yield(DispatcherPriority.Background);
            Require(dashboard.LabChoosing && Child() == preview && opened == before + 1,
                "Double invocation produced another modal.");
            // Exercise a fresh request while the nested modal dispatcher is already running.
            if (all.IsEnabled) Click(all);
            else ExpectDisabled();
            dashboard.Scan(false);
            await Dispatcher.Yield(DispatcherPriority.Background);
            Require(dashboard.LabChoosing && dashboard.LabIdle && dashboard.LabHasResults &&
                dashboard.LabSnapshot == snapshot && Child() == preview && opened == before + 1,
                "A reentrant scan or second preview started during selection.");
            await CancelPreview(preview, "Отмена");
            Require(opened == before + 1 && clicks - prior == guardedClicks - guarded + 1,
                "More than one unguarded click or duplicate transition.");
            Log("PASS two queued invokes plus one modal request, routed=" + (clicks - prior) +
                " guarded=" + (guardedClicks - guarded) + " previews=1, scan blocked");
        }

        static Device DeviceFor(string key)
        {
            return new Device { Id = @"UILAB\" + key + @"\INSTANCE", Name = "Устройство " + key, Inf = "lab.inf",
                ClassName = "Net", Category = "Сеть", Provider = "UiLab", Manufacturer = "UiLab",
                Version = "2.0.0.0", Date = "01.01.2025", HardwareIds = new[] { @"UILAB\" + key },
                CompatibleIds = new string[0], Signed = true };
        }

        static DriverOffer Offer(string name, Device d, string version, bool optional)
        {
            return new DriverOffer { Id = Guid.NewGuid(), Revision = 1, Title = name, Description = "UiLab",
                Model = d.Name, Manufacturer = "UiLab", ClassName = d.ClassName, HardwareId = d.HardwareIds[0],
                Version = version, Date = "02.02.2026", Optional = optional, Bytes = 1048576, Eula = Eula };
        }

        static async Task PartialFailure()
        {
            // Metadata only. No package is fetched and the result cannot reach RunElevated.
            var wifi = DeviceFor("WIFI");
            wifi.Manufacturer = wifi.Provider = "Intel";
            var pc = new ComputerSnapshot { Model = "UiLab", OS = "Windows 11", Cpu = "QEMU",
                Devices = new List<Device> { wifi }, Disconnected = new List<Device>() };
            dashboard.Display(pc, null);
            dashboard.LabSearchState(true);
            ExpectDisabled();
            ExpectDisabled();
            dashboard.LabSearchState(false);
            Require(all.IsEnabled && dashboard.LabIdle && !dashboard.LabHasResults, "Retry unavailable after error state.");
            Log("PASS simulated search busy=disabled, error=retry enabled (live retry tested separately)");
            dashboard.LabCatalog.Add(new VendorResult { Brand = "Компоненты", Title = "Не удалось проверить каталог" });
            Require(!dashboard.HasInstallableVendors(), "Error-only catalog would open a fake empty preview.");
            var rejected = new VendorResult { Brand = "Intel", Title = "UiLab, только ручная проверка",
                Package = true, Url = "https://www.intel.com/" };
            dashboard.LabCatalog.Add(rejected);
            Require(!dashboard.HasInstallableVendors(), "Non-installable metadata is not an update.");
            Log("PASS partial fixture catalog error and ineligible card excluded");
            var good = new VendorResult { Brand = "Intel", Title = "UiLab Wi-Fi", Kind = "intel-exe",
                Package = true, Url = "https://www.intel.com/", Current = wifi.Version, DeviceId = wifi.Id,
                NativeVersion = "3.0.0.0", DownloadUrl = "https://downloadmirror.intel.com/999999/WiFi-UiLab.exe" };
            dashboard.LabCatalog.Add(good);
            Require(!dashboard.LabHasResults && dashboard.HasInstallableVendors(), "Eligible partial result not detected.");
            var plan = BatchEntry.Plan(pc, new Review[0], dashboard.LabCatalog);
            var choice = dashboard.Window.Dispatcher.InvokeAsync(() => QueueView.Choose(dashboard.Window, plan, false, true));
            var w = await Dialog();
            Require(Text(w, "Windows Update не завершил поиск. Показаны только предложения производителей.") &&
                Text(w, "Вне очереди") && Text(w, rejected.Title) && Children<CheckBox>(w).Count() == 1 &&
                AutomationProperties.GetName(Children<CheckBox>(w).Single()) == good.Title,
                "Missing partial-results warning or incorrect eligible packages.");
            Click(Find(w, "Отмена"));
            await Wait(() => choice.Task.IsCompleted, "cancel partial result");
            Require(await choice.Task == null && dashboard.LabIdle, "Unexpected partial result selection.");
            CheckIdle();
            ++cancellations;
            Log("PASS partial fixture OEM-only warning, one selectable Wi-Fi offer, cancelled");
        }

        static async Task Run()
        {
            Require(!all.IsEnabled, "UpdateAll should be disabled before local inventory.");
            dashboard.Scan(false);
            ExpectDisabled();
            await Wait(() => dashboard.LabIdle, "local inventory", (int)ReleasePin.Startup.TotalSeconds);
            var actual = dashboard.LabSnapshot;
            Require(actual != null && actual.Devices.Count > 0 && all.IsEnabled && !dashboard.LabHasResults,
                "Local scan did not enable UpdateAll.");
            Log("PASS initial=disabled, after Scan(false)=enabled devices=" + actual.Devices.Count + " " + actual.OS);
            using (var trace = await Task.Run((Func<ManagementEventWatcher>)WatchProcesses))
            {
                actions.Start();
                await Exercise(actual);
                await Task.Delay(750);
                CheckIdle();
                actions.Stop();
                Require(peak == 1 && cancellations == 8 && clicks - guardedClicks == 6,
                    "Unexpected modal or dashboard click counts.");
                Log("PASS stress elapsed=" + actions.Elapsed + " toggles=" + toggles + " disabled=" + blocked +
                    " cancelled=" + cancellations + " modal opened=" + opened + " closed=" + closed +
                    " peak=" + peak + " no install state/process observed trace=" + (trace != null));
            }
        }

        static async Task Exercise(ComputerSnapshot actual)
        {
            // A non-null empty result represents a completed search, so the real Click handler
            // goes through PlanUpdates instead of scheduling a Windows Update network search.
            dashboard.Display(actual, new List<DriverOffer>());
            var empty = await Open("Обновить всё");
            Require(Text(empty, "Нет пакетов для автоматической установки") &&
                Text(empty, "Проверенные источники не предложили") && !Children<CheckBox>(empty).Any() &&
                !Children<Button>(empty).Any(btn => Object.Equals(btn.Content, "Продолжить")), "Empty preview is actionable.");
            Log("PASS empty preview, no Continue");
            await CancelPreview(empty, "Закрыть");

            var a = DeviceFor("A");
            var b = DeviceFor("B");
            var pc = new ComputerSnapshot { Model = "UiLab", OS = "Windows 11", Cpu = "QEMU",
                Devices = new List<Device> { a, b }, Disconnected = new List<Device>() };
            var offers = new List<DriverOffer> { Offer(A, a, "3.0.0.0", false), Offer(B, b, "3.0.0.0", false),
                Offer(Optional, a, "4.0.0.0", true), Offer(Old, b, "1.0.0.0", false) };
            dashboard.Display(pc, offers);
            var w = await Open("Обновить всё  ·  2");
            var boxes = Children<CheckBox>(w).ToDictionary(x => AutomationProperties.GetName(x));
            var next = Find(w, "Продолжить");
            Require(Text(w, "Выберите обновления") && Text(w, "Вне очереди") && Text(w, Old) &&
                Text(w, "Номер версии ниже установленного") && boxes.Count == 3 && !boxes.ContainsKey(Old),
                "Downgrade was not excluded.");
            Require(boxes[A].IsChecked == true && boxes[B].IsChecked == true && boxes[Optional].IsChecked == false &&
                Text(w, "Выбрано — 2") && next.IsEnabled, "Unexpected initial selection.");
            Log("PASS local fixture default=2 optional=off downgrade=blocked");
            await Toggle(boxes[Optional]);
            Require(boxes[A].IsChecked == false && boxes[B].IsChecked == true &&
                Text(w, "Выбрано — 2") && next.IsEnabled, "Conflict not resolved.");
            await Toggle(boxes[B]);
            await Toggle(boxes[Optional]);
            Require(Text(w, "Выбрано — 0") && !next.IsEnabled, "Empty selection allows Continue.");
            await Toggle(boxes[A]);
            Require(Text(w, "Выбрано — 1") && next.IsEnabled, "Selection did not enable Continue.");
            Log("PASS conflict resolved, empty Continue=disabled, single Continue=enabled");
            await CancelPreview(w, "Отмена");
            await Stress();

            // Exercise the same selector directly: the return value stays in memory here.
            // Neither Dashboard.PlanUpdates nor an elevated process receives this choice.
            var plan = BatchEntry.Plan(pc, offers.Select(o => new Review(pc, o)), new VendorResult[0]);
            var choice = dashboard.Window.Dispatcher.InvokeAsync(() => QueueView.Choose(dashboard.Window, plan, false));
            w = await Dialog();
            await Toggle(Children<CheckBox>(w).Single(x => AutomationProperties.GetName(x) == A));
            Click(Find(w, "Продолжить"), true);
            await Wait(() => choice.Task.IsCompleted, "standalone selection result");
            var picked = await choice.Task;
            Require(picked != null && picked.Count == 1 && picked[0].Title == B && BatchEntry.Consistent(picked),
                "Wrong selection returned.");
            Log("PASS isolated Continue, one selected item returned to UiLab only");

            var confirmation = dashboard.Window.Dispatcher.InvokeAsync(() => QueueView.Choose(dashboard.Window, picked, true));
            w = await Dialog();
            var install = Find(w, "Скачать и установить");
            var accept = Children<CheckBox>(w).Single();
            Require(!install.IsEnabled && Children<TextBox>(w).Any(x => x.Text == Eula && x.IsReadOnly),
                "Confirmation/EULA not enforced.");
            await Toggle(accept);
            Require(install.IsEnabled, "Confirmation did not enable install.");
            await Toggle(accept);
            Require(!install.IsEnabled, "Revoked confirmation allowed installation.");
            Click(Find(w, "Отмена"));
            await Wait(() => confirmation.Task.IsCompleted, "cancel confirmation");
            Require(await confirmation.Task == null && clicks - guardedClicks == 6 && dashboard.LabIdle,
                "Unexpected confirmation result.");
            CheckIdle();
            ++cancellations;
            Log("PASS isolated consent disabled/enabled/disabled, cancelled without installation");
            await PartialFailure();
        }

        [STAThread]
        static int Main(string[] args)
        {
            const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
            if (args.Length != 0 || !String.Equals(AppDomain.CurrentDomain.BaseDirectory, Lab, StringComparison.OrdinalIgnoreCase) ||
                (string)Registry.GetValue(bios, "SystemManufacturer", "") != "QEMU" ||
                (string)Registry.GetValue(bios, "SystemProductName", "") != "DriverScopeLab") return 2;
            try { Console.OutputEncoding = Utf8; } catch (IOException) { }
            try
            {
                Log("BEGIN " + Environment.OSVersion + " STA " + typeof(Dashboard).Assembly.GetName().Version);
                var smoke = Task.Run((Action)Release);
                Require(smoke.Wait(ReleasePin.Startup + TimeSpan.FromMinutes(1)), "Release check timed out.");
                var app = Program.Setup();
                dashboard = new Dashboard();
                all = (Button)dashboard.Window.FindName("UpdateAll");
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(TrackWindow));
                all.IsEnabledChanged += (s,e) => { if (dashboard.LabInstalling) unexpected = "Installation state entered."; };
                all.Click += (s,e) => { ++clicks; if (dashboard.LabChoosing) ++guardedClicks; };
                int result = 1;
                dashboard.Window.Loaded += async (s,e) =>
                {
                    try
                    {
                        await Run();
                        Log("RESULT PASS real UpdateAll clicks=" + clicks + " preview fixtures only, no install");
                        result = 0;
                    }
                    catch (Exception ex) { Log("RESULT FAIL " + ex); }
                    finally { app.Shutdown(result); }
                };
                app.Run(dashboard.Window);
                return result;
            }
            catch (Exception ex) { Log("RESULT FAIL " + ex); return 1; }
        }
    }
}
