using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    internal static class WatchChecks
    {
        static int passed;
        static void Check(bool state,string text)
        {
            if (!state) throw new Exception("Watch: "+text);
            ++passed;
        }

        static async Task TimeoutCase()
        {
            var query=new ScanQuery<int>();
            using (var block=new ManualResetEventSlim(false))
            {
                bool limited=false, protectedCall=false;
                try
                {
                    try { await query.Run(()=>{block.Wait();return 5;},TimeSpan.FromMilliseconds(20),"test"); }
                    catch (TimeoutException) {limited=true;}
                    try { await query.Run(()=>99,TimeSpan.FromSeconds(1),"test"); }
                    catch (InvalidOperationException) {protectedCall=true;}
                }
                finally {block.Set();}
                Check(limited && protectedCall,"timeout and overlap");
                for (int i=0;i<100;i++)
                {
                    try
                    {
                        int n=await query.Run(()=>11,TimeSpan.FromSeconds(1),"test");
                        Check(n==11,"discard stale result");return;
                    }
                    catch (InvalidOperationException) {}
                    await Task.Delay(10);
                }
                throw new Exception("Native query did not recover.");
            }
        }

        internal static int Run()
        {
            passed=0;
            const string app=@"C:\Test Folder\driv.exe";
            string command="\""+app+"\" --watch";
            var now=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
            foreach (int hours in new[]{1,6,12,24})
            {
                Check(WatchSettings.EffectiveHours(hours,command,app)==hours,"registered interval");
                var clock=new WatchPlan(hours,now,new string[0]);
                Check(clock.Due(now,false) && !clock.Due(now,true),"first and busy");
                clock.Complete(now,true);
                Check(!clock.Due(now.AddHours(hours).AddSeconds(-1),false) && clock.Due(now.AddHours(hours),false),"next scan");
                Check(clock.Due(now.AddDays(2),false),"resume after sleep");
                clock.Complete(now,false);
                Check(!clock.Due(now.AddMinutes(29),false) && clock.Due(now.AddMinutes(30),false),"retry");
            }
            foreach (object value in new object[]{null,"6",-1,7,0,Int32.MaxValue})
                Check(WatchSettings.EffectiveHours(value,command,app)==0,"invalid interval");
            foreach (object value in new object[]{null,123,app+" --watch",command+" --install",command.Replace("--watch","--WATCH"),command.Replace("Folder","Other")})
                Check(WatchSettings.EffectiveHours(1,value,app)==0,"wrong registration");
            var off=new WatchPlan(0,now,new string[0]);
            Check(!off.Due(now.AddYears(1),false),"off");
            var schedule=new WatchPlan(1,now,new[]{"invalid",null});
            Check(schedule.History.Length==0,"ignore unknown history");
            var d=new Device { Name="Test",Id="MOCK",ClassName="Net",HardwareIds=new[]{"MOCK"},CompatibleIds=new string[0],
                Inf="oem0.inf",Version="1.0.0.0",Date="01.01.2026",Provider="Test" };
            var pc=new ComputerSnapshot {Devices=new List<Device>{d},Disconnected=new List<Device>(),OS="Windows 11"};
            var offer=new DriverOffer {Id=Guid.NewGuid(),Revision=1,Title="Test",HardwareId="MOCK",
                Date="02.01.2026",ClassName="Net",Version="2.0.0.0",Optional=true};
            var wu=new BatchEntry(new Review(pc,offer));
            Check(schedule.Record(new[]{wu,wu})==1 && schedule.HasWindows,"new optional Windows offer");
            Check(schedule.Record(new[]{wu})==0,"avoid repeated notification");
            schedule=new WatchPlan(1,now,schedule.History);
            Check(schedule.Record(new BatchEntry[0])==0 && schedule.Record(new[]{wu})==0,"restart and partial results");
            offer.Revision++;
            Check(schedule.Record(new[]{wu})==1,"Windows revision changed");
            offer.Version="0.9.9.9";
            Check(schedule.Record(new[]{new BatchEntry(new Review(pc,offer))})==0,"no downgrade notification");
            var v=new VendorResult{Brand="Intel",Package=true,Category="Net",Title="LAN",DeviceId=d.Id,
                Url="https://www.intel.com/",Version="3.1"};
            var info=new BatchEntry(pc,v);
            Check(schedule.Record(new[]{info})==0 && schedule.CatalogChanges==0,"only learn catalog on first run");
            v.Version="3.2";
            Check(schedule.Record(new[]{info,info})==0 && schedule.CatalogChanges==1,"new publication independent of installable packages");
            Check(schedule.Record(new[]{info})==0 && schedule.CatalogChanges==0,"no repeated publication alert");
            var gpu=new VendorResult {Brand="NVIDIA",Kind="nvidia-exe",Version="621.00",Title="test"};
            var allowed=new BatchEntry(pc,gpu){Block=""};
            Check(schedule.Record(new[]{allowed})==1 && !schedule.HasWindows,"fresh manufacturer offer");
            gpu.DownloadUrl="https://www.nvidia.com/";
            Check(schedule.Record(new[]{allowed})==0,"URL alone is not a new release");
            gpu.Version="622.00";
            Check(schedule.Record(new[]{allowed})==1,"version change");
            Check(schedule.History.All(x=>x.Length==64 && x.All(Uri.IsHexDigit)),"only fingerprints in history");
            Task.Run((Func<Task>)TimeoutCase).GetAwaiter().GetResult();
            return passed;
        }
    }
}
