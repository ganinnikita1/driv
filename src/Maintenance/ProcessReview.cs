using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DriverScope
{
    internal sealed class ProcessSnapshot
    {
        public long Total { get; set; }
        public long Available { get; set; }
        public bool Partial { get; set; }
        public List<ProcessEntry> Items { get; set; }
        public ProcessSnapshot() { Items=new List<ProcessEntry>(); }
    }

    internal sealed partial class ProcessEntry
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public long Started { get; set; }
        public long Bytes { get; set; }
        public bool Hung { get; set; }
        public bool HasWindow { get; set; }
        public bool CanTrim { get; set; }
        public bool CanClose { get; set; }
        public string Reason { get; set; }
        internal IntPtr NativeWindow;
        internal string NativePath;
    }

    internal sealed class ProcessOutcome
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public long Before { get; set; }
        public long After { get; set; }
    }

    internal static class ProcessReview
    {
        const uint Query=0x1000, Synchronize=0x100000, SetQuota=0x100, WaitTimeout=258;
        const int TokenElevation=20;
        const string Stale="Программа завершилась или изменилась. Обновите список.";
        const string ReadOnly="Для управления программами запустите driv без прав администратора.";
        static readonly HashSet<string> Protected=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "driv", "DriverScope", "explorer", "dwm", "winlogon", "csrss", "wininit", "lsass", "services",
            "svchost", "sihost", "taskhostw", "ctfmon", "conhost", "dllhost", "RuntimeBroker", "taskmgr",
            "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "SearchHost", "SearchApp",
            "SecurityHealthSystray", "MsMpEng", "ApplicationFrameHost", "TrustedInstaller", "WindowsTerminal",
            "msiexec", "TiWorker", "SetupHost", "DriverPackage"
        };

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Size, Load;
            public long Physical, Available, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, Extended;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryCounters
        {
            public uint Size, Faults;
            public UIntPtr Peak, Bytes, PeakPaged, Paged, PeakNonPaged, NonPaged, PageFile, PeakPageFile;
        }

        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct Entry
        {
            public uint Size, Usage;
            public int Pid;
            public IntPtr Heap;
            public uint Module, Threads;
            public int Parent, Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
        }

        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus data);
        [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,uint id);
        [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] static extern bool Process32FirstW(SafeFileHandle list,ref Entry info);
        [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] static extern bool Process32NextW(SafeFileHandle list,ref Entry info);
        [DllImport("kernel32.dll",SetLastError=true)] static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(SafeProcessHandle handle,out long creation,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeProcessHandle handle,uint flags,StringBuilder name,ref int length);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool ProcessIdToSessionId(int pid,out int session);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool IsProcessCritical(SafeProcessHandle handle,out bool critical);
        [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(SafeProcessHandle handle,uint milliseconds);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool K32GetProcessMemoryInfo(SafeProcessHandle handle,ref MemoryCounters data,uint size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool K32EmptyWorkingSet(SafeProcessHandle handle);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(SafeProcessHandle handle,uint access,out SafeFileHandle token);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool GetTokenInformation(IntPtr token,int info,out int value,int size,out int bytes);
        delegate bool WindowVisitor(IntPtr window,IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor,IntPtr state);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window,int relation);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);

        sealed class Context
        {
            internal SecurityIdentifier User;
            internal int Session;
            internal bool Elevated, Partial;
            internal string Windows;
            internal HashSet<int> Family;
            internal Dictionary<int,int> Parents=new Dictionary<int,int>();
            internal Dictionary<int,List<IntPtr>> WindowsByPid=new Dictionary<int,List<IntPtr>>();
        }

        internal static HashSet<int> Ancestors(int pid,IDictionary<int,int> parents)
        {
            var protectedIds=new HashSet<int>();
            while (pid>0 && protectedIds.Add(pid) && parents.TryGetValue(pid,out pid)) { }
            return protectedIds;
        }

        static bool Elevated(IntPtr token)
        {
            int value,size;
            return !GetTokenInformation(token,TokenElevation,out value,4,out size) || size!=4 || value!=0;
        }

        static Context Capture()
        {
            var ctx=new Context {Windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows)};
            using (var user=WindowsIdentity.GetCurrent())
            {
                ctx.User=user.User;
                ctx.Elevated=Elevated(user.Token) || new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
            }
            int self;
            using (var process=Process.GetCurrentProcess()) {self=process.Id;ctx.Session=process.SessionId;}
            using (var list=CreateToolhelp32Snapshot(2,0))
            {
                var info=new Entry {Size=(uint)Marshal.SizeOf(typeof(Entry))};
                if (list.IsInvalid || !Process32FirstW(list,ref info)) throw new Win32Exception();
                do { if (info.Pid>0) ctx.Parents[info.Pid]=info.Parent; } while(Process32NextW(list,ref info));
                if (Marshal.GetLastWin32Error()!=18 || !ctx.Parents.ContainsKey(self))
                    throw new InvalidOperationException("Список процессов неполный. Повторите проверку.");
            }
            ctx.Family=Ancestors(self,ctx.Parents);
            // Never guess which document to close when an app has multiple windows.
            if (!EnumWindows((window,state)=>{
                int pid;
                if (IsWindowVisible(window) && GetWindow(window,4)==IntPtr.Zero && GetWindowThreadProcessId(window,out pid)!=0)
                {
                    List<IntPtr> windows;
                    if (!ctx.WindowsByPid.TryGetValue(pid,out windows)) ctx.WindowsByPid[pid]=windows=new List<IntPtr>();
                    windows.Add(window);
                }
                return true;
            },IntPtr.Zero)) {ctx.WindowsByPid.Clear();ctx.Partial=true;}
            return ctx;
        }

        internal static bool SameUser(int callerSession,int session,SecurityIdentifier caller,SecurityIdentifier owner)
        {
            return callerSession>0 && session==callerSession && caller!=null && caller.Equals(owner);
        }

        internal static bool ProtectedImage(string path,string windows)
        {
            if (String.IsNullOrWhiteSpace(path) || String.IsNullOrWhiteSpace(windows) || path.Length<7 ||
                path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0 || path.Contains("/") ||
                !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith(windows.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase) ||
                path.IndexOf(@"\WindowsApps\Microsoft",StringComparison.OrdinalIgnoreCase)>=0 ||
                path.IndexOf(@"\Windows Defender\",StringComparison.OrdinalIgnoreCase)>=0) return true;
            return Protected.Contains(Path.GetFileNameWithoutExtension(path));
        }

        internal static void Authorize(ProcessEntry item,bool callerElevated,bool blocked,bool multiple)
        {
            item.HasWindow=multiple || item.NativeWindow!=IntPtr.Zero;
            item.CanClose=item.CanTrim=false;
            if (callerElevated) item.Reason=ReadOnly;
            else if (blocked) item.Reason="Системная или защищённая программа.";
            else
            {
                item.CanTrim=true;
                item.CanClose=item.NativeWindow!=IntPtr.Zero && !multiple;
                item.Reason=item.CanClose ? "" : multiple ? "Закройте окна программы вручную." : "Нет окна для закрытия.";
            }
        }

        static long WorkingSet(SafeProcessHandle handle)
        {
            var data=new MemoryCounters {Size=(uint)Marshal.SizeOf(typeof(MemoryCounters))};
            if (!K32GetProcessMemoryInfo(handle,ref data,data.Size)) throw new Win32Exception();
            return checked((long)data.Bytes.ToUInt64());
        }

        // GetProcessTimes leaves the exit time undefined for running processes.
        // Only a non-signalled process handle with a valid start time is eligible.
        internal static bool StillRunning(long created,uint waitResult)
        {
            return created>0 && waitResult==WaitTimeout;
        }

        static ProcessEntry Read(Context ctx,SafeProcessHandle handle,int pid)
        {
            int session;
            long created,exit,kernel,user;
            if (handle.IsInvalid || !ProcessIdToSessionId(pid,out session) || session!=ctx.Session ||
                !GetProcessTimes(handle,out created,out exit,out kernel,out user) ||
                !StillRunning(created,WaitForSingleObject(handle,0))) return null;
            bool blocked;
            SafeFileHandle token;
            if (!OpenProcessToken(handle,8,out token)) return null;
            using (token)
            using (var owner=new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (!SameUser(ctx.Session,session,ctx.User,owner.User)) return null;
                blocked=Elevated(owner.Token);
            }
            var buffer=new StringBuilder(4096);
            int length=buffer.Capacity;
            if (!QueryFullProcessImageName(handle,0,buffer,ref length)) return null;
            var path=buffer.ToString();
            var item=new ProcessEntry {Pid=pid,Started=created,NativePath=path,Name=Path.GetFileNameWithoutExtension(path),
                Bytes=WorkingSet(handle)};
            bool critical;
            blocked=blocked || ctx.Family.Contains(pid) || ProtectedImage(path,ctx.Windows) ||
                !IsProcessCritical(handle,out critical) || critical;
            List<IntPtr> windows;
            bool hasWindow=ctx.WindowsByPid.TryGetValue(pid,out windows);
            if (hasWindow)
            {
                if (windows.Count==1 && IsWindowEnabled(windows[0])) item.NativeWindow=windows[0];
                try {item.Hung=windows.Any(IsHungAppWindow);}
                catch(EntryPointNotFoundException) {ctx.Partial=true;}
            }
            Authorize(item,ctx.Elevated,blocked,hasWindow && item.NativeWindow==IntPtr.Zero);
            return item;
        }

        public static ProcessSnapshot Scan()
        {
            var memory=new MemoryStatus {Size=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
            if (!GlobalMemoryStatusEx(ref memory)) throw new Win32Exception();
            var snapshot=new ProcessSnapshot {Total=memory.Physical,Available=memory.Available};
            var ctx=Capture();
            foreach (int pid in ctx.Parents.Keys)
            {
                int session;
                if (!ProcessIdToSessionId(pid,out session) || session!=ctx.Session) continue;
                try
                {
                    using (var handle=OpenProcess(Query|Synchronize,false,pid))
                    {
                        var item=Read(ctx,handle,pid);
                        if (item!=null) snapshot.Items.Add(item);
                    }
                }
                catch (Exception ex)
                {
                    if (!(ex is Win32Exception || ex is ArgumentException || ex is UnauthorizedAccessException ||
                        ex is System.Security.SecurityException || ex is InvalidOperationException)) throw;
                    ctx.Partial=true;
                }
            }
            snapshot.Items=snapshot.Items.OrderByDescending(i=>i.Bytes).ThenBy(i=>i.Pid).ToList();
            snapshot.Partial=ctx.Partial;
            return snapshot;
        }

        internal static bool Matches(ProcessEntry chosen,ProcessEntry current,bool close)
        {
            if (chosen==null || current==null || chosen.Pid<=0 || chosen.Pid!=current.Pid ||
                chosen.Started<=0 || chosen.Started!=current.Started || String.IsNullOrWhiteSpace(chosen.NativePath) ||
                !String.Equals(chosen.NativePath,current.NativePath,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(chosen.Name,current.Name,StringComparison.OrdinalIgnoreCase)) return false;
            return close ? chosen.CanClose && current.CanClose && chosen.NativeWindow!=IntPtr.Zero && chosen.NativeWindow==current.NativeWindow
                : chosen.CanTrim && current.CanTrim;
        }

        static ProcessOutcome Fail(string message)
        {
            return new ProcessOutcome {Message=message};
        }

        static ProcessOutcome Apply(ProcessEntry chosen,bool close)
        {
            if (chosen==null || chosen.Pid<=0 || chosen.Started<=0 || !(close?chosen.CanClose:chosen.CanTrim)) return Fail(Stale);
            try
            {
                var ctx=Capture();
                if (ctx.Elevated) return Fail(ReadOnly);
                if (!ctx.Parents.ContainsKey(chosen.Pid) || ctx.Family.Contains(chosen.Pid)) return Fail(Stale);
                // Recheck identity, ownership, permissions and current window while holding
                // the same process handle used for measuring, trimming and waiting for exit.
                using (var handle=OpenProcess(Query|Synchronize|(close?0:SetQuota),false,chosen.Pid))
                {
                    if (handle.IsInvalid) throw new Win32Exception();
                    var current=Read(ctx,handle,chosen.Pid);
                    if (!Matches(chosen,current,close) || WaitForSingleObject(handle,0)!=WaitTimeout) return Fail(Stale);
                    if (close)
                    {
                        var window=current.NativeWindow;
                        int pid;
                        if (!IsWindowVisible(window) || !IsWindowEnabled(window) || GetWindow(window,4)!=IntPtr.Zero ||
                            GetWindowThreadProcessId(window,out pid)==0 || pid!=current.Pid) return Fail(Stale);
                        if (!PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero)) throw new Win32Exception();
                        uint wait=WaitForSingleObject(handle,1800);
                        if (wait!=0) return Fail("Запрос отправлен. Закрытие не подтверждено. Проверьте окно программы.");
                        return new ProcessOutcome {Success=true,Before=current.Bytes,Message="Программа "+current.Name+" закрыта."};
                    }
                    if (!K32EmptyWorkingSet(handle)) throw new Win32Exception();
                    // The initial count can be zero while the program is already faulting
                    // pages back in. Report a fresh observation, not guaranteed savings.
                    if (WaitForSingleObject(handle,300)!=WaitTimeout) return Fail(Stale);
                    long after=WorkingSet(handle);
                    return new ProcessOutcome {Success=true,Before=current.Bytes,After=after,
                        Message="Рабочий набор "+current.Name+" — "+Review.Size(current.Bytes)+" → "+Review.Size(after)+
                        ". При обращении к данным Windows снова загрузит страницы в память."};
                }
            }
            catch (Exception ex)
            {
                if (!(ex is Win32Exception || ex is UnauthorizedAccessException || ex is InvalidOperationException ||
                    ex is ArgumentException || ex is System.Security.SecurityException)) throw;
                return Fail("Операция недоступна. "+ex.Message);
            }
        }

        public static ProcessOutcome Trim(ProcessEntry entry) {return Apply(entry,false);}
        public static ProcessOutcome Close(ProcessEntry entry) {return Apply(entry,true);}
    }
}
