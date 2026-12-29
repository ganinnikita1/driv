using System;
using System.Collections.Generic;
using System.Security.Principal;

namespace DriverScope
{
    // Only synthetic entries are used here. No process enumeration, handles,
    // messages, working-set changes or interaction with the user's desktop.
    internal static class ProcessChecks
    {
        static int passed;
        static void Check(bool success,string title)
        {
            if (!success) throw new Exception("Process policy: "+title);
            ++passed;
        }

        static ProcessEntry Demo()
        {
            return new ProcessEntry {Pid=91,Started=1000000,Name="Sample",NativePath=@"C:\User\Apps\Sample.exe",
                NativeWindow=new IntPtr(73),CanClose=true,CanTrim=true,Bytes=1024};
        }

        internal static int Run()
        {
            passed=0;
            Check(ProcessReview.StillRunning(1000000,258),"active process handle");
            Check(!ProcessReview.StillRunning(1000000,0),"signalled process has exited");
            Check(!ProcessReview.StillRunning(1000000,UInt32.MaxValue),"failed wait cannot confirm a live process");
            Check(!ProcessReview.StillRunning(0,258),"unknown start time");
            var user=new SecurityIdentifier("S-1-5-21-1-2-3-1001");
            var other=new SecurityIdentifier("S-1-5-21-1-2-3-1002");
            Check(ProcessReview.SameUser(1,1,user,new SecurityIdentifier(user.Value)),"equal SID");
            Check(!ProcessReview.SameUser(1,1,user,other),"different owner");
            Check(!ProcessReview.SameUser(2,1,user,user),"different session");
            Check(!ProcessReview.SameUser(0,0,user,user),"service session");
            Check(!ProcessReview.SameUser(1,1,null,user) && !ProcessReview.SameUser(1,1,user,null),"unavailable owner");

            var parents=new Dictionary<int,int> {{1,2},{2,3},{3,0},{4,1},{5,2}};
            Check(ProcessReview.Ancestors(1,parents).SetEquals(new[]{1,2,3}),"all parents except children");
            parents[3]=2;
            Check(ProcessReview.Ancestors(1,parents).SetEquals(new[]{1,2,3}),"parent PID reuse cycle");
            parents[2]=6;
            Check(ProcessReview.Ancestors(1,parents).SetEquals(new[]{1,2,6}),"exited parent");

            const string root=@"C:\Windows";
            foreach (string value in new[] {null,"","program.exe",@"\\server\app\a.exe",@"C:\Users\X\install.tmp",
                @"C:\Windows\Explorer.exe",@"C:\wIndoWs\sYsTEM32\example.exe",@"C:\App\sample:alias.exe",
                @"C:\Apps\DRIV.exe",@"E:\Apps\DriverScope.exe",@"C:\Tools\taskMgr.ExE",@"D:\Services\svchost.exe",
                @"C:\Program Files\Windows Defender\platform.exe",@"D:\WindowsApps\MicrosoftWindows.Client\app.exe"})
                Check(ProcessReview.ProtectedImage(value,root),"protected component "+value);
            Check(ProcessReview.ProtectedImage(Demo().NativePath,""),"cannot determine OS path");
            Check(!ProcessReview.ProtectedImage(Demo().NativePath,root),"ordinary application");
            Check(!ProcessReview.ProtectedImage(@"C:\WindowsTools\utility.exe",root),"directory boundary");

            foreach(bool elevated in new[]{true,false})
            foreach(bool protectedProcess in new[]{true,false})
            foreach(bool multiple in new[]{true,false})
            foreach(bool window in new[]{true,false})
            {
                var app=Demo();
                if(!window)app.NativeWindow=IntPtr.Zero;
                ProcessReview.Authorize(app,elevated,protectedProcess,multiple);
                bool allowed=!elevated && !protectedProcess;
                Check(app.HasWindow==(multiple || window) && app.CanTrim==allowed &&
                    app.CanClose==(allowed && window && !multiple),"window and permissions");
                Check(String.IsNullOrEmpty(app.Reason)==app.CanClose,"reason for disabled action");
            }
            var selected=Demo();
            foreach(var mutate in new Action<ProcessEntry>[] {
                x=>x.Pid++, x=>x.Started++, x=>x.Name="Changed",x=>x.NativePath=@"D:\Other\sample.exe",
                x=>x.NativePath=null,x=>x.Started=0,x=>x.Pid=-1,x=>x.CanClose=x.CanTrim=false})
            {
                var current=Demo();mutate(current);
                Check(!ProcessReview.Matches(selected,current,true) && !ProcessReview.Matches(selected,current,false),
                    "stale or forbidden process");
            }
            Check(!ProcessReview.Matches(null,selected,false) && !ProcessReview.Matches(selected,null,true),"absent process");
            var active=Demo();
            active.Bytes*=10;
            active.Hung=true;
            active.NativePath=active.NativePath.ToUpperInvariant();
            Check(ProcessReview.Matches(selected,active,true) && ProcessReview.Matches(selected,active,false),
                "normal memory and responsiveness changes");
            active.NativeWindow=new IntPtr(92);
            Check(!ProcessReview.Matches(selected,active,true) && ProcessReview.Matches(selected,active,false),
                "replaced window");
            active.NativeWindow=IntPtr.Zero;
            Check(!ProcessReview.Matches(selected,active,true),"window disappeared");
            active=Demo();selected.CanClose=false;
            Check(!ProcessReview.Matches(selected,active,true),"original close unavailable");
            selected.CanTrim=false;
            Check(!ProcessReview.Matches(selected,active,false),"original trim unavailable");
            return passed;
        }
    }
}
