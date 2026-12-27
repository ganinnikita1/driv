using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Fixture = DriverScope.CatalogFreshnessChecks;

namespace DriverScope
{
    // All responses, device IDs and clocks are local test data. No HTTP, WUA, UAC or registry writes.
    internal static class CatalogStressChecks
    {
        static readonly List<string> errors=new List<string>();
        static int assertions;
        static void Check(bool success,string label)
        {
            ++assertions;
            if (!success && errors.Count<16) errors.Add(label);
        }

        static void Schedule()
        {
            var epoch=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
            var rng=new Random(7319);
            foreach (int hours in new[]{1,6,12,24})
            {
                var clock=new WatchPlan(hours,epoch,new string[0]);
                var now=epoch;
                for(int i=0;i<3000;i++)
                {
                    bool ok=rng.Next(3)!=0;
                    clock.Complete(now,ok);
                    var next=now.AddMinutes(ok?hours*60:30);
                    Check(!clock.Due(next.AddTicks(-1),false) && clock.Due(next,false) &&
                        !clock.Due(next,true) && clock.Due(next.AddDays(1),false),"clock "+hours+" step "+i);
                    now=next.AddMinutes(rng.Next(250));
                }
            }

            var dev=Fixture.Device("Intel","Demo","8086&DEV_1234","Net");
            var pc=Fixture.Computer("Demo",dev);
            var all=Enumerable.Range(1,768).Select(i=>new BatchEntry(new Review(pc,new DriverOffer {
                Id=new Guid(i,0,0,new byte[8]),Revision=1,HardwareId=dev.HardwareIds[0],Title="Network "+i,
                ClassName="Net",Version="33.1.1.1",Date="01.04.2026"}))).ToArray();
            var cat=new VendorResult{ Brand="Intel",Package=true,Category="Net",Title="LAN",DeviceId=dev.Id,
                Url="https://www.intel.com/",Version="3.1" };
            var catalog=new BatchEntry(pc,cat);
            foreach (int n in new[]{0,1,255,509,510,511,512,513,768})
            {
                var queue=all.Take(n).Concat(new[]{catalog,catalog}).ToArray();
                var plan=new WatchPlan(1,epoch,new string[0]);
                Check(plan.Record(queue)==Math.Min(n,512) && plan.CatalogChanges==0,"first batch "+n);
                for (int i=0;i<4;i++)
                {
                    plan=new WatchPlan(1,epoch,plan.History);
                    Check(plan.Record(queue)==0 && plan.CatalogChanges==0 && plan.History.Length<=512,
                        "repeat after restart, Windows entries="+n+" round="+i);
                }
            }
            var versions=Enumerable.Range(1,550).Select(i=>new BatchEntry(pc,new VendorResult{
                Brand="Intel",Category="Net",Package=true,DeviceId=dev.Id,Url="https://www.intel.com/",
                Title="LAN",Version="7."+i})).ToArray();
            var same=new WatchPlan(6,epoch,new string[0]);
            same.Record(versions);
            same.Record(versions);
            Check(same.CatalogChanges==0,"repeat many variants for one catalog group");
            same.Record(versions.Reverse());
            Check(same.CatalogChanges==0,"reordered variants over capacity");
            var overflow=new WatchPlan(24,epoch,new string[0]);
            overflow.Record(all);
            Check(overflow.Record(all.Reverse())==0,"same large set returned in reverse order");
            var watch=new WatchPlan(24,epoch,new string[0]);
            watch.Record(versions.Take(2));
            watch.Record(new[]{versions[2],versions[2],versions[1]});
            Check(watch.CatalogChanges==1,"one alert per new publication");
            watch.Record(new BatchEntry[0]);
            watch.Record(versions.Take(3));
            Check(watch.CatalogChanges==0,"partial scan retains old publications");
            Console.WriteLine("Clock transitions: 12000. History boundaries: 0 to 768 offers, 550 variants.");
        }

        static void Race()
        {
            // Callers enter together and keep the first native operation blocked.
            // No second operation can be admitted until the test releases the gate.
            const int workers=8;
            for (int round=0;round<24;round++)
            {
                var query=new ScanQuery<int>();
                using (var ready=new CountdownEvent(workers))
                using (var entered=new CountdownEvent(workers))
                using (var start=new ManualResetEventSlim())
                using (var finish=new ManualResetEventSlim())
                {
                    var jobs=new Task<int>[workers];
                    var threads=Enumerable.Range(0,workers).Select(i=>new Thread(()=>{
                        ready.Signal();
                        start.Wait();
                        jobs[i]=query.Run(()=>{finish.Wait();return 5;},TimeSpan.FromSeconds(15),"stress");
                        entered.Signal();
                    }){IsBackground=true}).ToArray();
                    foreach(var thread in threads) thread.Start();
                    if(!ready.Wait(10000)) throw new TimeoutException("Test workers not ready");
                    start.Set();
                    try {if (!entered.Wait(10000)) throw new TimeoutException("Request gate");}
                    finally {finish.Set();}
                    foreach (var t in threads) t.Join();
                    int accepted=0, refused=0;
                    foreach (var job in jobs)
                    {
                        try { if (job.GetAwaiter().GetResult()==5) accepted++; }
                        catch(InvalidOperationException) {refused++;}
                    }
                    Check(accepted==1 && refused==workers-1,"overlap round "+round+" admitted "+accepted);
                    Check(query.Run(()=>11,TimeSpan.FromSeconds(10),"retry").GetAwaiter().GetResult()==11,"gate recovery");
                }
            }
            Console.WriteLine("Simultaneous requests: 24 groups of 8, each followed by a retry.");
        }

        static void Amd()
        {
            var d=Fixture.Device("AMD","AMD Radeon RX 7600","1002&DEV_1234");
            var pc=Fixture.Computer("Demo",d);
            const string page="<h1>AMD Radeon RX 7600 Drivers and Downloads</h1>Windows 11 - 64-Bit Edition";
            const string valid="<h1>AMD Software: Adrenalin Edition 26.10.1</h1><td>AMD Radeon RX 7600</td>"+
                "<li>AMD Software: Adrenalin Edition 26.10.1 Driver Version for Windows 11 Windows Driver Store Version 32.0.101.2</li>";
            string card=Fixture.AmdCard("26.10.1","2026-10-10");
            string old=Fixture.AmdCard("26.9.1","2026-09-10");
            Func<string,string,BatchEntry> check=(html,notes)=>new BatchEntry(pc,
                ChipCatalog.Lookup(pc,d,11,url=>url.Contains("drivers.html/")?html:notes));
            Check(check(page+card,valid).Available,"AMD baseline");
            foreach(string extra in new[]{".9",".100",".0.1"})
            {
                Check(!check(page+card,valid.Replace("32.0.101.2","32.0.101.2"+extra)).Available,
                    "AMD native version truncated "+extra);
                Check(!check(page+card,valid.Replace("26.10.1</h1>","26.10.1"+extra+"</h1>")).Available,
                    "AMD release ID truncated "+extra);
            }
            foreach(string change in new[]{"Preview","WHQL Preview","Non-WHQL"})
                Check(!check(page+card.Replace("WHQL",change),valid).Available,"AMD channel "+change);
            Check(!check(page+card.Replace("WHQL</p>","Preview</p><p>Adrenalin 20.1.1 WHQL</p>"),valid).Available,
                "AMD WHQL must belong to the selected release");
            Check(check(page+card.Replace("WHQL","WHQL (Recommended)"),valid).Available,"AMD recommended WHQL");
            Check(check(page+card+Fixture.AmdCard("27.1.2","2027-01-02","Non-WHQL"),valid).Available,
                "AMD choose current certified package over a newer preview");
            var rng=new Random(899);
            for (int i=0;i<160;i++)
            {
                string shuffled=String.Join("",new[]{card,old,old,Fixture.AmdCard("27.1.2","2027-01-02","Preview")}
                    .OrderBy(x=>rng.Next()));
                string html=page+shuffled+"<button class=\"accordion-button\">Windows 10 - 64-Bit Edition</button>"+
                    Fixture.AmdCard("29.1.1","2029-01-01");
                int cut=rng.Next(valid.Length-6);
                Check(check(html,valid).Available && !check(html,valid.Substring(0,cut)).Available,
                    "AMD order and interrupted notes "+i);
            }
            for(int step=0;step<2;step++)
            {
                int n=0;
                var item=ChipCatalog.Lookup(pc,d,11,url=>{
                    if (n++==step) throw new WebException("fixture",WebExceptionStatus.Timeout);
                    return page+card;
                });
                Check(!new BatchEntry(pc,item).Available,"AMD timeout step "+step);
            }
            Console.WriteLine("AMD: 160 shuffled catalog pairs with truncated notes, mismatched versions and timeouts.");
        }

        static void Nvidia()
        {
            var d=Fixture.Device("NVIDIA","NVIDIA GeForce RTX 4060","10DE&DEV_1234");
            var pc=Fixture.Computer("Demo",d);
            Func<string,string> data=url=>{
                if (url.Contains("lookupValueSearch")) return "<LookupValueSearch><LookupValues><LookupValue><Name>"+
                    (url.Contains("TypeID=2")?"GeForce RTX 40 Series":d.Name)+
                    "</Name><Value>1</Value></LookupValue></LookupValues></LookupValueSearch>";
                if (url.Contains("processFind")) return Fixture.NvRow("124","620.02","January 4, 2026");
                var info=new { ID="124", Version="620.02", DetailsURL="https://www.nvidia.com/en-us/drivers/details/124/",
                    IsWHQL="1",IsBeta="0",HasNetInst="0",IsActive="1",IsEmailRequired="0",Is64Bit="1",IsDC="1",
                    Name="GeForce Game Ready Driver",OSName="Windows 11",
                    series=new[]{new {products=new[]{new {productName=d.Name}}}},
                    DownloadURL="https://us.download.nvidia.com/Windows/620.02/620.02-desktop-win10-win11-64bit-international-dch-whql.exe" };
                return new JavaScriptSerializer().Serialize(new {Success="1",IDS=new[]{new {downloadInfo=info}}});
            };
            var stages=new[]{data("lookupValueSearchTypeID=2"),data("lookupValueSearch"),data("processFind"),data("json")};
            Check(new BatchEntry(pc,ChipCatalog.Lookup(pc,d,11,data)).Available,"NVIDIA baseline");
            var rng=new Random(145);
            for (int step=0;step<4;step++)
            {
                for(int i=0;i<128;i++)
                {
                    int n=0;
                    string payload=stages[step];
                    int max=step==2?payload.IndexOf("January",StringComparison.Ordinal):payload.Length;
                    string cut=payload.Substring(0,rng.Next(max));
                    var item=ChipCatalog.Lookup(pc,d,11,url=>{
                        if(n++!=step) return data(url);
                        if(i==0) throw new WebException("fixture",WebExceptionStatus.Timeout);
                        return cut;
                    });
                    Check(!new BatchEntry(pc,item).Available,"NVIDIA interrupted metadata stage "+step+" pos "+cut.Length);
                }
            }
            foreach(string key in new[]{"ID","Version","DetailsURL","IsWHQL","IsBeta","HasNetInst","IsActive",
                "IsEmailRequired","Is64Bit","IsDC","Name","OSName","productName","DownloadURL","Success"})
            {
                var item=ChipCatalog.Lookup(pc,d,11,url=>data(url).Replace("\""+key+"\":","\"missing\":"));
                Check(!new BatchEntry(pc,item).Available,"NVIDIA missing confirmation "+key);
            }
            Console.WriteLine("NVIDIA: 512 interrupted responses across 4 stages, 15 missing fields.");
        }

        static void DatesAndVersions()
        {
            var start=new DateTime(2020,1,1);
            string[] formats={"yyyy-MM-dd","yyyyMMdd","yyyy/M/d","M/d/yyyy","MMM d, yyyy",
                "MMMM d, yyyy","yyyy/M/d H:mm:ss","yyyy-MM-ddTHH:mm:ssK","yyyy-MM-ddTHH:mm:ss.FFFFFFFK"};
            for(int i=0;i<4096;i++)
            {
                var day=start.AddDays(i);
                Check(CatalogData.Stamp(day.ToString(formats[i%formats.Length],CultureInfo.InvariantCulture))==day,"date "+i);
            }
            foreach(string date in new[]{"2026-02-29","2027-13-02","00/10/2025","January 32, 2026","2026-11","",null})
                Check(CatalogData.Date(date)=="","invalid date "+date);
        }

        internal static int Run()
        {
            assertions=0; errors.Clear();
            Schedule();
            Amd();
            Nvidia();
            DatesAndVersions();
            Task.Run((Action)Race).GetAwaiter().GetResult();
            if (errors.Count>0) throw new Exception("Stress failures (first 16): "+String.Join(", ",errors));
            return assertions+WatchStress.Run();
        }
    }
}
