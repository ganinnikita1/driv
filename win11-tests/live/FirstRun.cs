using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.Win32;

// The launchers validate the guest, process and pinned binary before reaching this gate.
// Close only the optional first-run wizard. Never accept terms or invoke an installer.
internal static class FirstRun
{
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr owner);

    internal static bool Ready(Process app)
    {
        if (Object.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\driv","SetupSeen",null),1))
            return true;
        IntPtr owner=app.MainWindowHandle;
        if (owner==IntPtr.Zero || app.MainWindowTitle!="driv") return false;
        IntPtr popup=GetLastActivePopup(owner);
        if (popup==owner || popup==IntPtr.Zero) return false;
        var dialog=AutomationElement.FromHandle(popup);
        if (dialog==null || dialog.Current.ProcessId!=app.Id ||
            dialog.Current.AutomationId!="SetupCenter" || dialog.Current.Name!="Настройка компьютера · driv")
            return false;
        var skip=dialog.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty,"SetupClose"));
        if (skip!=null && skip.Current.ProcessId==app.Id && skip.Current.Name=="Пропустить" &&
            skip.Current.ControlType==ControlType.Button && skip.Current.IsEnabled)
            ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
        return false;
    }
}
