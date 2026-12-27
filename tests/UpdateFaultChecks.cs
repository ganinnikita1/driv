using System;
using System.Collections.Generic;
using System.Threading;

namespace DriverScope
{
    // Use the ordinary WindowsUpdates.InstallOne boundary with the test-only
    // service factory. It cannot construct a real Microsoft.Update COM object.
    internal static class UpdateFaultChecks
    {
        internal sealed class Result
        {
            public int ResultCode=2, HResult;
            public bool RebootRequired;
            public Result Package;
            public Result GetUpdateResult(int index)
            {
                if (index!=0 || Package==null) throw new Exception("Unexpected package index.");
                return Package;
            }
        }

        internal sealed class Service : Checks.Fake
        {
            public Result Transfer=new Result{Package=new Result()};
            public Result Apply=new Result{Package=new Result()};
            public Action AfterDownload=delegate {};
            public bool IgnoreLicense;
            public new void AcceptEula()
            {
                if(IgnoreLicense) Steps+="A";
                else base.AcceptEula();
            }
            public new Result Download()
            {
                if(Updates.Count!=1 || Updates[0]!=this || !EulaAccepted) throw new Exception("Unexpected transfer.");
                Steps+="D"; IsDownloaded=true; AfterDownload();
                return Transfer;
            }
            public new Result Install()
            {
                if(Updates.Count!=1 || Updates[0]!=this || AllowSourcePrompts) throw new Exception("Unexpected installation.");
                Steps+="I"; return Apply;
            }
        }

        // IsInstalled belongs to a search result. Subsequent queries must return
        // different objects, even for the same UpdateID and revision.
        internal sealed class Snapshot : Checks.Fake
        {
            public int TestRevision=20;
            public Action Accepted;
            public new object Identity {get {return new {UpdateID=Key.ToString("D"),RevisionNumber=TestRevision};}}
            public new void AcceptEula() { Accepted(); EulaAccepted=true; }
        }

        internal sealed class SnapshotSession
        {
            const string Criteria="Type='Driver' AND IsInstalled=0 AND IsHidden=0 AND DeploymentAction=*";
            public readonly Guid Id=new Guid("a6c58e8c-f988-426a-b766-ff546694736f");
            public string ClientApplicationID="", Trace="";
            public bool Online {get;set;}
            public bool IncludePotentiallySupersededUpdates=true,AllowSourcePrompts=true;
            public bool IsBusy {get {return false;}}
            public bool RebootRequiredBeforeInstallation {get {return false;}}
            public bool RebootRequired {get {return false;}}
            public List<object> Updates {get;set;}
            public int ChangeAt,Queries;
            public string Change="";
            public bool Cached,Licensed;
            public Action<int> OnSearch=delegate {};
            bool started;
            Snapshot latest;

            public object Create(string component)
            {
                if(component=="Session" && !started) {started=true;return this;}
                if(component=="SystemInfo") return this;
                if(component=="UpdateColl") return new List<object>();
                throw new Exception("Unexpected WUA factory request "+component);
            }
            public SnapshotSession CreateUpdateSearcher() {return this;}
            public SnapshotSession CreateUpdateInstaller() {return this;}
            public SnapshotSession CreateUpdateDownloader() {return this;}
            public dynamic Search(string criteria)
            {
                ++Queries;
                bool initial=Queries==1;
                var expected=Criteria+(initial?"":" AND UpdateID='"+Id.ToString("D")+"' AND RevisionNumber=20");
                if(Queries>3 || Online!=initial || IncludePotentiallySupersededUpdates ||
                    !String.Equals(criteria,expected,StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Unexpected WUA query "+Queries+" online="+Online+" "+criteria);
                Trace+=Queries;
                var update=new Snapshot {Key=Id,BrowseOnly=true,DeploymentAction=4,IsDownloaded=Cached,
                    EulaAccepted=Licensed,EulaText=Licensed?"":"Original terms"};
                update.Accepted=()=>{
                    if(Queries!=2 || latest!=update || Licensed) throw new Exception("Stale EULA acceptance");
                    Trace+="A"; Licensed=true;
                };
                latest=update;
                string change=Queries==ChangeAt ? Change : "";
                switch(change)
                {
                    case "installed": update.IsInstalled=true; break;
                    case "hidden": update.IsHidden=true; break;
                    case "other ID": update.Key=Guid.Empty; break;
                    case "revision": ++update.TestRevision; break;
                    case "type": update.Type=1; break;
                    case "deployment": update.DeploymentAction=1; break; // BrowseOnly still true
                    case "browse": update.BrowseOnly=false; break; // DeploymentAction still 4
                    case "hardware": update.DriverHardwareID="other device"; break;
                    case "title": update.Title="Other - 5.0.0.0"; break;
                    case "terms": update.EulaAccepted=false;update.EulaText="Changed terms";break;
                    case "evicted": update.IsDownloaded=false;break;
                }
                var found=new List<object>();
                if(change!="missing") found.Add(update);
                OnSearch(Queries);
                return new {ResultCode=change=="partial"?3:2,Updates=found,Warnings=new List<object>()};
            }
            void ExpectBatch(int query)
            {
                if(Queries!=query || Updates==null || Updates.Count!=1 || !Object.ReferenceEquals(Updates[0],latest) ||
                   !latest.EulaAccepted) throw new Exception("Wrong WUA snapshot in batch "+query);
            }
            public Result Download()
            {
                ExpectBatch(2);
                if(Cached) throw new Exception("Duplicate download");
                Trace+="D"; Cached=latest.IsDownloaded=true;
                return new Result{Package=new Result()};
            }
            public Result Install()
            {
                ExpectBatch(3);
                if(!latest.IsDownloaded || AllowSourcePrompts) throw new Exception("Invalid WUA install state");
                Trace+="I";
                return new Result{Package=new Result()};
            }
            public void Run(CancellationToken token)
            {
                WindowsUpdates.InstallOne(Id,20,s=>{},offer=>{
                    if(offer.Id!=Id || offer.Revision!=20 || offer.Eula!=(Licensed?"":"Original terms"))
                        throw new Exception("Unexpected consent snapshot");
                    Trace+="C";return true;
                },Create,()=>Trace+="V",token);
            }
        }
        static readonly List<string> errors=new List<string>();
        static int passed;
        static void Check(bool state,string text)
        {
            if(!state)
            {
                if(errors.Count<24) errors.Add(text);
                return;
            }
            ++passed;
        }

        static bool Try(Service fake,Func<DriverOffer,bool> consent,Action verify,Action<string> progress,
            CancellationToken stop,out bool reboot)
        {
            reboot=false;
            try
            {
                reboot=WindowsUpdates.InstallOne(fake.Key,20,progress,consent,fake.Create,verify,stop);
                return true;
            }
            catch(InvalidOperationException) {return false;}
            catch(OperationCanceledException) {return false;}
        }

        static void Outcomes()
        {
            bool reboot;
            foreach(bool transfer in new[]{true,false})
            for(int overall=0;overall<=5;overall++)
            for(int individual=0;individual<=5;individual++)
            foreach(int code in new[]{0,1,unchecked((int)0x80240016)})
            foreach(int local in new[]{0,1,unchecked((int)0x80070005)})
            {
                var fake=new Service();
                var result=transfer?fake.Transfer:fake.Apply;
                result.ResultCode=overall;result.Package.ResultCode=individual;
                result.HResult=code;result.Package.HResult=local;
                bool accepted=Try(fake,o=>true,()=>{},s=>{},CancellationToken.None,out reboot);
                bool ok=overall==2 && individual==2 && code>=0 && local>=0;
                Check(accepted==ok && fake.Steps==(transfer && !ok?"AD":"ADI"),
                    (transfer?"download":"install")+" codes "+overall+"/"+individual+" "+code+"/"+local);
            }
            for(int flags=0;flags<16;flags++)
            {
                var fake=new Service{EulaAccepted=(flags&1)!=0,IsDownloaded=(flags&2)!=0};
                fake.Apply.RebootRequired=(flags&4)!=0;
                fake.Apply.Package.RebootRequired=(flags&8)!=0;
                bool accepted=Try(fake,o=>true,()=>{},s=>{},CancellationToken.None,out reboot);
                Check(accepted && reboot==((flags&12)!=0) &&
                    fake.Steps==((flags&1)!=0?"":"A")+((flags&2)!=0?"":"D")+"I","successful flags "+flags);
            }
        }

        static void Changes()
        {
            var changes=new Dictionary<string,Action<Service>> {
                {"device",f=>f.DriverHardwareID="different device"},
                {"vendor",f=>f.DriverManufacturer="different vendor"},
                {"class",f=>f.DriverClass="different class"},
                {"model",f=>f.DriverModel="different model"},
                {"title and version",f=>f.Title="Other - 9.0.0.0"},
                {"date",f=>f.DriverVerDate=f.DriverVerDate.AddYears(-1)},
                {"identity",f=>f.Key=Guid.Empty},
                {"hidden",f=>f.IsHidden=true},
                {"installed",f=>f.IsInstalled=true},
                {"deployment",f=>f.DeploymentAction=1},
                {"type",f=>f.Type=1},
                {"license",f=>f.EulaAccepted=false},
                {"busy",f=>f.IsBusy=true},
                {"reboot",f=>f.RebootRequired=true}
            };
            bool reboot;
            foreach(bool cached in new[]{true,false})
            {
                var fake=new Service{IgnoreLicense=true,IsDownloaded=cached};
                bool accepted=Try(fake,o=>true,()=>{},s=>{},CancellationToken.None,out reboot);
                Check(!accepted && fake.Steps=="A","license not acknowledged, cached="+cached);
            }
            for(int step=0;step<3;step++)
            foreach(var pair in changes)
            {
                var fake=new Service();
                if(step==1) fake.AfterDownload=()=>pair.Value(fake);
                bool accepted=Try(fake,offer=>{
                    if(step==0) {
                        if(pair.Key=="license") fake.EulaText="New terms";
                        else pair.Value(fake);
                    }
                    return true;
                },()=>{if(step==2) pair.Value(fake);},s=>{},CancellationToken.None,out reboot);
                Check(!accepted && fake.Steps==(step==0?"":"AD"),"metadata "+step+" "+pair.Key);
            }
            // The evidence from PnP and the two WUA lookups may use different casing.
            var same=new Service{DriverHardwareID=@"PCI\VEN_10DE&DEV_1A23"};
            same.AfterDownload=()=>same.DriverHardwareID=@"Pci\Ven_10DE&Dev_1A23";
            bool installed=Try(same,o=>{same.DriverHardwareID=same.DriverHardwareID.ToLowerInvariant();return true;},
                ()=>{},s=>{},CancellationToken.None,out reboot);
            Check(installed && same.Steps=="ADI","case-only hardware ID variation rejected");
        }

        static void Cancellation()
        {
            foreach(bool cached in new[]{true,false})
            foreach(string stage in new[]{"start","consent","verify","ready","beforeInstall","downloading","afterDownload"})
            using(var stop=new CancellationTokenSource())
            {
                if(cached && (stage=="afterDownload" || stage=="downloading")) continue;
                bool cancelled=false,verified=false;
                int confirmations=0;
                var fake=new Service{IsDownloaded=cached};
                if(stage=="start") stop.Cancel();
                if(stage=="afterDownload") fake.AfterDownload=stop.Cancel;
                try
                {
                    WindowsUpdates.InstallOne(fake.Key,20,s=>{
                        if(stage=="downloading" && fake.Steps=="A") stop.Cancel();
                        if(stage=="ready" && fake.EulaAccepted && fake.IsDownloaded && !verified) stop.Cancel();
                        if(stage=="beforeInstall" && verified) stop.Cancel();
                    },o=>{
                        ++confirmations;
                        if(stage=="consent") stop.Cancel();
                        return true;
                    },fake.Create,()=>{
                        verified=true;
                        if(stage=="verify") stop.Cancel();
                    },stop.Token);
                }
                catch(OperationCanceledException ex) {cancelled=stop.IsCancellationRequested && ex.CancellationToken==stop.Token;}
                bool shouldVerify=stage=="verify" || stage=="beforeInstall";
                string expected=stage=="start" || stage=="consent" ? "" : cached || stage=="downloading" ? "A" : "AD";
                Check(cancelled && fake.Steps==expected && confirmations==(stage=="start"?0:1) && verified==shouldVerify,
                    "cancel "+stage+" cached="+cached);
            }
        }

        static void FreshSnapshots()
        {
            foreach(bool cached in new[]{true,false})
            foreach(bool licensed in new[]{true,false})
            {
                var session=new SnapshotSession {Cached=cached,Licensed=licensed};
                session.Run(CancellationToken.None);
                string expected="1C2"+(licensed?"":"A")+(cached?"":"D")+"V3I";
                Check(session.Trace==expected,"fresh batches "+expected+" got "+session.Trace);
            }
            foreach(int query in new[]{1,2,3})
            foreach(string change in new[]{"installed","hidden","missing","partial","other ID","revision","type",
                "deployment","browse","hardware","title","terms","evicted"})
            {
                if(query==1 && (change=="deployment" || change=="browse" || change=="hardware" ||
                    change=="title" || change=="terms")) continue;
                if(query!=3 && change=="evicted") continue;
                var session=new SnapshotSession {ChangeAt=query,Change=change};
                bool rejected=false;
                try {session.Run(CancellationToken.None);}
                catch(InvalidOperationException) {rejected=true;}
                string expected=query==1?"1":query==2?"1C2":"1C2ADV3";
                Check(rejected && session.Trace==expected,"snapshot "+query+" "+change+" got "+session.Trace);
            }
            foreach(int query in new[]{1,2,3})
            using(var stop=new CancellationTokenSource())
            {
                var session=new SnapshotSession {OnSearch=n=>{if(n==query) stop.Cancel();}};
                bool cancelled=false;
                try {session.Run(stop.Token);}
                catch(OperationCanceledException ex) {cancelled=stop.IsCancellationRequested && ex.CancellationToken==stop.Token;}
                Check(cancelled && session.Trace==(query==1?"1":query==2?"1C2":"1C2ADV3"),"cancel in search "+query);
            }
        }

        internal static int Run()
        {
            errors.Clear(); passed=0;
            Outcomes(); Changes(); Cancellation(); FreshSnapshots();
            if(errors.Count>0) throw new Exception("WUA regression (first 24): "+String.Join(", ",errors));
            return passed;
        }
    }
}
