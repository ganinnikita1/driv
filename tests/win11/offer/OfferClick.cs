using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using DriverScope;

internal static partial class LiveClick
{
    const string Before = "100.101.104.28400", OldInf = Lab + @"old\netkvm.inf";
    const string Pci = @"PCI\VEN_1AF4&DEV_1041&";
    const string Consent = "Подтверждаю загрузку и установку перечисленных пакетов";
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, IntPtr param);

    static Device Target(ComputerSnapshot pc)
    {
        var d = pc.Devices.Single(x => x.Id.StartsWith(Pci,StringComparison.OrdinalIgnoreCase));
        Require(d.ErrorCode == 0 && d.Signed == true && String.Equals(d.ClassName,"Net",StringComparison.OrdinalIgnoreCase) &&
            d.HardwareIds.Any(h => h.StartsWith(Pci,StringComparison.OrdinalIgnoreCase)) &&
            d.Name.IndexOf("VirtIO",StringComparison.OrdinalIgnoreCase) >= 0, "Not a healthy signed VirtIO NIC.");
        return d;
    }

    // Use the local WUA cache populated by the actual release search. No EULA API calls.
    static BatchEntry Candidate()
    {
        Require(File.ReadAllText(Lab + "vm-only.txt").Trim() == "DriverScope-QEMU-Lab-v1", "Wrong VM marker.");
        using (var user = WindowsIdentity.GetCurrent())
            Require(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator), "Guest must already be elevated.");
        var pc = Inventory.Read();
        var d = Target(pc);
        Require(d.Version == Before && DeviceDriver.Published(d.Inf, OldInf) != null, "Wrong baseline.");
        dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
        dynamic searcher = session.CreateUpdateSearcher();
        searcher.Online = false;
        searcher.IncludePotentiallySupersededUpdates = false;
        dynamic result = searcher.Search("Type='Driver' AND IsInstalled=0 AND IsHidden=0 AND DeploymentAction=*");
        Require((int)result.ResultCode == 2 && (int)result.Updates.Count == 1, "Local WUA results not a single package.");
        dynamic raw = result.Updates[0];
        Require((bool)raw.EulaAccepted, "EULA not accepted previously. Cancel.");
        var parse = typeof(WindowsUpdates).GetMethod("Describe",BindingFlags.NonPublic | BindingFlags.Static);
        var o = (DriverOffer)parse.Invoke(null,new object[]{(object)raw});
        var e = new BatchEntry(new Review(pc,o));
        Require(e.Available && e.Devices.Count == 1 && e.Devices[0].Id == d.Id &&
            String.IsNullOrEmpty(o.Eula) && Version.Parse(o.Version) > Version.Parse(Before) &&
            o.HardwareId.StartsWith(Pci,StringComparison.OrdinalIgnoreCase) &&
            o.Title.IndexOf("Red Hat",StringComparison.OrdinalIgnoreCase) >= 0 &&
            String.Equals(o.ClassName,"Net",StringComparison.OrdinalIgnoreCase), "Wrong identity, device, provider or version.");
        Log("validated cached WUA offer " + o.Title + " id=" + e.Id + " target=" + d.Id + " EulaAccepted=true");
        return e;
    }

    static string[] Labels(AutomationElement w)
    {
        return Controls(w,ControlType.Text).Select(t => t.Current.Name.Replace("\r","")).ToArray();
    }

    static AutomationElement Button(AutomationElement w,string name)
    {
        return Controls(w,ControlType.Button).SingleOrDefault(b => b.Current.Name == name && b.Current.AutomationId != "Close");
    }

    static void Press(AutomationElement w, int pid, string name)
    {
        Require(!done && Search.Elapsed < Budget && w.Current.ProcessId == pid &&
            (name == "Отмена" || name == "Закрыть" || name == "Продолжить" || name == "Скачать и установить"),
            "Blocked UI action.");
        var button = Button(w,name);
        Require(button != null && button.Current.IsEnabled && button.Current.ProcessId == pid,"Missing button " + name);
        Log("offer invoke pid=" + pid + " " + name);
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    static bool Matches(AutomationElement w, BatchEntry e)
    {
        var text = Labels(w);
        return text.Contains(e.Source) && text.Contains(e.Title) && text.Contains(e.Summary.Replace("\r","")) &&
            !text.Contains("Вне очереди") && !text.Any(s => s.Contains("лицензионн")) &&
            Controls(w,ControlType.Edit).Length == 0;
    }

    static AutomationElement ChildWindow(int pid,string prefix)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h,unused) => {
            uint owner;
            GetWindowThreadProcessId(h,out owner);
            if (owner != pid || !IsWindowVisible(h)) return true;
            var title = new StringBuilder(240);
            GetWindowText(h,title,title.Capacity);
            if (!title.ToString().StartsWith(prefix,StringComparison.Ordinal)) return true;
            found = h;
            return false;
        },IntPtr.Zero);
        return found == IntPtr.Zero ? null : AutomationElement.FromHandle(found);
    }

    static bool Offer(AutomationElement dialog, AutomationElement cancel)
    {
        var choices = Controls(dialog,ControlType.CheckBox);
        if (choices.Length != 1 || Labels(dialog).Contains("Вне очереди"))
        {
            Log("SKIP not exactly one selectable package or additional entries present");
            return false;
        }
        BatchEntry e;
        try
        {
            e = Candidate();
            Require(Matches(dialog,e) && choices[0].Current.Name == e.Title,"Preview does not match local WUA offer.");
            var toggle = (TogglePattern)choices[0].GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState == ToggleState.Off) toggle.Toggle();
            Thread.Sleep(350);
            Require(toggle.Current.ToggleState == ToggleState.On && Labels(dialog).Any(s => s.StartsWith("Выбрано — 1")) &&
                Budget - Search.Elapsed > TimeSpan.FromSeconds(120), "Selection or remaining time insufficient.");
        }
        catch (Exception ex) { Log("SKIP " + ex.Message); return false; }

        Press(dialog,app.Id,"Продолжить");
        bool submitted = false, closed = false, success = false;
        int child = 0;
        string previous = "";
        while (!done && Search.Elapsed < Budget)
        {
            Thread.Sleep(400);
            var kids = Process.GetProcessesByName("driv").Where(p => p.Id != app.Id).ToArray();
            Require(kids.Length <= 1,"Unexpected extra process.");
            if (kids.Length == 0)
            {
                if (child != 0) break;
                continue;
            }
            using (var p = kids[0])
            {
                if (child == 0)
                {
                    child = p.Id;
                    using (var info = new ManagementObject("Win32_Process.Handle='" + child + "'"))
                    {
                        info.Get();
                        Require(String.Equals((string)info["ExecutablePath"],Release,StringComparison.OrdinalIgnoreCase) &&
                            ((string)info["CommandLine"]).EndsWith(" --batch " + e.Id,StringComparison.Ordinal),
                            "Child package ID or executable mismatch.");
                    }
                    Log("PASS child --batch identity verified");
                }
                Require(p.Id == child,"Unexpected child replacement.");
                if (closed) continue;
                var confirm = ChildWindow(child,"Подтверждение установки");
                if (confirm != null && !submitted)
                {
                    Thread.Sleep(350);
                    try
                    {
                        var box = Controls(confirm,ControlType.CheckBox).Single();
                        var toggle = (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
                        Require(Matches(confirm,e) && toggle.Current.ToggleState == ToggleState.Off &&
                            (box.Current.Name == Consent || Labels(confirm).Contains(Consent)) &&
                            !Button(confirm,"Скачать и установить").Current.IsEnabled,"Ambiguous confirmation or EULA.");
                        Require(Candidate().Id == e.Id && Budget - Search.Elapsed > TimeSpan.FromSeconds(80),"Offer changed or too little time left.");
                        toggle.Toggle();
                        Thread.Sleep(300);
                        Require(toggle.Current.ToggleState == ToggleState.On && Matches(confirm,e),"Confirmation changed.");
                        Press(confirm,child,"Скачать и установить");
                        submitted = true;
                    }
                    catch (Exception ex)
                    {
                        Log("SKIP confirmation " + ex.Message);
                        Press(confirm,child,"Отмена");
                        closed = true;
                    }
                    continue;
                }
                var progress = ChildWindow(child,"Проверка выбранных пакетов");
                if (progress == null) continue;
                string state = String.Join(" / ",Labels(progress));
                if (state != previous) { Log("queue " + state); previous = state; }
                if (Button(progress,"Закрыть") != null)
                {
                    success = state.Contains("Установка завершена");
                    Press(progress,child,"Закрыть");
                    closed = true;
                }
            }
        }
        Require(!done && child != 0 && closed,"No terminal queue status.");
        var now = Target(Inventory.Read());
        Log("postcheck " + now.Id + " version=" + now.Version + " signed=true PnP=0");
        Require(now.Id == e.Devices[0].Id && now.Version == (submitted ? e.Windows.Offer.Version : Before),
            "Installed driver does not match the observed action.");
        if (submitted)
        {
            Require(success,"Queue did not report completed installation.");
            var copy = BackupStore.ReadAll().First(r => r.DeviceId == now.Id && r.Version == Before);
            Require(File.ReadAllBytes(BackupStore.Verify(copy)).SequenceEqual(File.ReadAllBytes(OldInf)), "Backup INF mismatch.");
            Log("PASS actual WUA upgrade and verified backup " + copy.Digest);
        }
        while (!done && (!all.Current.IsEnabled || !scan.Current.IsEnabled)) Thread.Sleep(250);
        return true;
    }
}
