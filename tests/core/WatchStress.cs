using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixture=DriverScope.CatalogFreshnessChecks;

namespace DriverScope
{
    // UTC values, inventory, responses, retry delays and failures are all test inputs.
    // No watch session, registry, tray, network or hardware access.
    internal static class WatchStress
    {
        static readonly DateTime Epoch=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        static readonly HashSet<string> failures=new HashSet<string>();
        static int assertions;
        static void Check(bool success,string label)
        {
            ++assertions;
            if(!success)failures.Add(label);
        }

        static void Adjustments()
        {
            var rng=new Random(21242);
            foreach(int hours in new[]{1,6,12,24})
            {
                var plan=new WatchPlan(hours,Epoch,new string[0]);
                Check(plan.Due(Epoch.AddHours(-1),false),"corrected clock before initial tick");
                var now=Epoch;
                for(int step=0;step<1024;++step)
                {
                    bool ok=step%3==0;
                    plan.Complete(now,ok);
                    int minutes=ok?60*hours:30;
                    int progress=rng.Next(1,minutes);
                    var tick=now.AddMinutes(progress);
                    Check(!plan.Due(tick,false),"early tick");
                    var corrected=tick.AddMinutes(-rng.Next(1,12000));
                    var next=corrected.AddMinutes(minutes-progress);
                    Check(!plan.Due(corrected,false) && plan.DueUtc==next,"backwards adjustment lost elapsed interval");
                    Check(!plan.Due(next.AddTicks(-1),false) && !plan.Due(next,true) && plan.Due(next,false),
                        "missed exact retry after adjustment");
                    var wake=next.AddDays(1+step%8);
                    Check(!plan.Due(wake,true) && plan.Due(wake,false),"resume while busy");
                    plan.Complete(wake,true);
                    Check(!plan.Due(wake,false) && plan.DueUtc==wake.AddHours(hours),"catch-up caused repeated scan");
                    now=wake;
                }
            }
        }

        static BatchEntry Windows(ComputerSnapshot pc,int id,int revision=1)
        {
            var device=pc.Devices[0];
            return new BatchEntry(new Review(pc,new DriverOffer {
                Id=new Guid(id,0,0,new byte[8]),Revision=revision,HardwareId=device.HardwareIds[0],Title="Network "+id,
                ClassName="Net",Version="33.1.1.1",Date="01.04.2026"}));
        }
        static BatchEntry Catalog(ComputerSnapshot pc,string version)
        {
            return new BatchEntry(pc,new VendorResult{ Brand="Intel",Package=true,Category="Net",Title="LAN",
                DeviceId=pc.Devices[0].Id,Url="https://www.intel.com/",Version=version });
        }
        static void Sources()
        {
            var device=Fixture.Device("Intel","Demo","8086&DEV_1234","Net");
            var pc=Fixture.Computer("Demo",device);
            var plan=new WatchPlan(6,Epoch,new string[0]);
            for(int i=1;i<=128;++i)
            {
                var windows=Windows(pc,1,i);
                var vendor=new BatchEntry(pc,new VendorResult { Brand="Intel",Kind="intel-exe",Package=true,
                    Current=device.Version,NativeVersion="33.1.1."+i,Version="33."+i,Title="Wireless",
                    DeviceId=device.Id,Url="https://www.intel.com/",DownloadUrl="https://downloadmirror.intel.com/1234/WiFi-Sample.exe"});
                var catalog=Catalog(pc,"7."+i);
                Check(vendor.Available && !catalog.Available,"fixture classification");
                Check(plan.Record(new[]{windows,windows})==1 && plan.HasWindows,"new Windows revision");
                Check(plan.Record(new[]{catalog,catalog})==0 && plan.CatalogChanges==(i==1?0:1),"catalog baseline and changes");
                Check(plan.Record(new[]{vendor,vendor})==1 && !plan.HasWindows,"source handover");
                vendor.Vendor.DownloadUrl="https://downloadmirror.intel.com/9876/WiFi-Sample.exe";
                Check(plan.Record(new BatchEntry[0])==0 && plan.CatalogChanges==0,"interrupted scan retained alert count");
                plan=new WatchPlan(12,Epoch,plan.History);
                Check(plan.Record(new[]{vendor,catalog,windows})==0 && plan.CatalogChanges==0,"duplicate after source recovery");
            }
            var many=Enumerable.Range(1,511).Select(i=>Windows(pc,i)).ToArray();
            var baseline=Catalog(pc,"1");
            var changed=Catalog(pc,"2");
            string key=BatchEntry.Hash(new[]{"catalog","Intel","Net",device.Id,""});
            var saved=new[]{key,BatchEntry.Hash(new[]{key,"1",""})};
            foreach(bool imported in new[]{false,true})
            foreach(int n in new[]{509,510,511})
            {
                plan=new WatchPlan(1,Epoch,imported?saved:new string[0]);
                if(!imported)plan.Record(new[]{baseline});
                Check(plan.Record(many.Take(n))==n && plan.History.Length<=512,"capacity of partial history");
                Check(plan.History.Contains(key)==(n<511),"orphaned or discarded marker at "+n);
                plan=new WatchPlan(1,Epoch,plan.History);
                plan.Record(new[]{baseline});
                Check(plan.CatalogChanges==0,"lost revision while retaining its marker at "+n);
                plan.Record(new[]{changed});
                Check(plan.CatalogChanges==1,"did not learn recovered catalog at "+n);
            }
            var original=new WatchPlan(1,Epoch,new string[0]);
            original.Record(new[]{many[0],baseline});
            var mixed=original.History.SelectMany(id=>new[]{id.ToLowerInvariant(),id}).ToArray();
            var restored=new WatchPlan(1,Epoch,mixed);
            Check(restored.History.Length==original.History.Length,"duplicate history differing only by hex case");
            restored=new WatchPlan(1,Epoch,original.History.Select(id=>id.ToLowerInvariant()));
            Check(restored.Record(new[]{many[0],baseline})==0 && restored.CatalogChanges==0,"changed case repeated a notification");
        }

        static void LateQueries()
        {
            var query=new ScanQuery<byte[]>();
            var other=new ScanQuery<int>();
            for(int i=0;i<8;i++)
            using(var release=new ManualResetEventSlim())
            using(var returned=new ManualResetEventSlim())
            {
                bool fault=(i%2)!=0;
                WeakReference payload=null;
                int overlap=0;
                try
                {
                    bool timedOut=false;
                    try
                    {
                        query.Run(()=>{
                            try
                            {
                                if(!release.Wait(8000))throw new IOException("Timeout fixture blocked");
                                if(fault)throw new IOException("Late error");
                                var result=new byte[1024*1024];
                                payload=new WeakReference(result);
                                return result;
                            }
                            finally {returned.Set();}
                        },TimeSpan.FromMilliseconds(15),"sample").GetAwaiter().GetResult();
                    }
                    catch(TimeoutException) {timedOut=true;}
                    Check(timedOut,"missing deadline");
                    for(int j=0;j<20;j++)
                    {
                        bool blocked=false;
                        try {query.Run(()=>{++overlap;return new byte[0];},TimeSpan.FromSeconds(2),"sample").GetAwaiter().GetResult();}
                        catch(InvalidOperationException) {blocked=true;}
                        Check(blocked && overlap==0,"query overlapping a timed-out operation");
                    }
                    Check(other.Run(()=>42,TimeSpan.FromSeconds(3),"other").GetAwaiter().GetResult()==42,"unrelated source blocked");
                }
                finally {release.Set();}
                if(!returned.Wait(8000))throw new TimeoutException("Late response not released");
                if(!fault)
                {
                    for(int j=0;j<8 && payload.IsAlive;j++)
                    {
                        Thread.Sleep(20);
                        GC.Collect();GC.WaitForPendingFinalizers();
                    }
                    Check(!payload.IsAlive,"discarded result retained by idle query");
                }
                bool recovered=false;
                for(int j=0;j<100 && !recovered;j++)
                {
                    try {recovered=query.Run(()=>new byte[]{7},TimeSpan.FromSeconds(3),"retry").GetAwaiter().GetResult()[0]==7;}
                    catch(InvalidOperationException) {Thread.Sleep(10);}
                }
                Check(recovered,"retry after late completion");
                GC.KeepAlive(query);
            }
        }

        internal static int Run()
        {
            assertions=0; failures.Clear();
            Adjustments();
            Sources();
            Task.Run((Action)LateQueries).GetAwaiter().GetResult();
            if(failures.Count>0)throw new Exception("Watch stress: "+String.Join(", ",failures));
            Console.WriteLine("Watch: 4096 clock corrections, 128 source cycles, 8 late replies, {0} checks.",assertions);
            return assertions;
        }
    }
}
