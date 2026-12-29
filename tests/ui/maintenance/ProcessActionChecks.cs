using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.IO;
using DriverScope;
internal class ProcessActionChecks
{
    static int checks=0;
    static void Check(bool state,string text){if(!state)throw new Exception("FAIL "+text);Console.WriteLine("PASS "+text);checks++;}
    static void Run(string mode)
    {
        string signal="ram-"+Guid.NewGuid().ToString("N");
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"MemoryFixture.exe");
        if((File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("Redirected process fixture");
        using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal))
        using(var child=Process.Start(new ProcessStartInfo(path,signal+" "+mode){UseShellExecute=false,CreateNoWindow=true})){
            try{
                if(!ready.WaitOne(12000))throw new Exception("Fixture not ready");
                if(mode=="hung") Thread.Sleep(6100);
                var timer=Stopwatch.StartNew();
                var memory=ProcessReview.Scan();
                Console.WriteLine(mode+" read duration="+timer.ElapsedMilliseconds+"ms partial="+memory.Partial);
                Check(memory.Total>0 && memory.Available>0 && memory.Available<=memory.Total,"physical memory counters");
                Check(memory.Items.Select(x=>x.Bytes).SequenceEqual(memory.Items.Select(x=>x.Bytes).OrderByDescending(x=>x)),"working sets sorted");
                var current=memory.Items.Single(x=>x.Pid==Process.GetCurrentProcess().Id);
                Check(!current.CanTrim && !current.CanClose,"self protected");
                var own=memory.Items.Single(x=>x.Pid==child.Id && x.Name=="MemoryFixture" && string.Equals(x.NativePath,path,StringComparison.OrdinalIgnoreCase));
                Check(!child.HasExited && own.Started==child.StartTime.ToUniversalTime().ToFileTimeUtc(),"process identity");
                bool direct=mode!="multi" && mode!="tray";
                Check(own.CanTrim && own.CanClose==direct && own.Bytes>48*1024*1024,"window, action rights and resident test memory "+own.Reason);
                if(mode=="hung") Check(own.Hung,"application detected as nonresponsive");
                if(mode=="normal" || mode=="tray"){
                    ++own.Started;
                    Check(!ProcessReview.Trim(own).Success && !ProcessReview.Close(own).Success && !child.HasExited,"stale identity blocked");
                    --own.Started;
                    var trim=ProcessReview.Trim(own);
                    Check(trim.Success && trim.Before>trim.After && !child.HasExited,"selected working set reduced, process alive: "+trim.Message);
                }
                var close=ProcessReview.Close(own);
                if(mode=="normal") Check(close.Success && child.HasExited,"normal message and confirmed exit");
                else if(!direct) Check(!close.Success && !child.HasExited,"no close button without a unique window");
                else if(mode=="veto") Check(!close.Success && !child.HasExited && close.Message.Contains("не подтверждено"),"unconfirmed normal close, no force");
                else Console.WriteLine("Delayed close confirmed="+close.Success);
                Check(child.WaitForExit(17000) && child.ExitCode==0,"child exited intentionally, code 0");
                Check(!ProcessReview.Trim(own).Success && !ProcessReview.Close(own).Success,"old record rejected after normal exit");
            }finally{child.WaitForExit(18000);}
        }
    }
    static int Main()
    {
        try{
            Console.WriteLine("Architecture: "+(IntPtr.Size*8));
            foreach(string mode in new[]{"normal","veto","multi","tray","hung"}) Run(mode);
            Console.WriteLine("Total "+checks+" checks.");
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
