using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Microsoft.Win32;

// Drives only the unmodified driv release on a disposable QEMU guest desktop.
// No application library, synthetic search results, driver API or install command.
internal static class LiveClick
{
    const string Lab = @"C:\DSLab\", Release = Lab + "driv.exe";
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly object Output = new object();
    static readonly ManualResetEvent Started = new ManualResetEvent(false);
    static readonly Stopwatch Search = new Stopwatch();
    static readonly TimeSpan Budget = ReleasePin.Search;
    static Process app;
    static IntPtr main;
    static uint uiThread;
    static AutomationElement window, all, scan, headline, hint;
    static string last;
    static long heartbeat;
    static int clicks, previews, failures;
    static volatile bool done;

    delegate bool Visit(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id, Visit visit, IntPtr param);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int limit);

    static void Log(string text)
    {
        string line = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " LIVE " +
            text.Replace("\r", "").Replace("\n", " | ");
        lock (Output)
        {
            File.AppendAllText(Lab + "live.log", line + "\r\n", Utf8);
            Console.WriteLine(line);
        }
    }

    static void Require(bool good, string description)
    {
        if (!good) throw new InvalidOperationException(description);
    }

    static AutomationElement Id(string id)
    {
        return window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
    }

    static AutomationElement[] Controls(AutomationElement root, ControlType type)
    {
        return root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
            .Cast<AutomationElement>().ToArray();
    }

    static void CheckProcess()
    {
        Require(!app.HasExited, "driv exited unexpectedly.");
        foreach (var other in Process.GetProcessesByName("driv"))
            using (other) Require(other.Id == app.Id, "Unexpected additional driv process pid=" + other.Id);
    }

    static void Startup()
    {
        while (!done)
        {
            Thread.Sleep(350);
            CheckProcess();
            app.Refresh();
            if (!FirstRun.Ready(app)) continue;
            main = app.MainWindowHandle;
            if (main == IntPtr.Zero || app.MainWindowTitle != "driv") continue;
            uint owner;
            uiThread = GetWindowThreadProcessId(main, out owner);
            Require(uiThread != 0 && owner == app.Id, "Wrong release window.");
            window = AutomationElement.FromHandle(main);
            if (window == null) continue;
            all = Id("UpdateAll");
            if (all == null || !all.Current.IsEnabled) continue;
            scan = Id("Scan"); headline = Id("Headline"); hint = Id("Hint");
            Require(scan != null && headline != null && hint != null && scan.Current.IsEnabled,
                "Local scan did not expose the expected UI.");
            Log("release pid=" + app.Id + " local scan ready, UpdateAll enabled, headline=" + headline.Current.Name);
            return;
        }
    }

    static IntPtr Modal()
    {
        IntPtr found = IntPtr.Zero;
        EnumThreadWindows(uiThread, (hwnd, unused) =>
        {
            if (hwnd == main || !IsWindowVisible(hwnd)) return true;
            var title = new StringBuilder(240);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString().StartsWith("Обновление драйверов", StringComparison.Ordinal))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // Deliberately narrow allow-list. No other button may be invoked, including Continue.
    static void Invoke(AutomationElement b, bool cancel)
    {
        Require(!done && Search.Elapsed < Budget && b.Current.ProcessId == app.Id &&
            b.Current.ControlType == ControlType.Button && b.Current.IsEnabled, "UI action blocked.");
        Require(cancel ? (b.Current.Name == "Отмена" || b.Current.Name == "Закрыть")
            : (b == all && b.Current.AutomationId == "UpdateAll"), "Unexpected UI command.");
        Log("invoke " + (cancel ? b.Current.Name : "UpdateAll «Обновить всё»") + " at " + Search.Elapsed);
        ((InvokePattern)b.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    static void Preview(IntPtr hwnd, bool partial)
    {
        ++previews;
        Log("preview opened, partial=" + partial);
        AutomationElement dialog = null, cancel = null;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 15 && !done)
        {
            Thread.Sleep(150);
            dialog = AutomationElement.FromHandle(hwnd);
            if (dialog == null || dialog.Current.ProcessId != app.Id) continue;
            var buttons = Controls(dialog, ControlType.Button);
            cancel = buttons.FirstOrDefault(b => b.Current.Name == "Отмена") ??
                buttons.FirstOrDefault(b => b.Current.Name == "Закрыть" && b.Current.AutomationId != "Close");
            if (cancel != null) break;
        }
        Require(cancel != null, "Cannot identify safe preview cancellation.");
        try
        {
            var labels = Controls(dialog, ControlType.Text).Select(t => t.Current.Name).ToArray();
            var boxes = Controls(dialog, ControlType.CheckBox);
            int picked = 0;
            foreach (var b in boxes)
            {
                var state = ((TogglePattern)b.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState;
                if (state == ToggleState.On) ++picked;
                Log("candidate selected=" + state + " title=" + b.Current.Name);
            }
            Log("preview selectable=" + boxes.Length + " selected=" + picked + " excludedSection=" +
                labels.Contains("Вне очереди") + " notice=" + String.Join(" / ", labels.Take(7)));
            if (partial)
                Require(boxes.Length > 0 && labels.Any(t => t.Contains("Windows Update не завершил поиск")),
                    "Misleading preview after failed Windows Update.");
        }
        finally { Invoke(cancel, true); }
        timer.Restart();
        while ((IsWindowVisible(hwnd) || !all.Current.IsEnabled || !scan.Current.IsEnabled) && !done)
        {
            Require(timer.Elapsed.TotalSeconds < 15, "Dashboard not re-enabled after cancelling.");
            Thread.Sleep(150);
        }
        Log("preview cancelled, dashboard active");
    }

    static string Status()
    {
        string title = headline.Current.Name;
        string line = "UpdateAll=" + all.Current.IsEnabled + " Scan=" + scan.Current.IsEnabled +
            " headline=" + title + " hint=" + hint.Current.Name;
        if (last != line || Search.ElapsedMilliseconds >= heartbeat)
        {
            Log("elapsed=" + Search.Elapsed + " " + line);
            last = line;
            heartbeat = Search.ElapsedMilliseconds + 15000;
        }
        Require(title != "Управление драйвером" && !title.StartsWith("Установка "), "Unexpected installation status.");
        return title;
    }

    static void ReadError()
    {
        ++failures;
        var tab = Id("UpdatesTab");
        if (tab != null && tab.Current.IsEnabled)
        {
            object pattern;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern) &&
                !((SelectionItemPattern)pattern).Current.IsSelected)
                ((SelectionItemPattern)pattern).Select();
        }
        Thread.Sleep(180);
        var info = Id("UpdateInfo");
        string error = info == null ? "" : info.Current.Name;
        if (String.IsNullOrWhiteSpace(error)) error = hint.Current.Name;
        Log("WU_ERROR attempt=" + clicks + " message=" + error);
        Require(!String.IsNullOrWhiteSpace(error) && !error.Contains("не предложил пакетов") &&
            !error.Contains("Запустите поиск"), "Missing Windows Update diagnostic.");
        Require(all.Current.IsEnabled && scan.Current.IsEnabled && Modal() == IntPtr.Zero,
            "UI unavailable after failed search.");
    }

    static bool Attempt()
    {
        CheckProcess();
        Require(Modal() == IntPtr.Zero && all.Current.IsEnabled, "Search cannot start.");
        ++clicks;
        bool busySeen = false;
        int polls = 0;
        var duration = Stopwatch.StartNew();
        if (clicks == 1) { Search.Start(); Started.Set(); }
        Invoke(all, false);
        while (!done && Search.Elapsed < Budget)
        {
            // Catch quick offline failures, especially when WU is already stopped on retry.
            Thread.Sleep(polls++ < 8 ? 15 : 500);
            bool disabled = !all.Current.IsEnabled && !scan.Current.IsEnabled;
            CheckProcess();
            string title = Status();
            bool failed = title.Contains("Windows Update не завершил поиск");
            IntPtr preview = Modal();
            if (preview != IntPtr.Zero)
            {
                Preview(preview, failed);
                CheckProcess();
                if (failed) ReadError();
                return !failed;
            }
            if (title.Contains("Ищем обновления") || disabled)
            {
                if (!busySeen) Log("search started attempt=" + clicks + " buttons disabled");
                busySeen = true;
                continue;
            }
            if (failed && (busySeen || clicks == 1) && all.Current.IsEnabled && scan.Current.IsEnabled)
            {
                Thread.Sleep(350);
                if (Modal() != IntPtr.Zero) continue;
                ReadError();
                return false;
            }
            Require(!title.Contains("Не удалось прочитать список"), "Inventory refresh failed.");
            Require(busySeen || duration.Elapsed.TotalSeconds < 20, "Click did not initiate a new search.");
        }
        throw new TimeoutException("Search exceeded " + Budget.TotalMinutes + " minutes.");
    }

    static void Observe()
    {
        Startup();
        bool completed = Attempt();
        if (!completed && Budget - Search.Elapsed > TimeSpan.FromSeconds(30))
        {
            Log("checking retry after handled Windows Update error");
            completed = Attempt();
        }
        CheckProcess();
        Require(all.Current.IsEnabled && scan.Current.IsEnabled && Modal() == IntPtr.Zero, "Dashboard not active.");
        Log("observed search=" + (completed ? "COMPLETED" : "WU_ERROR_HANDLED") + " clicks=" + clicks +
            " previews=" + previews + " errors=" + failures + " UI active, no consent or additional driv process observed");
    }

    [MTAThread]
    static int Main(string[] args)
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        if (args.Length != 0 || !String.Equals(AppDomain.CurrentDomain.BaseDirectory, Lab, StringComparison.OrdinalIgnoreCase) ||
            (string)Registry.GetValue(bios, "SystemManufacturer", "") != "QEMU" ||
            (string)Registry.GetValue(bios, "SystemProductName", "") != "DriverScopeLab") return 2;
        try { Console.OutputEncoding = Utf8; } catch (IOException) { }
        try
        {
            Require(Process.GetProcessesByName("driv").Length == 0, "Close the previous driv first.");
            using (ReleasePin.Open(Release, Log))
            using (app = Process.Start(new ProcessStartInfo(Release) { UseShellExecute = false, WorkingDirectory = Lab }))
            {
                try
                {
                    // Bound even a stalled synchronous UI Automation call from outside its worker thread.
                    var work = Task.Run((Action)Observe);
                    var finished = ((IAsyncResult)work).AsyncWaitHandle;
                    if (WaitHandle.WaitAny(new[] { Started, finished }, ReleasePin.Startup) == WaitHandle.WaitTimeout)
                        throw new TimeoutException("Local startup timed out.");
                    if (!work.IsCompleted && (Search.Elapsed >= Budget || !finished.WaitOne(Budget - Search.Elapsed)))
                        throw new TimeoutException("Live search timed out after " + Budget.TotalMinutes + " minutes.");
                    work.GetAwaiter().GetResult();
                }
                finally
                {
                    done = true;
                    if (!app.HasExited && app.MainWindowHandle == main && main != IntPtr.Zero) app.CloseMainWindow();
                }
                Require(app.WaitForExit(15000) && app.ExitCode == 0, "driv did not close normally.");
            }
            Log("RESULT PASS release closed, exit=0");
            return 0;
        }
        catch (TimeoutException ex) { Log("RESULT TIMEOUT " + ex.Message); return 3; }
        catch (Exception ex) { Log("RESULT FAIL " + ex); return 1; }
    }
}
